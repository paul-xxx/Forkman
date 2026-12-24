using System;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Hoditman.Core.Cassette;
using Hoditman.Core.Library;
using Hoditman.Droid.Core;
using RepeatMode = Hoditman.Droid.Core.RepeatMode;

namespace Hoditman.Droid.Ui;

/// <summary>
/// Слой «плеер» (Now Playing) — перенос PlayerLayer из MainWindow.xaml Windows-плеера:
/// фон из размытой обложки с затемнением, шапка ⌄ / очередь / ⋮, обложка 1:1 (62 % ширины),
/// строка формата с HR, громкость · название · избранное, исполнитель, альбом,
/// полоса перемотки, время, транспорт «повтор · назад · play · вперёд · перемешать».
/// Вместо обложки может стоять кассета (Visualizer).
/// </summary>
public sealed class PlayerScreen
{
    private readonly Activity _host;
    private readonly PlayerHub _hub = PlayerHub.Instance;

    public FrameLayout Root { get; }

    private readonly FrameLayout _backdrop;
    private readonly ImageView _backdropImage;
    private readonly LinearLayout _content;
    private readonly ArtArea _artArea;
    private readonly LinearLayout _artGroup;
    private readonly FrameLayout _coverFrame;
    private readonly ImageView _coverImage;
    private readonly ImageView _coverPlaceholder;
    private readonly TextView _format;
    private readonly ImageView _hr;
    private readonly TextView _title;
    private readonly TextView _artist;
    private readonly TextView _album;
    private readonly IconButton _volumeButton;
    private readonly IconButton _favorite;
    private readonly CassetteHost _cassetteHost;
    private readonly CassetteView _cassette;
    private readonly LyricsView _lyricsView;
    private readonly IconButton _lyricsButton;
    private Lyrics? _lyrics;
    private bool _lyricsOn, _lyricsShown;
    private int _lyricsRun;
    private readonly TrackSlider _seek;
    private readonly TextView _timeNow;
    private readonly TextView _timeTotal;
    private readonly TextView _queuePosition;
    private readonly IconButton _play;
    private readonly IconButton _repeat;
    private readonly IconButton _shuffle;
    private readonly VolumeCapsule _volume;
    private readonly CassetteControls _sideControls;
    private readonly View[] _upright;           // всё, чего нет в режиме «кассета на весь экран»

    private bool _cassetteScreen;
    private LibraryTrack? _shownTrack;
    private int _shownIndex = -1;
    private string? _shownCover;
    private bool? _shownPlaying;
    private bool? _shownFavorite;
    private int _insetTop, _insetBottom;
    private bool _open, _fullCassette;
    private int _swiped;                        // трек сменён свайпом: новый въезжает с той же стороны

    /// <summary>Кассета на весь экран (телефон боком): окно прячет системные панели.</summary>
    public event Action<bool>? FullCassetteChanged;

    public event Action? CollapseRequested;
    public event Action? QueueRequested;
    public event Action<View>? MenuRequested;
    /// <summary>Свайп вниз: палец тянет плеер (px от исходного места).</summary>
    public event Action<float>? Dragging;
    /// <summary>Палец отпущен: смещение (px) и скорость вниз (px/с).</summary>
    public event Action<float, float>? DragReleased;

    public PlayerScreen(Activity host)
    {
        _host = host;
        var root = new SwipeLayout(host, +1) { Clickable = true };
        root.CanStart = () => !_volume!.IsOpen;
        root.Dragging += dy => Dragging?.Invoke(dy);
        root.Released += (dy, velocity) => DragReleased?.Invoke(dy, velocity);
        root.CanStartSideways = InArtArea;
        root.CanStartAt = (x, y) => !_lyricsShown || !InArtArea(x, y);      // по тексту вниз — листать, а не сворачивать
        root.SideDragging += OnSideDrag;
        root.SideReleased += OnSideReleased;
        root.LayoutChange += (_, _) => Root!.Post(UpdateFullCassette);
        Root = root;
        Root.SetBackgroundColor(Color.Black);

        // ── фон: радиальный градиент + размытая обложка + затемнение (Backdrop) ──────
        _backdrop = new FrameLayout(host);
        var radial = new GradientDrawable();
        radial.SetGradientType(GradientType.RadialGradient);
        radial.SetColors(new[] { unchecked((int)0xFF4A4A4A), unchecked((int)0xFF2C2C2C), unchecked((int)0xFF141414) });
        radial.SetGradientCenter(0.5f, 0.28f);
        radial.SetGradientRadius(host.Resources!.DisplayMetrics!.HeightPixels * 0.62f);
        _backdrop.Background = radial;
        _backdropImage = new ImageView(host) { Alpha = 0.6f };
        _backdropImage.SetScaleType(ImageView.ScaleType.CenterCrop);
        if (Build.VERSION.SdkInt >= BuildVersionCodes.S)
            _backdropImage.SetRenderEffect(RenderEffect.CreateBlurEffect(Skin.Dp(30), Skin.Dp(30), Shader.TileMode.Clamp!));
        _backdrop.AddView(_backdropImage, Fill());
        var dim = new View(host);
        dim.SetBackgroundColor(new Color(unchecked((int)0x59000000)));
        _backdrop.AddView(dim, Fill());
        var dimmer = new ImageView(host);
        dimmer.SetScaleType(ImageView.ScaleType.FitXy);
        dimmer.SetImageBitmap(Assets.Bitmap("ui/background_dimmer.png"));
        _backdrop.AddView(dimmer, Fill());
        Root.AddView(_backdrop, Fill());

        _content = Skin.Column();
        Root.AddView(_content, Fill());

        // ── шапка 56: ⌄ свернуть · (заголовок) · очередь · меню ─────────────────
        var bar = Skin.Row2();
        bar.SetPadding(Skin.Dp(8), 0, Skin.Dp(8), 0);
        var collapse = new IconButton(host, Icon.Collapse);
        collapse.Clicked += () => CollapseRequested?.Invoke();
        bar.AddView(collapse, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        bar.AddView(new View(host), Skin.Lp(0, 1, 1f));
        _lyricsButton = new IconButton(host, Icon.Lyrics) { Visibility = ViewStates.Gone, ContentDescription = Tr.S(Resource.String.lyrics) };
        _lyricsButton.Clicked += () => ShowLyrics(!_lyricsOn);
        var lyricsLp = Skin.Lp(Skin.Dp(40), Skin.Dp(40));
        lyricsLp.RightMargin = Skin.Dp(2);
        bar.AddView(_lyricsButton, lyricsLp);
        var queue = new IconButton(host, Icon.Queue);
        queue.Clicked += () => QueueRequested?.Invoke();
        bar.AddView(queue, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        var menu = new IconButton(host, Icon.Menu);
        menu.Clicked += () => MenuRequested?.Invoke(menu);
        var menuLp = Skin.Lp(Skin.Dp(40), Skin.Dp(40));
        menuLp.LeftMargin = Skin.Dp(2);
        bar.AddView(menu, menuLp);
        _content.AddView(bar, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(56)));

        // ── область обложки ─────────────────────────────────────────────────────
        _artArea = new ArtArea(host);
        _content.AddView(_artArea, Skin.Lp(ViewGroup.LayoutParams.MatchParent, 0, 1f));

        _artGroup = Skin.Column();
        _artGroup.SetGravity(GravityFlags.CenterHorizontal);
        _artArea.AddView(_artGroup, Fill());

        _artGroup.AddView(new View(host), Skin.Lp(1, 0, 1f));

        _coverFrame = new FrameLayout(host);
        _coverFrame.SetBackgroundColor(new Color(unchecked((int)0xFF262626)));
        _coverFrame.Elevation = Skin.Dp(18);
        _coverFrame.OutlineProvider = ViewOutlineProvider.Bounds;
        _coverPlaceholder = new ImageView(host);
        _coverPlaceholder.SetScaleType(ImageView.ScaleType.FitXy);
        _coverPlaceholder.SetImageBitmap(Assets.Bitmap("ui/no_track.png"));
        _coverFrame.AddView(_coverPlaceholder, Fill());
        _coverImage = new ImageView(host);
        _coverImage.SetScaleType(ImageView.ScaleType.CenterCrop);
        _coverFrame.AddView(_coverImage, Fill());
        _coverFrame.Clickable = true;
        _coverFrame.Click += (_, _) => ToggleCassette();
        _artGroup.AddView(_coverFrame, Skin.Lp(Skin.Dp(280), Skin.Dp(280)));
        _artArea.CoverFrame = _coverFrame;

        // формат + HR
        var formatRow = Skin.Row2();
        formatRow.SetGravity(GravityFlags.Center);
        _format = Skin.Label("", 13, Skin.Accent);
        formatRow.AddView(_format);
        _hr = new ImageView(host) { Visibility = ViewStates.Gone };
        _hr.SetImageBitmap(Assets.Bitmap("ui/hr_mark.png"));
        _hr.SetScaleType(ImageView.ScaleType.FitCenter);
        var hrLp = Skin.Lp(Skin.Dp(24), Skin.Dp(14));
        hrLp.LeftMargin = Skin.Dp(7);
        hrLp.TopMargin = Skin.Dp(1);
        formatRow.AddView(_hr, hrLp);
        var formatLp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        formatLp.TopMargin = Skin.Dp(24);
        _artGroup.AddView(formatRow, formatLp);

        // громкость · название · избранное (высота 44)
        var titleRow = new FrameLayout(host);
        _title = Skin.Label(Tr.S(Resource.String.nothing_playing), 23, Skin.Text, Skin.Light);
        _title.Gravity = GravityFlags.Center;
        _title.SetSingleLine(true);
        _title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        var titleLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent,
                                                   GravityFlags.CenterVertical);
        titleLp.LeftMargin = titleLp.RightMargin = Skin.Dp(60);
        titleRow.AddView(_title, titleLp);

        _volumeButton = new IconButton(host, Icon.Speaker, unchecked((int)0xFFFFFFFF));
        _volumeButton.Vector!.Alpha = 0.7f;
        _volumeButton.Clicked += () => _volume!.Toggle(_volumeButton);
        var volLp = new FrameLayout.LayoutParams(Skin.Dp(44), Skin.Dp(44), GravityFlags.Left | GravityFlags.CenterVertical);
        volLp.LeftMargin = Skin.Dp(10);
        titleRow.AddView(_volumeButton, volLp);

        _favorite = new IconButton(host, "favorite_off", 34);
        _favorite.Image!.Alpha = 0.7f;
        _favorite.Clicked += ToggleFavorite;
        var favLp = new FrameLayout.LayoutParams(Skin.Dp(44), Skin.Dp(44), GravityFlags.Right | GravityFlags.CenterVertical);
        favLp.RightMargin = Skin.Dp(10);
        titleRow.AddView(_favorite, favLp);
        var titleRowLp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(44));
        titleRowLp.TopMargin = Skin.Dp(8);
        _artGroup.AddView(titleRow, titleRowLp);

        _artist = Meta(host);
        var artistLp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        artistLp.SetMargins(Skin.Dp(24), Skin.Dp(8), Skin.Dp(24), 0);
        _artGroup.AddView(_artist, artistLp);
        _album = Meta(host);
        var albumLp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        albumLp.SetMargins(Skin.Dp(24), Skin.Dp(6), Skin.Dp(24), 0);
        _artGroup.AddView(_album, albumLp);

        _artGroup.AddView(new View(host), Skin.Lp(1, 0, 1.3f));

        // кассета на месте обложки (Margin 10,4,10,0)
        _cassetteHost = new CassetteHost(host) { Visibility = ViewStates.Gone };
        _cassette = new CassetteView(host) { CropToBody = true };
        _cassette.Elevation = Skin.Dp(16);
        _cassetteHost.AddView(_cassette);
        _cassette.ReelHeld += force =>
        {
            _hub.HoldReel(force);
            CheckTorn();
        };
        _cassette.Tape = () => { var chew = _hub.Engine.Chain.Chew; return (chew.Speed, chew.SlackSeconds, chew.Active); };
        // катушки идут за настоящей скоростью плёнки, заметнее, чем слышно; порванная крутится вхолостую
        _cassette.Rate = () =>
        {
            if (_cassette.Torn) return 1;
            double speed = _hub.Engine.Chain.Chew.Speed;
            if (_hub.Engine.WindSpeed > 1) return _hub.Engine.WindSpeed;
            return speed < 1 ? Math.Max(0, 1 - (1 - speed) * 3) : 1 + (speed - 1) * 4;
        };
        var cassetteLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        cassetteLp.SetMargins(Skin.Dp(10), Skin.Dp(4), Skin.Dp(10), 0);
        _artArea.AddView(_cassetteHost, cassetteLp);

        // текст песни на том же месте, под ним — размытая обложка
        _lyricsView = new LyricsView(host) { Visibility = ViewStates.Gone, Position = () => _hub.Position };
        _lyricsView.SeekRequested += seconds =>
        {
            _hub.Seek(seconds);
            UpdateProgress();
            _lyricsView.Update(seconds);
        };
        _artArea.AddView(_lyricsView, Fill());

        // ── перемотка (Margin 14,10,14,0) ───────────────────────────────────────
        _seek = new TrackSlider(host);
        // музыка перематывается, когда ползунок отпустят; катушки идут за пальцем сразу
        _seek.Changing += v => { _timeNow!.Text = Skin.Time(v); ScrubCassette(v); };
        _seek.Committed += v => { if (Math.Abs(v - _hub.Position) > 0.05) _hub.Seek(v); ScrubCassette(null); };
        var seekLp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        seekLp.SetMargins(Skin.Dp(14), Skin.Dp(10), Skin.Dp(14), 0);
        _content.AddView(_seek, seekLp);

        var times = new FrameLayout(host);
        _timeNow = Skin.Label("00:00", 12, Skin.Text);
        times.AddView(_timeNow, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Left));
        _queuePosition = Skin.Label("", 12, Skin.Text2);
        times.AddView(_queuePosition, new FrameLayout.LayoutParams(-2, -2, GravityFlags.CenterHorizontal));
        _timeTotal = Skin.Label("00:00", 12, Skin.Text);
        times.AddView(_timeTotal, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Right));
        var timesLp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        timesLp.SetMargins(Skin.Dp(20), 0, Skin.Dp(20), 0);
        _content.AddView(times, timesLp);

        // ── транспорт (Margin 10,14,10,26, высота 66) ──────────────────────────
        var transport = new FrameLayout(host);
        _repeat = new IconButton(host, "repeat_all", 36);
        _repeat.Image!.Alpha = 0.5f;
        _repeat.Clicked += () => { _hub.CycleRepeat(); UpdateTransport(animate: true); };
        transport.AddView(_repeat, new FrameLayout.LayoutParams(Skin.Dp(46), Skin.Dp(46), GravityFlags.Left | GravityFlags.CenterVertical));

        var center = Skin.Row2();
        var prev = new IconButton(host, "prev", 48);
        prev.Clicked += () => Step(-1);
        var both = new BothKeys(on => _hub.Engine.Fast = on);
        center.AddView(prev, Skin.Lp(Skin.Dp(48), Skin.Dp(48)));
        _play = new IconButton(host, "play", 64);
        _play.Clicked += () => { if (both.Swallow) return; _hub.TogglePlay(); UpdateTransport(animate: true); };
        var playLp = Skin.Lp(Skin.Dp(64), Skin.Dp(64));
        playLp.LeftMargin = playLp.RightMargin = Skin.Dp(18);
        center.AddView(_play, playLp);
        var next = new IconButton(host, "next", 48);
        next.Clicked += () => { if (!both.Swallow) Step(1); };
        both.Watch(_play, next);
        center.AddView(next, Skin.Lp(Skin.Dp(48), Skin.Dp(48)));
        transport.AddView(center, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Center));

        _shuffle = new IconButton(host, "shuffle", 36);
        _shuffle.Image!.Alpha = 0.5f;
        _shuffle.Clicked += () => { _hub.ToggleShuffle(); UpdateTransport(animate: true); };
        transport.AddView(_shuffle, new FrameLayout.LayoutParams(Skin.Dp(46), Skin.Dp(46), GravityFlags.Right | GravityFlags.CenterVertical));
        var transportLp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(66));
        transportLp.SetMargins(Skin.Dp(10), Skin.Dp(14), Skin.Dp(10), Skin.Dp(26));
        _content.AddView(transport, transportLp);

        // телефон боком + кассета: управление лежит на самой кассете
        _sideControls = new CassetteControls(host) { Visibility = ViewStates.Gone, Under = _cassette };
        _sideControls.CollapseRequested += () => CollapseRequested?.Invoke();
        _sideControls.StepRequested += Step;
        _sideControls.Scrubbing += ScrubCassette;
        _sideControls.QueueRequested += () => QueueRequested?.Invoke();
        _sideControls.MenuRequested += v => MenuRequested?.Invoke(v);
        _sideControls.LyricsRequested += () => ShowLyrics(true);
        Root.AddView(_sideControls, Fill());
        _upright = new View[] { bar, _seek, times, transport };

        // капсула громкости поверх всего слоя
        _volume = new VolumeCapsule(host, Root);
        _volume.Changed += UpdateVolumeIcon;
        UpdateVolumeIcon();
    }

    private static FrameLayout.LayoutParams Fill() => new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);

    private static TextView Meta(Context context)
    {
        var tv = Skin.Label("", 15, Skin.MetaText, Skin.Light);
        tv.Gravity = GravityFlags.Center;
        tv.SetSingleLine(true);
        tv.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        return tv;
    }

    /// <summary>Отступы под строку состояния и панель навигации: фон уходит под них, содержимое — нет.</summary>
    public void ApplyInsets(int top, int bottom)
    {
        _insetTop = top;
        _insetBottom = bottom;
        ApplyPadding();
    }

    private void ApplyPadding()
    {
        if (_fullCassette) _content.SetPadding(0, 0, 0, 0);
        else _content.SetPadding(0, _insetTop, 0, _insetBottom);
    }

    /// <summary>Слой плеера открыт (его открывает и закрывает окно).</summary>
    public bool Open
    {
        set
        {
            _open = value;
            UpdateFullCassette();
        }
    }

    /// <summary>Телефон боком и на экране кассета — она занимает всё место, кнопки ложатся на неё.</summary>
    private void UpdateFullCassette()
    {
        bool full = _open && _cassetteScreen && !_lyricsShown && Root.Width > Root.Height * 1.05f;
        if (full == _fullCassette) return;
        _fullCassette = full;
        foreach (var view in _upright) view.Visibility = full ? ViewStates.Gone : ViewStates.Visible;
        var lp = (ViewGroup.MarginLayoutParams)_cassetteHost.LayoutParameters!;
        if (full) lp.SetMargins(0, 0, 0, 0);
        else lp.SetMargins(Skin.Dp(10), Skin.Dp(4), Skin.Dp(10), 0);
        _cassetteHost.LayoutParameters = lp;
        ApplyPadding();
        _sideControls.Animate()!.Cancel();
        if (full)
        {
            _volume.Close();
            _sideControls.Update();
            _sideControls.UpdateProgress();
            _sideControls.ShowControls(true, animate: false);
            _sideControls.Alpha = 0f;
            _sideControls.Visibility = ViewStates.Visible;
            _sideControls.Animate()!.Alpha(1f).SetDuration(420).Start();
        }
        else _sideControls.Visibility = ViewStates.Gone;
        FullCassetteChanged?.Invoke(full);
    }

    // ── свайп влево / вправо: трек листается, обложка едет за пальцем ────────────
    private bool InArtArea(float rawX, float rawY)
    {
        var at = new int[2];
        _artArea.GetLocationOnScreen(at);
        if (rawX < at[0] || rawX > at[0] + _artArea.Width || rawY < at[1] || rawY > at[1] + _artArea.Height) return false;
        if (!_fullCassette) return true;
        // полоса перемотки и кнопки лежат на нижней трети кассеты — там листать нельзя
        return rawY < at[1] + _artArea.Height * 0.66f;
    }

    /// <summary>Что едет за пальцем и насколько: обложка целиком, подписи чуть отстают.</summary>
    private (View View, float Ratio)[] SlidingParts() => _lyricsShown
        ? new (View, float)[] { (_lyricsView, 1f) }
        : _cassetteScreen
        ? new (View, float)[] { (_cassetteHost, 1f) }
        : new (View, float)[]
        {
            (_coverFrame, 1f), ((View)_format.Parent!, 0.3f), (_title, 0.22f), (_artist, 0.18f), (_album, 0.14f)
        };

    // Обложка на резинке: до порога палец её натягивает, и отпущенная она пружинит обратно —
    // случайное касание трек не переключит. На пороге один удар вибрации, обложка «срывается»
    // и идёт за пальцем: теперь отпустить — значит переключить. Резкий рывок листает и без порога.
    private const float FlickSpeed = 1100, FlickTravel = 28;      // dp/с и dp
    private float _pull;                      // смещение пальца
    private float _loose;                     // 0 — на резинке, 1 — сорвалась и едет за пальцем
    private bool _armed, _hit;                // порог пройден; удар в этом жесте уже был
    private Android.Animation.ValueAnimator? _looseAnimator;
    private Action? _commitSwipe;             // переключение, которое ждёт, пока обложка улетит

    private float Threshold => Math.Min(_artArea.Width * 0.30f, Skin.Dp(150));

    /// <summary>Где стоит обложка, когда палец сдвинут на <paramref name="dx"/>.</summary>
    private float Stretch(float dx, bool canStep)
    {
        float limit = Math.Max(1f, Threshold), travel = Math.Abs(dx);
        // резинка: чем дальше тянешь, тем туже (в конце очереди — совсем тугая)
        float rubber = (canStep ? 0.62f : 0.30f) * limit * (1f - MathF.Exp(-1.1f * travel / limit));
        return Math.Sign(dx) * (rubber + (travel - rubber) * _loose);
    }

    private void PlaceParts()
    {
        float width = Math.Max(1, _artArea.Width);
        float x = Stretch(_pull, _hub.CanStep(_pull < 0 ? 1 : -1));
        foreach (var (view, ratio) in SlidingParts())
        {
            view.TranslationX = x * ratio;
            // обложка бледнеет слегка, подписи гаснут быстрее и не наезжают на значки по краям
            view.Alpha = 1f - Math.Min(1f, Math.Abs(x) / width * (ratio >= 1f ? 0.55f : 1.8f));
        }
    }

    private void Arm(bool armed)
    {
        if (_armed == armed) return;
        _armed = armed;
        if (armed && !_hit)
        {
            _hit = true;                      // один удар за жест, даже если палец гуляет у порога
            Haptics.Hit();
        }
        _looseAnimator?.Cancel();
        var animator = Android.Animation.ValueAnimator.OfFloat(_loose, armed ? 1f : 0f)!;
        animator.SetDuration(armed ? 150 : 200);
        animator.SetInterpolator(armed ? new OvershootInterpolator(1.6f) : new DecelerateInterpolator(2f));
        animator.Update += (_, a) =>
        {
            if (!ReferenceEquals(_looseAnimator, animator) || a.Animation?.AnimatedValue is not Java.Lang.Float f) return;
            _loose = f.FloatValue();
            PlaceParts();
        };
        _looseAnimator = animator;
        animator.Start();
    }

    private void ResetPull()
    {
        var animator = _looseAnimator;
        _looseAnimator = null;
        animator?.Cancel();
        _pull = _loose = 0f;
        _armed = _hit = false;
    }

    private void OnSideDrag(float dx)
    {
        // прошлая обложка ещё улетает, а палец уже тянет снова: сначала досчитать то переключение
        CommitSwipe();
        foreach (var (view, _) in SlidingParts()) view.Animate()!.Cancel();
        int direction = dx < 0 ? 1 : -1;
        // назад порог чуть ближе (0,8), чтобы на самой границе не дрожало
        bool pastLimit = Math.Abs(dx) > Threshold * (_armed ? 0.8f : 1f);
        bool turned = _pull != 0 && Math.Sign(dx) != Math.Sign(_pull);
        _pull = dx;
        Arm(pastLimit && !turned && _hub.CanStep(direction));
        PlaceParts();
    }

    private void OnSideReleased(float dx, float velocity)
    {
        int direction = dx < 0 ? 1 : -1;
        bool sameWay = Math.Sign(velocity) == Math.Sign(dx);
        bool flick = sameWay && Math.Abs(velocity) > FlickSpeed * Skin.Density && Math.Abs(dx) > Skin.Dp((int)FlickTravel);
        bool thrownBack = !sameWay && Math.Abs(velocity) > 500 * Skin.Density;      // передумал: рывок обратно
        bool go = dx != 0 && _hub.CanStep(direction) && (flick || (_armed && !thrownBack));
        if (go && !_hit) Haptics.Hit();
        ResetPull();
        if (!go)
        {
            foreach (var (view, _) in SlidingParts())
                view.Animate()!.TranslationX(0f).Alpha(1f).SetStartDelay(0).SetDuration(480)
                    .SetInterpolator(new SpringBack())!.Start();
            return;
        }
        ThrowTrack(direction);
    }

    /// <summary>Кнопки «назад»/«вперёд»: кассета уезжает и меняется так же, как при свайпе.</summary>
    public void Step(int direction)
    {
        bool cassette = _cassetteScreen && !_lyricsShown && Root.Visibility == ViewStates.Visible;
        if (cassette && _commitSwipe is null && _hub.CanStep(direction)) { ThrowTrack(direction); return; }
        if (direction > 0) _hub.Next();
        else _hub.Previous();
    }

    /// <summary>Нынешняя кассета (обложка, текст) уезжает в сторону; на её место въедет новый трек.</summary>
    private void ThrowTrack(int direction)
    {
        _commitSwipe = () =>
        {
            _swiped = direction;
            var before = _hub.Current;
            if (direction > 0) _hub.Next();
            else _hub.Previous();
            // трек не сменился (очередь изменилась под пальцем) — возвращаем обложку
            if (PlayerHub.SameTrack(before, _hub.Current)) SlideIn(direction);
            else UpdateNowPlaying();
            _swiped = 0;
        };
        float width = Math.Max(1, _artArea.Width);
        var parts = SlidingParts();
        for (int i = 0; i < parts.Length; i++)
        {
            var animator = parts[i].View.Animate()!.TranslationX(-direction * width * parts[i].Ratio).Alpha(0f).SetStartDelay(0)
                .SetDuration(140).SetInterpolator(new AccelerateInterpolator(1.2f))!;
            if (i == 0) animator.WithEndAction(new Java.Lang.Runnable(CommitSwipe));
            animator.Start();
        }
    }

    private void CommitSwipe()
    {
        var commit = _commitSwipe;
        _commitSwipe = null;
        commit?.Invoke();
    }

    /// <summary>Отпущенная резинка: проскакивает место, чуть качается и замирает.</summary>
    private sealed class SpringBack : Java.Lang.Object, Android.Animation.ITimeInterpolator
    {
        public float GetInterpolation(float t)
            => t >= 1f ? 1f : 1f - MathF.Exp(-5.5f * t) * MathF.Cos(2.4f * MathF.PI * t);
    }

    /// <summary>Новая обложка (или кассета) въезжает с той стороны, куда листали.</summary>
    private void SlideIn(int direction)
    {
        float width = Math.Max(1, _artArea.Width);
        int i = 0;
        foreach (var (view, ratio) in SlidingParts())
        {
            view.Animate()!.Cancel();
            view.TranslationX = direction * width * 0.6f * ratio;
            view.Alpha = 0f;
            view.Animate()!.TranslationX(0f).Alpha(1f).SetDuration(300).SetStartDelay(20 * i++)
                .SetInterpolator(new DecelerateInterpolator(2f))!.Start();
        }
    }

    // ── обложка для полёта в мини-плеер (CoverFlight) ─────────────────────────────
    public Bitmap? CoverBitmap => Images.Load(_shownCover, 1024) ?? Assets.Bitmap("ui/no_track.png");

    /// <summary>Место большой обложки.</summary>
    public RectF? CoverRect(View ancestor) => CoverFlight.RectIn(_coverFrame, ancestor);

    /// <summary>Обложка в полёте: её место на экране плеера пустует.</summary>
    public void SetCoverAway(bool away) => _coverFrame.Visibility = away ? ViewStates.Invisible : ViewStates.Visible;

    public bool VolumeOpen => _volume.IsOpen;
    public void CloseVolume() => _volume.Close();
    public bool CassetteScreen => _cassetteScreen;

    // ── кассета (Visualizer): переворот, как ShowCassetteScreen ─────────────────
    public void ToggleCassette()
    {
        if (_lyricsShown)
        {
            ShowLyrics(false);                  // из текста — сразу на кассету
            if (_cassetteScreen) return;
        }
        ShowCassette(!_cassetteScreen, animate: true);
    }

    // ── текст песни ─────────────────────────────────────────────────────────────
    // Значок виден, только когда текст есть. Включённый текст остаётся включённым: у трека
    // без текста покажется обложка, у следующего с текстом — снова текст.
    public bool LyricsShown => _lyricsShown;
#if TESTBUILD
    internal LyricsView LyricsForTest => _lyricsView;
    internal bool HasLyricsForTest => _lyricsButton.Visibility == ViewStates.Visible;
#endif

    public void ShowLyrics(bool on)
    {
        _lyricsOn = on;
        UpdateLyricsScreen();
    }

    private async void LoadLyrics(LibraryTrack? track)
    {
        int run = ++_lyricsRun;
        var lyrics = track is null ? null : await Task.Run(() => ReadLyrics(track));
        if (run != _lyricsRun) return;          // уже выбрали другой трек
        _lyrics = lyrics;
        _lyricsView.Show(lyrics);
        _lyricsButton.Visibility = lyrics is null ? ViewStates.Gone : ViewStates.Visible;
        _sideControls.HasLyrics = lyrics is not null;
        UpdateLyricsScreen();
    }

    internal static Lyrics? ReadLyrics(LibraryTrack track)
    {
        if (track.IsStream) return null;
        try
        {
            using var file = Hoditman.Droid.Audio.AudioSource.FromUri(Android.Net.Uri.Parse(track.Uri)!).OpenStream();
            if (!file.CanSeek) { Files.Log("lyrics: no seek: " + track.FileName); return null; }
            return LyricsReader.Read(file);
        }
        catch (Exception ex) { Files.Log("lyrics: " + track.FileName + ": " + ex.Message); return null; }
    }

    /// <summary>Текст проявляется на месте обложки или кассеты; фон — размытая обложка.</summary>
    private void UpdateLyricsScreen()
    {
        bool show = _lyricsOn && _lyrics is not null;
        _lyricsButton.Vector!.Color = show ? Skin.Accent : unchecked((int)0xE6FFFFFF);
        if (show == _lyricsShown) return;
        _lyricsShown = show;
        UpdateFullCassette();

        View host = _cassetteScreen ? _cassetteHost : _artGroup;
        _backdrop.Animate()!.Cancel();
        _backdrop.Animate()!.Alpha(show || !_cassetteScreen ? 1f : 0f).SetDuration(420).Start();
        host.Animate()!.Cancel();
        _lyricsView.Animate()!.Cancel();
        if (show)
        {
            _lyricsView.TranslationX = 0f;
            _lyricsView.TranslationY = Skin.Dp(24);
            _lyricsView.Alpha = 0f;
            _lyricsView.Visibility = ViewStates.Visible;
            _lyricsView.Update(_hub.Position, animate: false);
        }
        else
        {
            host.Visibility = ViewStates.Visible;
            host.ScaleX = host.ScaleY = 1f;
        }
        host.Animate()!.Alpha(show ? 0f : 1f).SetDuration(260).WithEndAction(new Java.Lang.Runnable(() =>
        {
            if (_lyricsShown) _artGroup.Visibility = _cassetteHost.Visibility = ViewStates.Invisible;
        }))!.Start();
        _lyricsView.Animate()!.Alpha(show ? 1f : 0f).TranslationY(0f).SetStartDelay(0).SetDuration(320).SetInterpolator(new DecelerateInterpolator(2f))!
            .WithEndAction(new Java.Lang.Runnable(() => { if (!_lyricsShown) _lyricsView.Visibility = ViewStates.Gone; }))!.Start();
    }

    public void ShowCassette(bool cassette, bool animate)
    {
        if (_cassetteScreen == cassette && animate) return;
        _cassetteScreen = cassette;
        _hub.SetCassetteScreen(cassette);
        UpdateCassette();
        UpdateFullCassette();

        View from = cassette ? _artGroup : _cassetteHost, to = cassette ? _cassetteHost : _artGroup;
        _backdrop.Animate()!.Cancel();
        if (!animate)
        {
            _backdrop.Alpha = cassette ? 0f : 1f;
            from.Visibility = ViewStates.Gone;
            to.Visibility = ViewStates.Visible;
            to.ScaleX = to.ScaleY = 1f;
            return;
        }
        // размытая обложка за кассетой уходит в чёрный и возвращается вместе с обложкой
        _backdrop.Animate()!.Alpha(cassette ? 0f : 1f).SetDuration(cassette ? 700 : 500)
            .SetInterpolator(new AccelerateDecelerateInterpolator())!.Start();
        from.Animate()!.Cancel();
        from.Animate()!.ScaleX(0f).ScaleY(0.94f).SetDuration(170).SetInterpolator(new AccelerateInterpolator(1.5f))!
            .WithEndAction(new Java.Lang.Runnable(() =>
            {
                if (_cassetteScreen != cassette) return;
                from.Visibility = ViewStates.Gone;
                from.ScaleX = from.ScaleY = 1f;
                to.Visibility = ViewStates.Visible;
                to.ScaleX = 0f;
                to.ScaleY = 0.94f;
                to.Animate()!.ScaleX(1f).ScaleY(1f).SetDuration(300).SetInterpolator(new OvershootInterpolator(0.9f))!.Start();
            }))!.Start();
    }

#if TESTBUILD
    internal CassetteView CassetteForTest => _cassette;
#endif

    /// <summary>Плёнку зажевало: катушки встают, дёргаются и догоняют, корпус вздрагивает.
    /// Слабая встряска только притормаживает катушки.</summary>
    public void Chew(float power)
    {
        if (!_cassetteScreen || _lyricsShown || Root.Visibility != ViewStates.Visible) return;
        if (power < Hoditman.Core.Sound.TapeChew.StrongShake)
        {
            return;                                       // катушки притормозят сами, вслед за плёнкой
        }
        _cassette.PlayState = PlayState.Paused;
        _cassette.PostDelayed(() => { if (_hub.IsPlaying) _cassette.PlayState = PlayState.FastForward; }, 420);
        _cassette.PostDelayed(() => _cassette.PlayState = _hub.IsPlaying ? PlayState.Playing : PlayState.Paused, 900);
        float way = Skin.Dp(7) * (0.5f + power);
        var jolt = Android.Animation.ObjectAnimator.OfFloat(_cassetteHost, "translationX", 0f, way, -way * 0.7f, way * 0.4f, -way * 0.2f, 0f)!;
        jolt.SetDuration(380);
        jolt.Start();
    }

    public void UpdateCassette()
    {
        var track = _hub.Current;
        _cassette.Kind = CassetteChoice.Dress(track?.Cassette ?? CassetteKind.Chf);
        _cassette.TitleText = _title.Text ?? "";
        _cassette.ArtistText = _artist.Text ?? "";
        _cassette.PlayState = _hub.IsPlaying ? PlayState.Playing : PlayState.Paused;
    }

    // ── обновление ──────────────────────────────────────────────────────────────
    public void Refresh()
    {
        UpdateNowPlaying();
        UpdateTransport(animate: false);
        UpdateProgress();
    }

    public void UpdateNowPlaying()
    {
        var track = _hub.Current;
        bool changed = !PlayerHub.SameTrack(track, _shownTrack) && !(track is null && _shownTrack is null);
        int direction = _hub.CurrentIndex >= _shownIndex ? 1 : -1;
        _shownTrack = track;
        _shownIndex = _hub.CurrentIndex;

        if (track is null)
        {
            _title.Text = Tr.S(Resource.String.nothing_playing);
            _artist.Text = "";
            _album.Text = "";
            _format.Text = "";
            _hr.Visibility = ViewStates.Gone;
            SetCover(null);
            UpdateCassette();
            LoadLyrics(null);
            return;
        }

        _title.Text = _hub.TagTitle.Length > 0 ? _hub.TagTitle : track.FileTitle;
        _artist.Text = _hub.TagArtist.Length > 0 ? _hub.TagArtist : track.Artist;
        _album.Text = _hub.TagAlbum.Length > 0 ? _hub.TagAlbum : track.Album;
        _format.Text = _hub.Format.Label;
        _hr.Visibility = _hub.Format.IsHiRes ? ViewStates.Visible : ViewStates.Gone;
        SetCover(_hub.CoverPath ?? track.Cover);
        UpdateCassette();
        _lyricsView.SetTrack(_title.Text, _artist.Text);
        if (changed) LoadLyrics(track);
        _shownFavorite = null;
        UpdateTransport(animate: false);

        if (changed) AnimateTrackIn(direction);
    }

    /// <summary>Новый трек въезжает сбоку (44 dp) и проявляется; обложка чуть раньше текста.</summary>
    private void AnimateTrackIn(int direction)
    {
        if (Root.Visibility != ViewStates.Visible) return;
        if (_swiped != 0) { SlideIn(_swiped); return; }
        if (_artGroup.Visibility != ViewStates.Visible) return;
        View[] parts = { _coverFrame, (View)_format.Parent!, _title, _artist, _album };
        int i = 0;
        foreach (var part in parts)
        {
            part.Animate()!.Cancel();
            part.TranslationX = direction * Skin.Dp(44);
            part.Alpha = 0f;
            part.Animate()!.TranslationX(0f).Alpha(1f).SetDuration(340).SetStartDelay(30 * i++)
                .SetInterpolator(new DecelerateInterpolator(1.6f))!.Start();
        }
        _backdropImage.Alpha = 0.2f;
        _backdropImage.Animate()!.Alpha(0.6f).SetDuration(600).Start();
    }

    private void SetCover(string? path)
    {
        if (path == _shownCover && path is not null) return;
        _shownCover = path;
        var bmp = Images.Load(path, 1024);
        _coverImage.SetImageBitmap(bmp);
        _coverPlaceholder.Visibility = bmp is null ? ViewStates.Visible : ViewStates.Gone;
        _backdropImage.SetImageBitmap(Images.Blurred(bmp));
    }

    public void UpdateTransport(bool animate)
    {
        if (_fullCassette) _sideControls.Update();
        bool playing = _hub.IsPlaying;
        if (_shownPlaying != playing)
        {
            _play.SetAsset(playing ? "pause" : "play");
            if (animate && _shownPlaying is not null)
            {
                _play.Image!.ScaleX = _play.Image.ScaleY = 0.82f;
                _play.Image.Animate()!.ScaleX(1f).ScaleY(1f).SetDuration(380)
                    .SetInterpolator(new OvershootInterpolator(1.4f))!.Start();
            }
            _shownPlaying = playing;
            _cassette.PlayState = playing ? PlayState.Playing : PlayState.Paused;
        }

        // как в A300: «все» и «выкл» — одна картинка (выкл приглушена), «один» — со значком 1
        _repeat.SetAsset(_hub.Repeat == RepeatMode.One ? "repeat_one" : "repeat_all");
        float repeatAlpha = _hub.Repeat == RepeatMode.Off ? 0.5f : 1f;
        float shuffleAlpha = _hub.Shuffle ? 1f : 0.5f;
        if (animate)
        {
            _repeat.Image!.Animate()!.Alpha(repeatAlpha).SetDuration(200).Start();
            _shuffle.Image!.Animate()!.Alpha(shuffleAlpha).SetDuration(200).Start();
        }
        else
        {
            _repeat.Image!.Alpha = repeatAlpha;
            _shuffle.Image!.Alpha = shuffleAlpha;
        }

        bool favorite = _hub.IsFavorite(_hub.Current);
        if (_shownFavorite != favorite)
        {
            _favorite.SetAsset(favorite ? "favorite_on" : "favorite_off");
            _favorite.Image!.Alpha = favorite ? 1f : 0.7f;
            _shownFavorite = favorite;
        }
    }

    private void ToggleFavorite()
    {
        if (_hub.Current is null) return;
        _hub.ToggleFavorite();
        UpdateTransport(animate: false);
        bool on = _hub.IsFavorite(_hub.Current);
        // звезда «выпрыгивает» при включении и чуть проседает при выключении
        var image = _favorite.Image!;
        image.ScaleX = image.ScaleY = on ? 1.45f : 0.75f;
        image.Animate()!.ScaleX(1f).ScaleY(1f).SetDuration(on ? 520 : 300)
            .SetInterpolator(on ? new OvershootInterpolator(3f) : new DecelerateInterpolator())!.Start();
    }

    public void UpdateProgress()
    {
        if (_fullCassette) _sideControls.UpdateProgress();
        double duration = _hub.Duration;
        double position = _hub.Position;
        _seek.Maximum = Math.Max(0.001, duration);
        _seek.Value = position;
        if (!_seek.IsDragging) _timeNow.Text = Skin.Time(position);
        bool live = _hub.Engine.Radio is not null;
        if (!_fullCassette) _seek.Visibility = live ? ViewStates.Invisible : ViewStates.Visible;       // боком своя полоса, на кассете
        _timeTotal.Text = live ? Tr.S(Resource.String.stream_live) : Skin.Time(duration);
        int count = _hub.Queue.Count;
        _queuePosition.Text = count > 0 && _hub.CurrentIndex >= 0 ? (_hub.CurrentIndex + 1) + "/" + count : "";
        _cassette.Played = live ? 0.5 : duration > 0 ? position / duration : 0;       // у эфира нет конца: мотки стоят поровну
        _cassette.ReelsTouchable = _hub.Settings.ReelTouch && !_hub.Sound.DirectSource;
        CheckTorn();
    }

    /// <summary>Ползунок перемотки в руке (секунды) или отпущен (null).</summary>
    private void ScrubCassette(double? seconds) => _cassette.Scrub(seconds is { } s ? s / Math.Max(0.001, _hub.Duration) : null);

    /// <summary>Нажатие в точке экрана: не винт ли это.</summary>
    public void TapScrew(float x, float y)
    {
        if (!_cassetteScreen || _lyricsShown || _hub.Engine.Radio is not null || _hub.Current is null || _cassette.Apart) return;
        if (_cassette.Unscrew(x, y) is not { } last) return;
        Haptics.Tick();
        if (!last || !_hub.TakeApart()) return;
        Haptics.Hit();
        CheckTorn();
    }

    /// <summary>Плёнка порвалась — катушка под пальцем дёрнулась; после обрыва одна крутится вхолостую.</summary>
    private void CheckTorn()
    {
        _cassette.SetApart(_hub.Engine.Wear.Apart, _hub.Engine.Wear.CurrentKey);
        bool torn = _hub.TapeTorn;
        if (torn == _cassette.Torn) return;
        if (torn && _cassette.Holding) Haptics.Hit();
        _cassette.Torn = torn;
    }

    private void UpdateVolumeIcon()
    {
        var icon = _volumeButton.Vector!;
        icon.Kind = _hub.Muted || _hub.Volume <= 0 ? Icon.SpeakerMute : Icon.Speaker;
        icon.VolumeLevel = (float)(_hub.Volume / 100.0);
    }

    /// <summary>
    /// Область обложки: сторона квадрата = 62 % ширины, но не больше высоты минус место
    /// под формат/название/исполнителя/альбом (200), в пределах 140…520 — как ArtArea_SizeChanged.
    /// </summary>
    private sealed class ArtArea : FrameLayout
    {
        public View? CoverFrame { get; set; }

        public ArtArea(Context context) : base(context) { }

        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            if (CoverFrame is not null)
            {
                float w = MeasureSpec.GetSize(widthMeasureSpec), h = MeasureSpec.GetSize(heightMeasureSpec);
                float byWidth = w * 0.62f, byHeight = h - Skin.Dp(200);
                int side = (int)Math.Floor(Math.Clamp(Math.Min(byWidth, byHeight), Skin.Dp(140), Skin.Dp(520)));
                var lp = CoverFrame.LayoutParameters!;
                if (lp.Width != side)
                {
                    lp.Width = side;
                    lp.Height = side;
                    CoverFrame.LayoutParameters = lp;
                }
            }
            base.OnMeasure(widthMeasureSpec, heightMeasureSpec);
        }
    }

    /// <summary>
    /// Кассета: в узкой области стоит вертикально; если область шире высоты (телефон лёжа),
    /// ложится горизонтально — поворот на 90°, как UpdateCassetteOrientation.
    /// </summary>
    private sealed class CassetteHost : FrameLayout
    {
        public CassetteHost(Context context) : base(context) { }

        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            int w = MeasureSpec.GetSize(widthMeasureSpec), h = MeasureSpec.GetSize(heightMeasureSpec);
            SetMeasuredDimension(w, h);
            bool landscape = w > h * 1.05f;
            if (ChildCount == 0) return;
            var child = GetChildAt(0)!;
            child.Measure(MeasureSpec.MakeMeasureSpec(landscape ? h : w, MeasureSpecMode.Exactly),
                          MeasureSpec.MakeMeasureSpec(landscape ? w : h, MeasureSpecMode.Exactly));
            child.Rotation = landscape ? 90f : 0f;
        }

        protected override void OnLayout(bool changed, int left, int top, int right, int bottom)
        {
            if (ChildCount == 0) return;
            var child = GetChildAt(0)!;
            int w = right - left, h = bottom - top;
            int cw = child.MeasuredWidth, ch = child.MeasuredHeight;
            int l = (w - cw) / 2, t = (h - ch) / 2;
            child.Layout(l, t, l + cw, t + ch);
        }
    }

    /// <summary>
    /// Громкость: капсула выдвигается вверх над значком динамика с вертикальным ползунком
    /// и числом (на Windows — по наведению). Тап по динамику внутри капсулы — без звука.
    /// </summary>
    private sealed class VolumeCapsule
    {
        private readonly PlayerHub _hub = PlayerHub.Instance;
        private readonly FrameLayout _layer;
        private readonly LinearLayout _capsule;
        private readonly TextView _value;
        private readonly EqSlider _slider;
        private readonly IconView _icon;

        public event Action? Changed;
        public bool IsOpen => _layer.Visibility == ViewStates.Visible;

        public VolumeCapsule(Context context, FrameLayout parent)
        {
            _layer = new FrameLayout(context) { Visibility = ViewStates.Gone, Clickable = true };
            _layer.Click += (_, _) => Close();
            parent.AddView(_layer, new FrameLayout.LayoutParams(-1, -1));

            _capsule = Skin.Column();
            _capsule.SetGravity(GravityFlags.CenterHorizontal);
            _capsule.Background = Skin.Round(unchecked((int)0xF2161616), 22, 1, unchecked((int)0x26FFFFFF));
            _capsule.Elevation = Skin.Dp(8);
            _capsule.Clickable = true;
            _capsule.SetPadding(0, Skin.Dp(10), 0, 0);

            _value = Skin.Label("95", 11.5f, Skin.Accent);
            _value.Gravity = GravityFlags.Center;
            _capsule.AddView(_value, Skin.Lp(-1, -2));

            _slider = new EqSlider(context, 0, 100);
            _slider.Changed += v =>
            {
                _hub.SetVolume(v);
                Sync();
                Changed?.Invoke();
            };
            var sliderLp = Skin.Lp(Skin.Dp(26), 0, 1f);
            sliderLp.TopMargin = Skin.Dp(4);
            _capsule.AddView(_slider, sliderLp);

            var button = new FrameLayout(context) { Clickable = true };
            _icon = new IconView(context, Icon.Speaker, unchecked((int)0xFFFFFFFF)) { Alpha = 0.85f };
            button.AddView(_icon, new FrameLayout.LayoutParams(-1, -1));
            button.Click += (_, _) =>
            {
                _hub.ToggleMute();
                Sync();
                Changed?.Invoke();
            };
            _capsule.AddView(button, Skin.Lp(Skin.Dp(44), Skin.Dp(42)));
            _layer.AddView(_capsule, new FrameLayout.LayoutParams(Skin.Dp(44), Skin.Dp(210)));
        }

        public void Toggle(View anchor)
        {
            if (IsOpen) { Close(); return; }
            var parent = (View)_layer.Parent!;
            int[] a = new int[2], p = new int[2];
            anchor.GetLocationInWindow(a);
            parent.GetLocationInWindow(p);
            var lp = (FrameLayout.LayoutParams)_capsule.LayoutParameters!;
            lp.LeftMargin = a[0] - p[0];
            lp.TopMargin = a[1] - p[1] + anchor.Height - lp.Height;
            _capsule.LayoutParameters = lp;
            Sync();
            _layer.Visibility = ViewStates.Visible;
            _capsule.PivotY = lp.Height;
            _capsule.PivotX = Skin.Dp(22);
            _capsule.ScaleY = 0.25f;
            _capsule.Alpha = 0f;
            _capsule.Animate()!.ScaleY(1f).Alpha(1f).SetDuration(220).SetInterpolator(new DecelerateInterpolator(2f))!.Start();
        }

        public void Close()
        {
            if (!IsOpen) return;
            _capsule.Animate()!.ScaleY(0.25f).Alpha(0f).SetDuration(160)
                .WithEndAction(new Java.Lang.Runnable(() => _layer.Visibility = ViewStates.Gone))!.Start();
        }

        private void Sync()
        {
            int v = (int)Math.Round(_hub.Volume);
            _slider.Value = _hub.Muted ? 0 : v;
            _value.Text = _hub.Muted ? "—" : v.ToString();
            _icon.Kind = _hub.Muted || v <= 0 ? Icon.SpeakerMute : Icon.Speaker;
            _icon.VolumeLevel = v / 100f;
        }
    }
}
