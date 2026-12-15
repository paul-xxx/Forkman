using System;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Walkman.Core.Cassette;
using Walkman.Player.Droid.Core;
using RepeatMode = Walkman.Player.Droid.Core.RepeatMode;

namespace Walkman.Player.Droid.Ui;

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
    private readonly TrackSlider _seek;
    private readonly TextView _timeNow;
    private readonly TextView _timeTotal;
    private readonly TextView _queuePosition;
    private readonly IconButton _play;
    private readonly IconButton _repeat;
    private readonly IconButton _shuffle;
    private readonly VolumeCapsule _volume;

    private bool _cassetteScreen;
    private LibraryTrack? _shownTrack;
    private int _shownIndex = -1;
    private string? _shownCover;
    private bool? _shownPlaying;
    private bool? _shownFavorite;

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
        var cassetteLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        cassetteLp.SetMargins(Skin.Dp(10), Skin.Dp(4), Skin.Dp(10), 0);
        _artArea.AddView(_cassetteHost, cassetteLp);

        // ── перемотка (Margin 14,10,14,0) ───────────────────────────────────────
        _seek = new TrackSlider(host);
        _seek.Touched += v => { _hub.Seek(v); _timeNow!.Text = Skin.Time(v); };
        _seek.Changing += v => _timeNow!.Text = Skin.Time(v);
        _seek.Committed += v => { if (Math.Abs(v - _hub.Position) > 0.05) _hub.Seek(v); };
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
        prev.Clicked += () => _hub.Previous();
        center.AddView(prev, Skin.Lp(Skin.Dp(48), Skin.Dp(48)));
        _play = new IconButton(host, "play", 64);
        _play.Clicked += () => { _hub.TogglePlay(); UpdateTransport(animate: true); };
        var playLp = Skin.Lp(Skin.Dp(64), Skin.Dp(64));
        playLp.LeftMargin = playLp.RightMargin = Skin.Dp(18);
        center.AddView(_play, playLp);
        var next = new IconButton(host, "next", 48);
        next.Clicked += () => _hub.Next();
        center.AddView(next, Skin.Lp(Skin.Dp(48), Skin.Dp(48)));
        transport.AddView(center, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Center));

        _shuffle = new IconButton(host, "shuffle", 36);
        _shuffle.Image!.Alpha = 0.5f;
        _shuffle.Clicked += () => { _hub.ToggleShuffle(); UpdateTransport(animate: true); };
        transport.AddView(_shuffle, new FrameLayout.LayoutParams(Skin.Dp(46), Skin.Dp(46), GravityFlags.Right | GravityFlags.CenterVertical));
        var transportLp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(66));
        transportLp.SetMargins(Skin.Dp(10), Skin.Dp(14), Skin.Dp(10), Skin.Dp(26));
        _content.AddView(transport, transportLp);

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
    public void ApplyInsets(int top, int bottom) => _content.SetPadding(0, top, 0, bottom);

    public bool VolumeOpen => _volume.IsOpen;
    public void CloseVolume() => _volume.Close();
    public bool CassetteScreen => _cassetteScreen;

    // ── кассета (Visualizer): переворот, как ShowCassetteScreen ─────────────────
    public void ToggleCassette() => ShowCassette(!_cassetteScreen, animate: true);

    public void ShowCassette(bool cassette, bool animate)
    {
        if (_cassetteScreen == cassette && animate) return;
        _cassetteScreen = cassette;
        _hub.SetCassetteScreen(cassette);
        UpdateCassette();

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

    private void UpdateCassette()
    {
        var track = _hub.Current;
        _cassette.Kind = track?.Cassette ?? CassetteKind.Chf;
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
            return;
        }

        _title.Text = _hub.TagTitle.Length > 0 ? _hub.TagTitle : track.FileTitle;
        _artist.Text = _hub.TagArtist.Length > 0 ? _hub.TagArtist : track.Artist;
        _album.Text = _hub.TagAlbum.Length > 0 ? _hub.TagAlbum : track.Album;
        _format.Text = _hub.Format.Label;
        _hr.Visibility = _hub.Format.IsHiRes ? ViewStates.Visible : ViewStates.Gone;
        SetCover(_hub.CoverPath ?? track.Cover);
        UpdateCassette();
        _shownFavorite = null;
        UpdateTransport(animate: false);

        if (changed) AnimateTrackIn(direction);
    }

    /// <summary>Новый трек въезжает сбоку (44 dp) и проявляется; обложка чуть раньше текста.</summary>
    private void AnimateTrackIn(int direction)
    {
        if (_artGroup.Visibility != ViewStates.Visible || Root.Visibility != ViewStates.Visible) return;
        View[] parts = { _coverFrame, (View)_format.Parent!, (View)_title.Parent!, _artist, _album };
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
        double duration = _hub.Duration;
        double position = _hub.Position;
        _seek.Maximum = Math.Max(0.001, duration);
        _seek.Value = position;
        if (!_seek.IsDragging) _timeNow.Text = Skin.Time(position);
        _timeTotal.Text = Skin.Time(duration);
        int count = _hub.Queue.Count;
        _queuePosition.Text = count > 0 && _hub.CurrentIndex >= 0 ? (_hub.CurrentIndex + 1) + "/" + count : "";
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
