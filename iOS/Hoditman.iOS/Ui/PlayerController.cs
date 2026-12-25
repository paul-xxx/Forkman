using System;
using System.Threading.Tasks;
using CoreAnimation;
using CoreFoundation;
using CoreGraphics;
using CoreImage;
using Foundation;
using Hoditman.Core.Cassette;
using Hoditman.Core.Sound;
using Hoditman.Droid;
using Hoditman.Droid.Core;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>
/// «Сейчас играет», как PlayerScreen на Android: размытая обложка фоном, обложка 62 % ширины, формат, название с громкостью
/// и звездой, исполнитель, альбом, перемотка и пять кнопок. Вместо обложки может стоять кассета; телефон боком — она во весь экран.
/// Слой двигает <see cref="RootController"/>.
/// </summary>
public sealed class PlayerController : UIViewController
{
    private readonly Player _p = Player.I;
    private readonly UIView _backdrop = new() { UserInteractionEnabled = false };
    private readonly GradientView _light = new(0xFF4A4A4A, 0xFF2C2C2C, 0xFF141414);
    private readonly UIImageView _blurred = new() { ContentMode = UIViewContentMode.ScaleAspectFill, ClipsToBounds = true, Alpha = 0.6f }, _dimmer = new() { ContentMode = UIViewContentMode.ScaleToFill };
    private readonly IconButton _collapse = new(Icon.Collapse, Tr.S("collapse_to_library")), _lyricsButton = new(Icon.Lyrics, Tr.S("lyrics")), _queue = new(Icon.Queue, Tr.S("queue_title")), _menu = new(Icon.Menu, Tr.S("settings_title"));

    private readonly UIView _art = new(), _group = new(), _formatRow = new();
    private readonly UIImageView _cover = new() { ContentMode = UIViewContentMode.ScaleAspectFill, ClipsToBounds = true, BackgroundColor = Skin.Rgb(0x262626) };
    private readonly UIView _coverFrame = new();
    private readonly UILabel _format = Skin.Label(13, Skin.Accent), _title = Skin.Label(23, Skin.Text, UIFontWeight.Light, UITextAlignment.Center),
        _artist = Skin.Label(15, Skin.Meta, UIFontWeight.Light, UITextAlignment.Center), _album = Skin.Label(15, Skin.Meta, UIFontWeight.Light, UITextAlignment.Center);
    private readonly UIImageView _hr = new() { ContentMode = UIViewContentMode.ScaleAspectFit };
    private readonly IconButton _speaker = new(Icon.Speaker, "Volume", UIColor.White), _star = new("favorite_off", 34, Tr.S("tab_favorites"));
    private readonly CassetteHost _host = new();
    private CassetteView Tape => _host.Cassette;
    private readonly LyricsView _lyrics = new();
    private readonly UIView _lyricsPage = new() { Hidden = true };
    private readonly UILabel _lyricsTitle = Skin.Label(17, Skin.Text, UIFontWeight.Regular, UITextAlignment.Center), _lyricsArtist = Skin.Label(13, Skin.Text2, UIFontWeight.Regular, UITextAlignment.Center);

    private readonly TrackSlider _seek = new();
    private readonly UILabel _now = Skin.Label("00:00", 12, Skin.Text), _place = Skin.Label(12, Skin.Text2, UIFontWeight.Regular, UITextAlignment.Center), _total = Skin.Label("00:00", 12, Skin.Text, UIFontWeight.Regular, UITextAlignment.Right);
    private readonly IconButton _repeat = new("repeat_all", 36, Tr.S("repeat")), _prev = new("prev", 48, Tr.S("prev")), _play = new("play", 64, Tr.S("play_pause")), _next = new("next", 48, Tr.S("next")), _shuffle = new("shuffle", 36, Tr.S("shuffle"));
    private readonly CassetteControls _side = new() { Hidden = true };
    private readonly UIView[] _upright;
    private VolumeCapsule _volume = null!;

    private readonly UIImpactFeedbackGenerator _hit = new(UIImpactFeedbackStyle.Heavy), _tick = new(UIImpactFeedbackStyle.Light);
    private bool _cassette, _lyricsOn, _lyricsShown, _open;
    private LibraryTrack? _shown;
    private int _shownIndex = -1;
    private string? _coverPath = "?";
    private NSTimer? _lyricsTimer;

    public event Action? CollapseRequested;
    /// <summary>Палец тянет плеер вниз: сдвиг; отпустили: сдвиг и скорость.</summary>
    public event Action<double>? Dragging;
    public event Action<double, double>? DragReleased;
    public event Action? FullChanged;

    /// <summary>Кассета во весь экран.</summary>
    public bool Full { get; private set; }
    public bool ShowsCover => !_cassette && !_lyricsShown;
    public UIView CoverFrame => _coverFrame;
    public UIImage? CoverImage => _cover.Image;

    public PlayerController() => _upright = new UIView[] { _collapse, _lyricsButton, _queue, _menu, _seek, _now, _place, _total, _repeat, _prev, _play, _next, _shuffle };

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var view = View!;
        view.BackgroundColor = UIColor.Black;
        view.ClipsToBounds = true;
        view.AddSubview(_backdrop);
        _light.Radial(0.5, 0.28, 0.62);
        _dimmer.Image = Skin.Asset("background_dimmer");
        foreach (var layer in new[] { _light, _blurred, new UIView { BackgroundColor = Skin.Argb(0x59000000) }, _dimmer }) Skin.Fill(layer, _backdrop);

        view.AddSubview(_art);
        _art.AddSubview(_group);
        _cover.Frame = _coverFrame.Bounds;
        _cover.AutoresizingMask = UIViewAutoresizing.FlexibleDimensions;
        _coverFrame.AddSubview(_cover);
        (_coverFrame.Layer.ShadowOpacity, _coverFrame.Layer.ShadowRadius, _coverFrame.Layer.ShadowOffset) = (0.5f, 14, new CGSize(0, 8));
        _hr.Image = Skin.Asset("hr_mark");
        _formatRow.AddSubview(_format);
        _formatRow.AddSubview(_hr);
        _speaker.Vector!.Alpha = 0.7f;
        foreach (var part in new UIView[] { _coverFrame, _formatRow, _title, _speaker, _star, _artist, _album }) _group.AddSubview(part);
        _art.AddSubview(_host);
        foreach (var part in new UIView[] { _lyricsTitle, _lyricsArtist, _lyrics }) _lyricsPage.AddSubview(part);
        _art.AddSubview(_lyricsPage);
        foreach (var part in _upright) view.AddSubview(part);
        view.AddSubview(_side);
        _volume = new VolumeCapsule(view);
        _volume.Changed += VolumeIcon;

        _collapse.Clicked += () => CollapseRequested?.Invoke();
        _lyricsButton.Clicked += () => ShowLyrics(!_lyricsOn);
        _queue.Clicked += ShowQueue;
        _menu.Clicked += () => ShowMenu(_menu);
        _speaker.Clicked += () => _volume.Toggle(_speaker);
        _star.Clicked += ToggleFavorite;
        Skin.Tap(_coverFrame, () => ShowCassette(!_cassette, true));

        // музыка перематывается, когда ползунок отпустят; катушки идут за пальцем сразу
        _seek.Changing += v => { _now.Text = Skin.Time(v); Scrub(v); };
        _seek.Committed += v => { if (Math.Abs(v - _p.Position) > 0.05) _p.Seek(v); Scrub(null); };
        var both = new BothKeys(on => _p.Engine.Fast = on);
        both.Watch(_play, _next);
        _repeat.Clicked += _p.CycleRepeat;
        _prev.Clicked += () => Step(-1);
        _play.Clicked += () => { if (!both.Swallow) _p.Toggle(); };
        _next.Clicked += () => { if (!both.Swallow) Step(1); };
        _shuffle.Clicked += _p.ToggleShuffle;

        _side.CollapseRequested += () => CollapseRequested?.Invoke();
        _side.QueueRequested += ShowQueue;
        _side.LyricsRequested += () => ShowLyrics(true);
        _side.MenuRequested += ShowMenu;
        _side.StepRequested += Step;
        _side.Scrubbing += Scrub;

        Tape.Tape = () => { var chew = _p.Engine.Chain.Chew; return (chew.Speed, chew.SlackSeconds, chew.Active); };
        // катушки идут за настоящей скоростью плёнки, заметнее, чем слышно; порванная крутится вхолостую
        Tape.Rate = () =>
        {
            if (Tape.Torn) return 1;
            if (_p.Engine.WindSpeed > 1) return _p.Engine.WindSpeed;
            double speed = _p.Engine.Chain.Chew.Speed;
            return speed < 1 ? Math.Max(0, 1 - (1 - speed) * 3) : 1 + (speed - 1) * 4;
        };
        Tape.ReelHeld += force => { _p.HoldReel(force); CheckTorn(); };
        _host.AddGestureRecognizer(new UITapGestureRecognizer(g => TapCassette(g.LocationInView(Tape))));
        view.AddGestureRecognizer(new UIPanGestureRecognizer(Pan) { ShouldBegin = CanPan, ShouldReceiveTouch = (_, touch) => touch.View is not (TrackSlider or EqSlider) && !_volume.IsOpen });

        _lyrics.Loaded += LyricsLoaded;
        _p.TrackChanged += TrackChanged;
        _p.StateChanged += Transport;
        _p.SettingsChanged += Settings;
        _p.Tick += Progress;
        _p.Shaken += Shaken;
        _lyricsButton.Hidden = true;
        _side.HasLyrics = false;
        VolumeIcon();
        ShowCassette(_p.CassetteScreen, false);
        TrackChanged();
    }

    /// <summary>Экран выбросили (смена цвета или языка): он больше не слушает плеер.</summary>
    public void Detach()
    {
        _p.TrackChanged -= TrackChanged;
        _p.StateChanged -= Transport;
        _p.SettingsChanged -= Settings;
        _p.Tick -= Progress;
        _p.Shaken -= Shaken;
        _lyricsTimer?.Invalidate();
        Tape.PlayState = PlayState.Paused;
    }

    /// <summary>Слой открыт (его открывает и закрывает корень).</summary>
    public bool Open { set { _open = value; if (!value) _volume.Close(); UpdateFull(); } }

    // ─── раскладка ───────────────────────────────────────────────────────────
    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        UpdateFull();
        Layout();
    }

    /// <summary>Поля экрана. Свои у слоя меняются, пока он едет, и содержимое прыгало бы.</summary>
    public UIEdgeInsets Insets { get => _insets; set { if (_insets.Equals(value)) return; _insets = value; View!.SetNeedsLayout(); } }
    private UIEdgeInsets _insets;

    private void Layout()
    {
        var view = View!;
        double w = view.Bounds.Width, h = view.Bounds.Height;
        Skin.Put(_backdrop, 0, 0, w, h);
        Skin.Put(_side, 0, 0, w, h);
        if (Full) Skin.Put(_art, 0, 0, w, h);
        else
        {
            var safe = _insets;
            double left = safe.Left, right = w - safe.Right, top = safe.Top, bottom = h - Math.Max(safe.Bottom, 8), cx = (left + right) / 2;
            Skin.Put(_collapse, left + 8, top + 8, 40, 40);
            Skin.Put(_menu, right - 48, top + 8, 40, 40);
            Skin.Put(_queue, right - 90, top + 8, 40, 40);
            Skin.Put(_lyricsButton, right - 132, top + 8, 40, 40);

            double keys = bottom - (h > 500 ? 26 : 6) - 66, times = keys - 14 - 15, seek = times - 28;
            Skin.Put(_repeat, left + 10, keys + 10, 46, 46);
            Skin.Put(_shuffle, right - 56, keys + 10, 46, 46);
            Skin.Put(_play, cx - 32, keys + 1, 64, 64);
            Skin.Put(_prev, cx - 98, keys + 9, 48, 48);
            Skin.Put(_next, cx + 50, keys + 9, 48, 48);
            Skin.Put(_now, left + 20, times, 80, 15);
            Skin.Put(_place, cx - 60, times, 120, 15);
            Skin.Put(_total, right - 100, times, 80, 15);
            Skin.Put(_seek, left + 14, seek, right - left - 28, 28);
            Skin.Put(_art, left, top + 56, right - left, seek - 10 - top - 56);
        }

        double aw = _art.Bounds.Width, ah = _art.Bounds.Height;
        Skin.Put(_group, 0, 0, aw, ah);
        double side = Math.Floor(Math.Clamp(Math.Min(aw * 0.62, ah - 200), 140, 520)), y = Math.Max(0, ah - side - 146) / 2.3;
        Skin.Put(_coverFrame, (aw - side) / 2, y, side, side);
        _coverFrame.Layer.ShadowPath = UIBezierPath.FromRect(_coverFrame.Bounds).CGPath;
        y += side + 24;
        Skin.Put(_formatRow, 0, y, aw, 17);
        FormatLayout();
        y += 17 + 8;
        Skin.Put(_title, 60, y, aw - 120, 44);
        Skin.Put(_speaker, 10, y, 44, 44);
        Skin.Put(_star, aw - 54, y, 44, 44);
        y += 44 + 8;
        Skin.Put(_artist, 24, y, aw - 48, 19);
        y += 19 + 6;
        Skin.Put(_album, 24, y, aw - 48, 19);

        if (Full) Skin.Put(_host, 0, 0, aw, ah);
        else Skin.Put(_host, 10, 4, aw - 20, ah - 4);
        Skin.Put(_lyricsPage, 0, 0, aw, ah);
        Skin.Put(_lyricsTitle, 24, 2, aw - 48, 21);
        Skin.Put(_lyricsArtist, 24, 25, aw - 48, 17);
        Skin.Put(_lyrics, 0, 50, aw, ah - 50);
    }

    private void FormatLayout()
    {
        double text = _format.SizeThatFits(new CGSize(1000, 17)).Width, mark = _hr.Hidden ? 0 : 31, left = (_formatRow.Bounds.Width - text - mark) / 2;
        Skin.Put(_format, left, 0, text, 17);
        Skin.Put(_hr, left + text + 7, 2, 24, 14);
    }

    /// <summary>Телефон боком и на экране кассета — она занимает всё место, кнопки ложатся на неё.</summary>
    private void UpdateFull()
    {
        var size = View!.Bounds.Size;
        bool full = _open && _cassette && !_lyricsShown && size.Width > size.Height * 1.05;
        if (full == Full) return;
        Full = full;
        foreach (var part in _upright) part.Hidden = full;
        if (!full) { _side.Hidden = true; _lyricsButton.Hidden = !_lyrics.HasText; }
        else
        {
            _volume.Close();
            _side.Update();
            _side.UpdateProgress();
            _side.Hidden = false;
            _side.Alpha = 0;
            _side.ShowControls(true);
        }
        View.SetNeedsLayout();
        FullChanged?.Invoke();
    }

    // ─── трек и кнопки ───────────────────────────────────────────────────────
    private void TrackChanged()
    {
        var track = _p.Current;
        bool changed = !ReferenceEquals(track, _shown);
        int direction = _p.Index >= _shownIndex ? 1 : -1;
        (_shown, _shownIndex) = (track, _p.Index);
        _title.Text = track?.FileTitle ?? Tr.S("nothing_playing");
        (_artist.Text, _album.Text) = (track?.Artist, track?.Album);
        (_lyricsTitle.Text, _lyricsArtist.Text) = (_title.Text, _artist.Text);
        SetCover(track?.Cover);
        Dress();
        _lyrics.Load(track);
        Transport();
        Progress();
        if (changed && track is not null && _open) AnimateIn(direction);
    }

    private void Settings() { Dress(); Progress(); }
    private void Dress() => Tape.Show(CassetteChoice.Dress(_p.Current?.Cassette ?? CassetteKind.Chf), _p.Current is null ? "" : _title.Text ?? "", _artist.Text ?? "");

    private void SetCover(string? path)
    {
        if (path == _coverPath) return;
        _coverPath = path;
        _cover.Image = Skin.Cover(path);
        _blurred.Image = null;
        if (path is null) return;
        Task.Run(() =>
        {
            var image = Blur(path);
            DispatchQueue.MainQueue.DispatchAsync(() => { if (_coverPath == path) _blurred.Image = image; });
        });
    }

    /// <summary>Размытая обложка: сначала уменьшаем, крупный размыв мелкой картинки стоит копейки.</summary>
    private static UIImage? Blur(string path)
    {
        using var full = UIImage.FromFile(path);
        using var small = full?.GetImageByPreparingThumbnail(new CGSize(160, 160 * full.Size.Height / Math.Max(1, full.Size.Width)));
        if (small?.CGImage is not { } source) return null;
        using var input = new CIImage(source);
        using var blurred = input.CreateByClampingToExtent().CreateByApplyingGaussianBlur(9);
        using var context = CIContext.FromOptions(null);
        using var made = context.CreateCGImage(blurred, input.Extent);
        return made is null ? null : UIImage.FromImage(made);
    }

    private void Transport()
    {
        bool playing = _p.IsPlaying;
        _play.SetAsset(playing ? "pause" : "play");
        _repeat.SetAsset(_p.Repeat == RepeatMode.One ? "repeat_one" : "repeat_all");
        _repeat.Image!.Alpha = _p.Repeat == RepeatMode.Off ? 0.5f : 1;
        _shuffle.Image!.Alpha = _p.Shuffle ? 1 : 0.5f;
        bool favorite = _p.Current is { } t && _p.IsFavorite(t);
        _star.SetAsset(favorite ? "favorite_on" : "favorite_off");
        _star.Image!.Alpha = favorite ? 1 : 0.7f;
        Tape.PlayState = playing ? PlayState.Playing : PlayState.Paused;
        _format.Text = _p.Current is null ? "" : _p.FormatLabel;
        _hr.Hidden = _p.Current is null || !_p.HiRes;
        FormatLayout();
        _side.Update();
    }

    private void ToggleFavorite()
    {
        if (_p.Current is not { } track) return;
        _p.ToggleFavorite(track);
        bool on = _p.IsFavorite(track);
        nfloat from = on ? 1.45f : 0.75f;
        _star.Image!.Transform = CGAffineTransform.MakeScale(from, from);
        UIView.AnimateNotify(on ? 0.52 : 0.3, 0, on ? 0.45f : 1, 0, UIViewAnimationOptions.AllowUserInteraction, () => _star.Image.Transform = CGAffineTransform.MakeIdentity(), _ => { });
    }

    private void Progress()
    {
        double duration = _p.Duration, position = _p.Position;
        _seek.Maximum = Math.Max(0.001, duration);
        _seek.Value = position;
        if (!_seek.IsDragging) _now.Text = Skin.Time(position);
        _total.Text = Skin.Time(duration);
        _place.Text = _p.Index >= 0 && _p.Queue.Count > 0 ? $"{_p.Index + 1}/{_p.Queue.Count}" : "";
        Tape.Played = duration > 0 ? position / duration : 0;
        Tape.ReelsTouchable = _p.Settings.ReelTouch && !_p.Sound.DirectSource;
        if (Full) _side.UpdateProgress();
        CheckTorn();
    }

    private void Scrub(double? seconds) => Tape.Scrub(seconds is { } s ? s / Math.Max(0.001, _p.Duration) : null);

    private void CheckTorn()
    {
        var wear = _p.Engine.Wear;
        Tape.SetApart(_p.Current is not null && wear.Apart, _p.Current?.Uri ?? "");
        bool torn = _p.TapeTorn;
        if (torn == Tape.Torn) return;
        if (torn && Tape.Holding) _hit.ImpactOccurred(1);
        Tape.Torn = torn;
    }

    private void TapCassette(CGPoint at)
    {
        if (_p.Current is not null && !Tape.Apart && Tape.Unscrew(at) is { } last)
        {
            _tick.ImpactOccurred(0.8f);
            if (last && _p.TakeApart()) { _hit.ImpactOccurred(1); CheckTorn(); }
        }
        else if (Full) _side.ShowControls(!_side.Shown);
    }

    private void Shaken(float power) { if (power >= TapeChew.StrongShake && _cassette && !_lyricsShown) Tape.Jolt(power, () => _p.IsPlaying); }

    private void VolumeIcon()
    {
        _speaker.Vector!.Kind = _p.Muted || _p.Volume <= 0 ? Icon.SpeakerMute : Icon.Speaker;
        _speaker.Vector.VolumeLevel = _p.Volume / 100;
    }

    // ─── окна ────────────────────────────────────────────────────────────────
    private void ShowQueue() => PresentViewController(new QueueController(), false, null);

    private void ShowMenu(UIView anchor) => Popups.ShowLight(anchor,
        (Tr.S("menu_sound"), () => PresentViewController(new SoundController(), true, null)),
        (Tr.S("menu_visualizer"), () => { if (_lyricsShown) { ShowLyrics(false); if (_cassette) return; } ShowCassette(!_cassette, true); }),
        (null, null),
        (Tr.S("menu_settings"), () => PresentViewController(new SettingsController(), true, null)));

    // ─── кассета вместо обложки ──────────────────────────────────────────────
    internal void ShowCassette(bool on, bool animate)
    {
        _cassette = on;
        _p.CassetteScreen = on;
        UIView from = on ? _group : _host, to = on ? _host : _group;
        if (!animate)
        {
            (from.Hidden, to.Hidden) = (true, false);
            _backdrop.Alpha = on ? 0 : 1;
            return;
        }
        _p.SaveSession();
        UpdateFull();
        // размытая обложка уходит в чёрный и возвращается вместе с обложкой
        UIView.Animate(on ? 0.7 : 0.5, 0, UIViewAnimationOptions.CurveEaseInOut | UIViewAnimationOptions.BeginFromCurrentState, () => _backdrop.Alpha = on ? 0 : 1, () => { });
        UIView.Animate(0.17, 0, UIViewAnimationOptions.CurveEaseIn, () => from.Transform = CGAffineTransform.MakeScale(0.01f, 0.94f), () =>
        {
            from.Transform = CGAffineTransform.MakeIdentity();
            if (_cassette != on) return;
            (from.Hidden, to.Hidden, to.Alpha) = (true, _lyricsShown, 1);
            to.Transform = CGAffineTransform.MakeScale(0.01f, 0.94f);
            UIView.AnimateNotify(0.42, 0, 0.72f, 0, UIViewAnimationOptions.AllowUserInteraction, () => to.Transform = CGAffineTransform.MakeIdentity(), _ => { });
        });
    }

    // ─── текст песни ─────────────────────────────────────────────────────────
    // включённый текст остаётся включённым: у трека без текста покажется обложка, у следующего с текстом — снова текст
    private void LyricsLoaded()
    {
        if (!Full) _lyricsButton.Hidden = !_lyrics.HasText;
        _side.HasLyrics = _lyrics.HasText;
        UpdateLyrics();
    }

    private void ShowLyrics(bool on) { _lyricsOn = on; UpdateLyrics(); }

    private void UpdateLyrics()
    {
        bool show = _lyricsOn && _lyrics.HasText;
        _lyricsButton.Vector!.Color = show ? Skin.Accent : Skin.White(0xE6);
        if (show == _lyricsShown) return;
        _lyricsShown = show;
        UpdateFull();
        UIView host = _cassette ? _host : _group;
        if (show)
        {
            _lyricsPage.Transform = CGAffineTransform.MakeTranslation(0, 24);
            _lyricsPage.Alpha = 0;
            _lyricsPage.Hidden = false;
            _lyrics.LayoutIfNeeded();
            _lyrics.Update(false);
        }
        else (host.Hidden, host.Transform) = (false, CGAffineTransform.MakeIdentity());
        // текст выезжает снизу и проявляется, обложка под ним гаснет чуть раньше, фон — чуть позже
        UIView.Animate(0.42, 0, UIViewAnimationOptions.BeginFromCurrentState, () => _backdrop.Alpha = show || !_cassette ? 1 : 0, () => { });
        UIView.Animate(0.26, 0, UIViewAnimationOptions.BeginFromCurrentState, () => host.Alpha = show ? 0 : 1, () => { });
        UIView.Animate(0.32, 0, UIViewAnimationOptions.BeginFromCurrentState | UIViewAnimationOptions.CurveEaseOut, () =>
        {
            _lyricsPage.Alpha = show ? 1 : 0;
            _lyricsPage.Transform = CGAffineTransform.MakeIdentity();
        }, () =>
        {
            if (_lyricsShown != show) return;
            if (show) _group.Hidden = _host.Hidden = true;
            else _lyricsPage.Hidden = true;
        });
        _lyricsTimer?.Invalidate();
        _lyricsTimer = show ? NSTimer.CreateRepeatingScheduledTimer(0.05, _ => { if (_open) _lyrics.Update(); }) : null;
    }

    // ─── свайпы: обложка на резинке, порог — один удар, дальше она идёт за пальцем ────────
    private bool _sideways, _armed, _struck, _throwing;
    private double Threshold => Math.Min(_art.Bounds.Width * 0.30, 150);

    private (UIView View, double Ratio)[] Parts() => _lyricsShown ? new (UIView, double)[] { (_lyricsPage, 1) }
        : _cassette ? new (UIView, double)[] { (_host, 1) }
        : new (UIView, double)[] { (_coverFrame, 1), (_formatRow, 0.3), (_title, 0.22), (_artist, 0.18), (_album, 0.14) };

    private bool CanPan(UIGestureRecognizer g)
    {
        var pan = (UIPanGestureRecognizer)g;
        var speed = pan.VelocityInView(View);
        var at = pan.LocationInView(_art);
        bool inArt = _art.Bounds.Contains(at) && (!Full || at.Y < _art.Bounds.Height * 0.66);
        _sideways = Math.Abs(speed.X) > Math.Abs(speed.Y);
        if (_sideways) return inArt && !_throwing;
        return speed.Y > 0 && (!_lyricsShown || !inArt);       // по тексту вниз — листать, а не сворачивать
    }

    private void Pan(UIPanGestureRecognizer g)
    {
        var move = g.TranslationInView(View);
        var speed = g.VelocityInView(View);
        bool ended = g.State == UIGestureRecognizerState.Ended, over = ended || g.State is UIGestureRecognizerState.Cancelled or UIGestureRecognizerState.Failed;
        if (!_sideways)
        {
            if (over) DragReleased?.Invoke(ended ? Math.Max(0, move.Y) : 0, ended ? speed.Y : 0);
            else Dragging?.Invoke(Math.Max(0, move.Y));
            return;
        }
        int direction = move.X < 0 ? 1 : -1;
        bool can = _p.CanStep(direction);
        if (g.State == UIGestureRecognizerState.Began) _armed = _struck = false;
        if (!over)
        {
            bool armed = can && Math.Abs(move.X) > Threshold * (_armed ? 0.8 : 1);
            if (armed && !_struck) { _struck = true; _hit.ImpactOccurred(1); }
            if (armed != _armed) UIView.Animate(0.15, 0, UIViewAnimationOptions.BeginFromCurrentState, () => Slide(Stretch(move.X, can, armed)), () => { });
            else Slide(Stretch(move.X, can, armed));
            _armed = armed;
            return;
        }
        bool sameWay = Math.Sign(speed.X) == Math.Sign(move.X), flick = sameWay && Math.Abs(speed.X) > 1100 && Math.Abs(move.X) > 28, back = !sameWay && Math.Abs(speed.X) > 500;
        if (ended && can && (flick || _armed && !back))
        {
            if (!_struck) _hit.ImpactOccurred(1);
            Throw(direction);
        }
        else UIView.AnimateNotify(0.48, 0, 0.55f, 0, UIViewAnimationOptions.AllowUserInteraction, () => Slide(0), _ => { });
    }

    /// <summary>Резинка: чем дальше тянешь, тем туже; в конце очереди совсем тугая.</summary>
    private double Stretch(double x, bool can, bool loose)
    {
        double limit = Math.Max(1, Threshold);
        return loose ? x : Math.Sign(x) * (can ? 0.62 : 0.30) * limit * (1 - Math.Exp(-1.1 * Math.Abs(x) / limit));
    }

    private void Slide(double x)
    {
        double width = Math.Max(1, _art.Bounds.Width);
        foreach (var (view, ratio) in Parts())
        {
            view.Transform = CGAffineTransform.MakeTranslation((nfloat)(x * ratio), 0);
            view.Alpha = (nfloat)(1 - Math.Min(1, Math.Abs(x) / width * (ratio >= 1 ? 0.55 : 1.8)));
        }
    }

    /// <summary>«Назад» и «вперёд»: кассета меняется так же, как при свайпе.</summary>
    private void Step(int direction)
    {
        if (_throwing) return;
        if (_cassette && !_lyricsShown && _p.CanStep(direction)) Throw(direction);
        else _p.Step(direction);
    }

    private void Throw(int direction)
    {
        _throwing = true;
        double width = Math.Max(1, _art.Bounds.Width);
        UIView.Animate(0.14, 0, UIViewAnimationOptions.CurveEaseIn, () =>
        {
            foreach (var (view, ratio) in Parts()) { view.Transform = CGAffineTransform.MakeTranslation((nfloat)(-direction * width * ratio), 0); view.Alpha = 0; }
        }, () =>
        {
            _p.Step(direction);
            Enter(direction, width * 0.6, 0.3);
            _throwing = false;
        });
    }

    /// <summary>Новый трек без свайпа: обложка и подписи въезжают сбоку друг за другом, фон проявляется.</summary>
    private void AnimateIn(int direction)
    {
        if (_throwing || !ShowsCover) return;
        Enter(direction, 44, 0.34, false);
        _blurred.Alpha = 0.2f;
        UIView.Animate(0.6, () => _blurred.Alpha = 0.6f);
    }

    /// <summary>Новая обложка (или кассета) въезжает с той стороны, куда листали.</summary>
    private void Enter(int direction, double from, double seconds, bool byRatio = true)
    {
        int i = 0;
        foreach (var (view, ratio) in Parts())
        {
            view.Transform = CGAffineTransform.MakeTranslation((nfloat)(direction * from * (byRatio ? ratio : 1)), 0);
            view.Alpha = 0;
            UIView.Animate(seconds, 0.025 * i++, UIViewAnimationOptions.CurveEaseOut | UIViewAnimationOptions.AllowUserInteraction, () => { view.Transform = CGAffineTransform.MakeIdentity(); view.Alpha = 1; }, () => { });
        }
    }
}

/// <summary>Громкость плеера: капсула выдвигается вверх над динамиком; нажатие на динамик в ней — без звука.</summary>
public sealed class VolumeCapsule
{
    private readonly Player _p = Player.I;
    private readonly UIControl _layer = new() { Hidden = true, AutoresizingMask = UIViewAutoresizing.FlexibleDimensions };
    private readonly UIView _capsule = new();
    private readonly UILabel _value = Skin.Label((nfloat)11.5, Skin.Accent, UIFontWeight.Regular, UITextAlignment.Center);
    private readonly EqSlider _slider = new(0, 100);
    private readonly IconButton _mute = new(Icon.Speaker, "Volume", Skin.White(0xD9));

    public event Action? Changed;
    public bool IsOpen => !_layer.Hidden;

    public VolumeCapsule(UIView parent)
    {
        _layer.Frame = parent.Bounds;
        parent.AddSubview(_layer);
        _layer.TouchDown += (_, _) => Close();
        Skin.Round(_capsule, Skin.Argb(0xF2161616), 22, Skin.White(0x26));
        _capsule.Layer.AnchorPoint = new CGPoint(0.5, 1);
        _capsule.Bounds = new CGRect(0, 0, 44, 210);
        _value.Frame = new CGRect(0, 10, 44, 14);
        _slider.Frame = new CGRect(9, 28, 26, 138);
        _mute.Frame = new CGRect(0, 168, 44, 42);
        foreach (var part in new UIView[] { _value, _slider, _mute }) _capsule.AddSubview(part);
        _layer.AddSubview(_capsule);
        _slider.Changed += v => { _p.SetVolume(v); Sync(); };
        _mute.Clicked += () => { _p.ToggleMute(); Sync(); };
    }

    public void Toggle(UIView anchor)
    {
        if (IsOpen) { Close(); return; }
        var at = anchor.ConvertRectToView(anchor.Bounds, _layer);
        Sync();
        _capsule.Transform = CGAffineTransform.MakeIdentity();
        _capsule.Center = new CGPoint(at.GetMidX(), at.Bottom);
        _capsule.Transform = CGAffineTransform.MakeScale(1, 0.25f);
        _capsule.Alpha = 0;
        _layer.Hidden = false;
        UIView.Animate(0.22, 0, UIViewAnimationOptions.CurveEaseOut, () => { _capsule.Transform = CGAffineTransform.MakeIdentity(); _capsule.Alpha = 1; }, () => { });
    }

    public void Close()
    {
        if (!IsOpen) return;
        _p.SaveSession();
        UIView.Animate(0.16, () => { _capsule.Transform = CGAffineTransform.MakeScale(1, 0.25f); _capsule.Alpha = 0; }, () => _layer.Hidden = true);
    }

    private void Sync()
    {
        int v = (int)Math.Round(_p.Volume);
        _slider.Value = _p.Muted ? 0 : v;
        _value.Text = _p.Muted ? "—" : v.ToString();
        _mute.Vector!.Kind = _p.Muted || v <= 0 ? Icon.SpeakerMute : Icon.Speaker;
        _mute.Vector.VolumeLevel = v / 100.0;
        Changed?.Invoke();
    }
}
