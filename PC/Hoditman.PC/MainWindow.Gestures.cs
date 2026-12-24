using System;
using System.Threading.Tasks;
using Hoditman.Core.Cassette;
using Hoditman.Core.Sound;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Hoditman.PC;

/// <summary>
/// Жесты экрана «Сейчас играет» — те же, что на Android: обложку или кассету тянут вбок мышью
/// или пальцем, чтобы листать треки, и вниз — чтобы свернуть плеер; обложка при этом
/// улетает в мини-плеер. Кассета в широком окне занимает его целиком, управление лежит на ней.
/// </summary>
public partial class MainWindow
{
    private const double FlickSpeed = 1100, FlickTravel = 28;      // px/с и px
    private readonly TranslateTransform _cassetteShift = new();
    private readonly ScaleTransform _flyScale = new();
    private readonly TranslateTransform _flyShift = new();
    private Border _fly = null!;
    private CassetteControls _sideControls = null!;

    private readonly MouseShake _mouseShake = new();
    private System.Windows.Threading.DispatcherTimer? _reelTimer;
    private long _reelAt;
    private bool? _reelSide;                      // какую катушку держат
    private bool _reelPressed, _reelHolding;      // мышь на катушке; задержали — держим катушку
    private bool _shaken;                     // обложку трясли: отпущенная, она не листает трек

    private enum Drag { None, Pressed, Side, Down }
    private Drag _drag;
    private Point _pressed, _lastPoint;
    private int _lastTime;
    private double _speedX, _speedY;
    private double _pull, _loose;             // смещение мыши; 0 — на резинке, 1 — сорвалась
    private bool _armed;
    private int _looseRun;
    private Action? _commitSwipe;             // переключение ждёт, пока обложка улетит
    private int _swiped;                      // трек сменён свайпом: новый въезжает с той же стороны
    private bool _flying, _flightHooked, _fullCassette;

    private void InitGestures()
    {
        Cassette.Rate = () =>
        {
            if (Cassette.Torn) return 1;                      // порванная плёнка: катушка вхолостую
            if (_engine.WindSpeed > 1) return _engine.WindSpeed;
            double speed = _engine.Chain.Chew.Speed;
            return speed < 1 ? Math.Max(0, 1 - (1 - speed) * 3) : 1 + (speed - 1) * 4;
        };
        Cassette.Tape = () => { var chew = _engine.Chain.Chew; return (chew.Speed, chew.SlackSeconds, chew.Active); };
        CassetteHost.RenderTransform = new TransformGroup { Children = { CassetteFlip, _cassetteShift } };

        _fly = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            RenderTransform = new TransformGroup { Children = { _flyScale, _flyShift } }
        };
        Stage.Children.Add(_fly);

        _sideControls = new CassetteControls(this) { Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(_sideControls, 2);
        PlayerLayer.Children.Add(_sideControls);
        Panel.SetZIndex(TopBar, 2);           // «свернуть», очередь и меню — поверх кассеты

        InitScrews();
        InitLyrics();
        InitRowDrag();
        ArtArea.Background = Brushes.Transparent;             // ловит мышь и мимо обложки
        PlayerLayer.PreviewMouseLeftButtonDown += Gesture_Down;
        PlayerLayer.PreviewMouseMove += Gesture_Move;
        PlayerLayer.PreviewMouseLeftButtonUp += Gesture_Up;
        PlayerLayer.LostMouseCapture += (_, _) => { if (_reelHolding) ReleaseReel(); if (_drag is Drag.Side or Drag.Down) FinishDrag(canceled: true); _drag = Drag.None; };
        Root.SizeChanged += (_, _) => UpdateFullCassette();
    }

    // ─── мышь / палец ──────────────────────────────────────────────────────
    private static bool IsControl(DependencyObject? source)
    {
        for (var d = source; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ButtonBase or RangeBase or Thumb or ScrollBar or System.Windows.Controls.ContextMenu) return true;
        return false;
    }

    private void Gesture_Down(object sender, MouseButtonEventArgs e)
    {
        if (_queueOpen || !_playerOpen || IsControl(e.OriginalSource as DependencyObject)) return;
        var at = e.GetPosition(ArtArea);
        if (at.X < 0 || at.Y < 0 || at.X > ArtArea.ActualWidth || at.Y > ArtArea.ActualHeight) return;
        _drag = Drag.Pressed;
        _pressed = _lastPoint = e.GetPosition(Root);
        if (Settings.ReelTouch && _cassetteScreen && !_lyricsShown && Cassette.IsVisible && Cassette.OnReels(e.GetPosition(Cassette)))
        {
            _reelPressed = true;
            _reelSide = Cassette.ReelAt(e.GetPosition(Cassette));
            _reelAt = Environment.TickCount64;
            _reelTimer ??= CreateReelTimer();
            _reelTimer.Start();
        }
        _lastTime = e.Timestamp;
        _speedX = _speedY = 0;
    }

    private void Gesture_Move(object sender, MouseEventArgs e)
    {
        if (_drag == Drag.None) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _drag = Drag.None; return; }
        var at = e.GetPosition(Root);
        int time = e.Timestamp - _lastTime;
        if (time > 0)
        {
            double k = Math.Min(1, time / 40.0);            // скорость — сглаженная за ~40 мс
            _speedX += ((at.X - _lastPoint.X) * 1000 / time - _speedX) * k;
            _speedY += ((at.Y - _lastPoint.Y) * 1000 / time - _speedY) * k;
            _lastPoint = at;
            _lastTime = e.Timestamp;
        }
        double dx = at.X - _pressed.X, dy = at.Y - _pressed.Y;
        if (_reelHolding) { e.Handled = true; return; }
        if (_reelPressed && Math.Abs(dx) + Math.Abs(dy) > 8) ReleaseReel();      // повели мышью — это свайп, а не катушка
        if (_drag == Drag.Pressed)
        {
            if (Math.Abs(dx) > 8 && Math.Abs(dx) > Math.Abs(dy) * 1.3) _drag = Drag.Side;
            else if (!_lyricsShown && dy > 8 && dy > Math.Abs(dx) * 1.3) _drag = Drag.Down;     // по тексту вниз — не сворачивать
            else return;
            _shaken = false;
            _mouseShake.Begin(at.X);
            PlayerLayer.CaptureMouse();
        }
        if (_drag == Drag.Side && _mouseShake.Feed(at.X, e.Timestamp / 1000.0) && Chew(0.9f)) _shaken = true;
        if (_drag == Drag.Side) SideDrag(dx - Math.Sign(dx) * Math.Min(8, Math.Abs(dx)));
        else DownDrag(Math.Max(0, dy - 8));
        e.Handled = true;
    }

    private void Gesture_Up(object sender, MouseButtonEventArgs e)
    {
        var drag = _drag;
        if (drag == Drag.None) return;
        // остановился перед тем, как отпустить, — это уже не рывок
        if (e.Timestamp - _lastTime > 80) _speedX = _speedY = 0;
        if (_reelPressed)
        {
            bool held = _reelHolding;
            ReleaseReel();
            if (held) { _drag = Drag.None; e.Handled = true; return; }
        }
        if (drag == Drag.Pressed)
        {
            _drag = Drag.None;
            Tap(e);
            return;
        }
        FinishDrag(canceled: false);
        PlayerLayer.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void FinishDrag(bool canceled)
    {
        var drag = _drag;
        _drag = Drag.None;
        canceled |= _shaken;
        _shaken = false;
        if (drag == Drag.Side) SideReleased(canceled ? 0 : _pull, canceled ? 0 : _speedX);
        else if (drag == Drag.Down) DownReleased(canceled ? 0 : _speedY);
    }

    /// <summary>Щелчок: по обложке — перевернуть в кассету, по кассете на всё окно — спрятать управление.</summary>
    private void Tap(MouseButtonEventArgs e)
    {
        if (_fullCassette) { _sideControls.Toggle(); return; }
        if (_cassetteScreen || _lyricsShown) return;
        var at = e.GetPosition(CoverFrame);
        if (at.X >= 0 && at.Y >= 0 && at.X <= CoverFrame.ActualWidth && at.Y <= CoverFrame.ActualHeight) ShowCassetteScreen(true);
    }

    private System.Windows.Threading.DispatcherTimer CreateReelTimer()
    {
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        t.Tick += (_, _) =>
        {
            double held = (Environment.TickCount64 - _reelAt) / 1000.0 - 0.16;
            if (!_reelPressed || held < 0) return;
            if (!_reelHolding)
            {
                _reelHolding = true;
                PlayerLayer.CaptureMouse();
            }
            HoldReel((float)Math.Clamp(0.35 + 0.65 * Math.Min(1, held / 1.4), 0, 1));     // чем дольше держат, тем сильнее
        };
        return t;
    }

    private void ReleaseReel()
    {
        _reelTimer?.Stop();
        bool was = _reelHolding;
        _reelPressed = _reelHolding = false;
        if (!was) return;
        HoldReel(0);
        if (PlayerLayer.IsMouseCaptured) PlayerLayer.ReleaseMouseCapture();
    }

    /// <summary>Мышь держит катушку: 0 — отпустили, 1 — изо всех сил.</summary>
    internal void HoldReel(float force)
    {
        bool can = Settings.ReelTouch && _engine.IsPlaying && !_engine.Settings.DirectSource;
        _engine.Chain.Chew.Hold(can ? force : 0);
        Cassette.Held = can && force > 0 ? _reelSide ?? true : null;
        CheckTorn();
    }

    /// <summary>Плёнка этого трека порвана, и обрыв уже позади: звука нет.</summary>
    internal bool TapeTorn => _engine.Wear.CurrentKey.Length > 0 && _engine.Wear.SilentAt(_engine.PositionSeconds);

    private void CheckTorn()
    {
        Cassette.OnSide = _cassetteLandscape;
        Cassette.SetApart(_engine.Wear.Apart, _engine.Wear.CurrentKey);
        bool torn = TapeTorn;
        if (Cassette.Torn != torn) Cassette.Torn = torn;
    }

    /// <summary>Плёнку зажевало: звук рвётся, катушки встают и догоняют.</summary>
    internal bool Chew(float power)
    {
        if (!Settings.ShakeChews || !_engine.IsPlaying || _engine.Settings.DirectSource || _engine.Chain.Chew.Active) return false;
        _engine.Chain.Chew.Shock(power);
        if (_cassetteScreen) JoltReels();
        return true;
    }

    private async void JoltReels()
    {
        Cassette.SetPlayState(PlayState.Paused);
        await Task.Delay(420);
        if (_engine.IsPlaying) Cassette.SetPlayState(PlayState.FastForward);
        await Task.Delay(480);
        Cassette.SetPlayState(_engine.IsPlaying ? PlayState.Playing : PlayState.Paused);
    }

    // ─── вбок: резинка ─────────────────────────────────────────────────────
    // До порога обложка натягивается и, отпущенная, пружинит обратно. На пороге «срывается» и
    // идёт за мышью: отпустить — значит переключить. Резкий рывок листает и без порога.
    private double Threshold => Math.Min(ArtArea.ActualWidth * 0.30, 150);
    private TranslateTransform SideShift => _lyricsShown ? _lyricsShift : _cassetteScreen ? _cassetteShift : _metaShift;

    private bool CanStep(int direction)
    {
        if (_items.Count < 2) return false;
        if (_shuffle) return true;
        int to = (_pendingLoad?.Index ?? (_loading ? Library.SelectedIndex : _currentIndex)) + direction;
        return to >= 0 && to < _items.Count;
    }

    private void PlaceSide()
    {
        double limit = Math.Max(1, Threshold), travel = Math.Abs(_pull);
        double rubber = (CanStep(_pull < 0 ? 1 : -1) ? 0.62 : 0.30) * limit * (1 - Math.Exp(-1.1 * travel / limit));
        double x = Math.Sign(_pull) * (rubber + (travel - rubber) * _loose);
        var shift = SideShift;
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        shift.X = x;
        double part = Math.Min(1, Math.Abs(x) / Math.Max(1, ArtArea.ActualWidth));
        FadeSide(1 - 0.55 * part, 1 - Math.Min(1, 4 * part));     // подписи гаснут раньше, чем доедут до значков по краям
    }

    private void FadeSide(double cover, double text)
    {
        if (_lyricsShown) { Set(_lyricsView, cover); return; }
        if (_cassetteScreen) { Set(CassetteHost, cover); return; }
        foreach (var part in MetaParts) Set(part, part == CoverFrame ? cover : text);

        static void Set(UIElement e, double opacity)
        {
            e.BeginAnimation(OpacityProperty, null);
            e.Opacity = opacity;
        }
    }

    private void Arm(bool armed)
    {
        if (_armed == armed) return;
        _armed = armed;
        // «срыв» с резинки: короткая докрутка с проскоком
        int run = ++_looseRun;
        double from = _loose, to = armed ? 1 : 0, ms = armed ? 150 : 200;
        IEasingFunction ease = armed ? new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } : new CubicEase { EasingMode = EasingMode.EaseOut };
        long start = Environment.TickCount64;
        void Frame(object? s, EventArgs a)
        {
            double t = Math.Min(1, (Environment.TickCount64 - start) / ms);
            if (run != _looseRun) { CompositionTarget.Rendering -= Frame; return; }
            _loose = from + (to - from) * ease.Ease(t);
            PlaceSide();
            if (t >= 1) CompositionTarget.Rendering -= Frame;
        }
        CompositionTarget.Rendering += Frame;
    }

    private void SideDrag(double dx)
    {
        CommitSwipe();                        // прошлая обложка ещё улетала — сначала досчитать её
        int direction = dx < 0 ? 1 : -1;
        bool past = Math.Abs(dx) > Threshold * (_armed ? 0.8 : 1);
        bool turned = _pull != 0 && Math.Sign(dx) != Math.Sign(_pull);
        _pull = dx;
        Arm(past && !turned && CanStep(direction));
        PlaceSide();
    }

    private void SideReleased(double dx, double speed)
    {
        int direction = dx < 0 ? 1 : -1;
        bool sameWay = Math.Sign(speed) == Math.Sign(dx);
        bool flick = sameWay && Math.Abs(speed) > FlickSpeed && Math.Abs(dx) > FlickTravel;
        bool thrownBack = !sameWay && Math.Abs(speed) > 500;
        bool go = dx != 0 && CanStep(direction) && (flick || (_armed && !thrownBack));
        _looseRun++;
        _pull = _loose = 0;
        _armed = false;
        var shift = SideShift;
        if (!go)
        {
            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(520))
            {
                EasingFunction = new ElasticEase { Oscillations = 1, Springiness = 4, EasingMode = EasingMode.EaseOut }
            });
            AnimateSideOpacity(1, 260);
            return;
        }
        ThrowTrack(direction);
    }

    /// <summary>Кнопки «назад»/«вперёд» на экране кассеты: кассета уезжает и меняется так же, как при свайпе.</summary>
    private bool StepCassette(int direction)
    {
        if (!_cassetteScreen || _lyricsShown || !_playerOpen || _commitSwipe is not null || !CanStep(direction)) return false;
        ThrowTrack(direction);
        return true;
    }

    /// <summary>Нынешняя кассета уезжает в сторону; на её место въедет новый трек.</summary>
    private void ThrowTrack(int direction)
    {
        var shift = SideShift;
        _commitSwipe = () =>
        {
            _swiped = direction;
            StepTrack(direction);
            _swiped = 0;
        };
        var away = new DoubleAnimation(-direction * Math.Max(1, ArtArea.ActualWidth), TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        away.Completed += (_, _) => CommitSwipe();
        shift.BeginAnimation(TranslateTransform.XProperty, away);
        AnimateSideOpacity(0, 140);
    }

    private void AnimateSideOpacity(double to, int ms)
    {
        var fade = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms));
        if (_lyricsShown) _lyricsView.BeginAnimation(OpacityProperty, fade);
        else if (_cassetteScreen) CassetteHost.BeginAnimation(OpacityProperty, fade);
        else foreach (var part in MetaParts) part.BeginAnimation(OpacityProperty, fade);
    }

    private void CommitSwipe()
    {
        var commit = _commitSwipe;
        _commitSwipe = null;
        commit?.Invoke();
    }

    /// <summary>Новая обложка (или кассета) въезжает с той стороны, куда листали.</summary>
    private void SlideIn(int direction)
    {
        SideShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(direction * ArtArea.ActualWidth * 0.6, 0, TimeSpan.FromMilliseconds(300))
            {
                EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }
            });
        FadeSide(0, 0);
        AnimateSideOpacity(1, 260);
    }

    // ─── вниз: свернуть в мини-плеер ───────────────────────────────────────
    private double SlideHeight => Math.Max(Root.ActualHeight, 700);

    private void DownDrag(double dy)
    {
        PlayerSlide.BeginAnimation(TranslateTransform.YProperty, null);
        PlayerSlide.Y = dy;
        double p = Math.Clamp(dy / SlideHeight, 0, 1);
        LibraryScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        LibraryScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        LibraryLayer.BeginAnimation(OpacityProperty, null);
        LibraryScale.ScaleX = LibraryScale.ScaleY = 0.94 + 0.06 * p;
        LibraryLayer.Opacity = 0.4 + 0.6 * p;
        UpdateFlight();
    }

    private void DownReleased(double speed)
        => ShowPlayer(!(PlayerSlide.Y > SlideHeight * 0.25 || speed > FlickSpeed));

    // ─── полёт обложки между плеером и мини-плеером ────────────────────────
    /// <summary>Пока слой плеера едет, обложка следует за ним каждый кадр.</summary>
    private void TrackFlight()
    {
        if (_flightHooked) return;
        _flightHooked = true;
        CompositionTarget.Rendering += FlightFrame;
    }

    private void FlightFrame(object? sender, EventArgs e)
    {
        UpdateFlight();
        if (_drag == Drag.Down || PlayerSlide.HasAnimatedProperties && PlayerLayer.Visibility == Visibility.Visible
            && PlayerSlide.Y > 0.5 && PlayerSlide.Y < SlideHeight - 0.5) return;
        if (_playerOpen && PlayerSlide.Y > 0.5) return;        // анимация открытия ещё не тронулась
        _flightHooked = false;
        CompositionTarget.Rendering -= FlightFrame;
    }

    private void UpdateFlight()
    {
        double p = Math.Clamp(PlayerSlide.Y / SlideHeight, 0, 1);
        if (PlayerLayer.Visibility != Visibility.Visible || p < 0.001 || p > 0.999)
        {
            Land();
            PlayerLayer.Opacity = 1;
            return;
        }
        // в конце пути слой тает и открывает мини-плеер под собой
        PlayerLayer.Opacity = 1 - Math.Clamp((p - 0.5) / 0.45, 0, 1);
        // на кассете и под текстом обложки нет — лететь нечему
        if (_cassetteScreen || _lyricsShown || MiniPlayer.Visibility != Visibility.Visible || CoverFrame.ActualWidth < 1 || MiniCover.ActualWidth < 1)
        {
            Land();
            return;
        }
        // места — по разметке: сдвиг плеера и масштаб библиотеки сюда не входят
        Rect from = CoverFrame.TransformToAncestor(PlayerLayer).TransformBounds(new Rect(CoverFrame.RenderSize));
        Rect to = MiniCover.TransformToAncestor(LibraryLayer).TransformBounds(new Rect(MiniCover.RenderSize));
        if (!_flying)
        {
            _flying = true;
            var picture = CoverImage.Source ?? CoverPlaceholder.Source;
            _fly.Background = picture is null ? null : new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            _fly.Visibility = Visibility.Visible;
            CoverFrame.Visibility = Visibility.Hidden;
            MiniCover.Visibility = Visibility.Hidden;
        }
        _fly.Width = _fly.Height = from.Width;
        double size = from.Width + (to.Width - from.Width) * (1 - Math.Pow(1 - p, 1.5)), scale = size / from.Width;
        _flyScale.ScaleX = _flyScale.ScaleY = scale;
        _flyShift.X = from.X + from.Width / 2 + (to.X + to.Width / 2 - from.X - from.Width / 2) * p - size / 2;
        _flyShift.Y = from.Y + from.Height / 2 + (to.Y + to.Height / 2 - from.Y - from.Height / 2) * p - size / 2;
        _fly.CornerRadius = new CornerRadius(5 * p / scale);
    }

    private void Land()
    {
        if (!_flying) return;
        _flying = false;
        _fly.Visibility = Visibility.Collapsed;
        _fly.Background = null;
        CoverFrame.Visibility = Visibility.Visible;
        MiniCover.Visibility = Visibility.Visible;
    }

    // ─── кассета на всё окно ───────────────────────────────────────────────
    private void UpdateFullCassette()
    {
        bool full = _cassetteScreen && !_lyricsShown && Root.ActualWidth > Root.ActualHeight * 1.05;
        if (full == _fullCassette) return;
        _fullCassette = full;
        TransportPanel.Visibility = full ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetRow(NowPlayingPanel, full ? 0 : 1);
        Grid.SetRowSpan(NowPlayingPanel, full ? 2 : 1);
        CassetteHost.Margin = full ? new Thickness(0) : new Thickness(10, 4, 10, 0);
        UpdateCassetteOrientation();
        if (full)
        {
            _sideControls.Sync();
            _sideControls.Show(true, animate: false);
            _sideControls.Visibility = Visibility.Visible;
            _sideControls.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)));
        }
        else
        {
            _sideControls.Visibility = Visibility.Collapsed;
            TopBar.BeginAnimation(OpacityProperty, null);
            TopBar.Opacity = 1;
            TopBar.IsHitTestVisible = true;
        }
    }

    /// <summary>Управление на кассете прячется и возвращается вместе с верхними кнопками.</summary>
    internal void FadeTopBar(bool shown, TimeSpan duration)
    {
        TopBar.IsHitTestVisible = shown;
        TopBar.BeginAnimation(OpacityProperty, new DoubleAnimation(shown ? 1 : 0, duration));
    }

    // ─── для CassetteControls ──────────────────────────────────────────────
    internal ImageSource PlayPicture => PlayIcon.Source;
    internal ImageSource RepeatPicture => RepeatIcon.Source;
    internal double RepeatOpacity => RepeatIcon.Opacity;
    internal double ShuffleOpacity => ShuffleIcon.Opacity;
    internal bool Live => _engine.Radio is not null;
    internal double TrackSeconds => _engine.Duration;
    internal double PlayedSeconds => _engine.PositionSeconds;
    internal static string Clock(double seconds) => Format(seconds);
    internal void SeekFromCassette(double seconds) { if (_engine.Duration > 0) _engine.Seek(seconds); Cassette.Scrub(null); }
    /// <summary>Ползунок перемотки в руке: катушки идут за ним, музыка перемотается, когда отпустят.</summary>
    internal void ScrubCassette(double seconds) { if (_engine.Duration > 0) Cassette.Scrub(seconds / _engine.Duration); }
    internal void CommandFromCassette(string name)
    {
        var e = new RoutedEventArgs();
        switch (name)
        {
            case "play": Play_Click(this, e); break;
            case "prev": Prev_Click(this, e); break;
            case "next": Next_Click(this, e); break;
            case "repeat": Repeat_Click(this, e); break;
            case "shuffle": Shuffle_Click(this, e); break;
        }
        _sideControls.Sync();
    }
}
