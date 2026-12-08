using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using Walkman.Core.Cassette;
using Walkman.Core.Sound;
using Walkman.Player.Droid.Core;
using Walkman.Player.Droid.Ui;

using Path = Android.Graphics.Path;

namespace Walkman.Player.Droid;

/// <summary>
/// Главный экран: «сейчас играет» (обложка или кассета), библиотека, очередь
/// и окно настройки звука — то же, что показывает Windows-плеер.
/// </summary>
[Activity(Label = "WALKMAN", MainLauncher = true, Exported = true,
    Theme = "@android:style/Theme.Material.NoActionBar",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden
                    | ConfigChanges.ScreenLayout | ConfigChanges.UiMode)]
public class MainActivity : Activity
{
    private const int RequestTree = 1001;
    private const int RequestFile = 1002;
    private const int RequestMedia = 1003;

    private readonly PlayerHub _hub = PlayerHub.Instance;

    private FrameLayout _root = null!;
    private LibraryScreen _library = null!;
    private FrameLayout _player = null!;
    private QueueSheet _queue = null!;
    private SoundSheet _sound = null!;
    private SpatialSheet _spatial = null!;

    private FrameLayout _stage = null!;
    private ImageView _cover = null!;
    private CassetteView _cassette = null!;
    private TextView _format = null!;
    private ImageView _hr = null!;
    private TextView _title = null!;
    private TextView _artist = null!;
    private TextView _album = null!;
    private TextView _position = null!;
    private TextView _duration = null!;
    private TextView _queuePos = null!;
    private TextView _status = null!;
    private SeekLine _seek = null!;
    private ImageView _playIcon = null!;
    private ImageView _repeatIcon = null!;
    private ImageView _shuffleIcon = null!;
    private ImageView _favoriteIcon = null!;

    private ImageView _miniCover = null!;
    private TextView _miniTitle = null!;
    private TextView _miniArtist = null!;
    private ImageView _miniPlay = null!;

    private Handler _ticker = null!;
    private bool _showCassette;
    private Walkman.Player.Droid.Core.LibraryTrack? _shownTrack;
    private LinearLayout _infoBlock = null!;

    private readonly Java.Lang.Runnable _tick = null!;

    public MainActivity()
    {
        _tick = new Java.Lang.Runnable(Tick)!;
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Boot.Init(this);            // контекст, токены, каталоги, движок
        base.OnCreate(savedInstanceState);

        _root = new FrameLayout(this);
        _root.SetBackgroundColor(new Color(Skin.Bg));

        _library = new LibraryScreen(this);
        _library.TrackPicked += track => _ = PlayTrackAsync(track);
        _library.AddFolderRequested += PickFolder;
        _library.SettingsRequested += ShowSettings;
        _library.SearchRequested += () => _library.SetTab(0);
        _root.AddView(_library.Root, Match());

        _player = BuildPlayer();
        _player.Visibility = ViewStates.Gone;
        _root.AddView(_player, Match());

        var mini = BuildMiniBar();
        _library.AttachBottomBar(mini);

        _queue = new QueueSheet(this);
        _queue.AddFileRequested += PickFile;
        _queue.AddFolderRequested += PickFolder;
        _root.AddView(_queue.Root, Match());

        _spatial = new SpatialSheet(this);
        _root.AddView(_spatial.Root, Match());

        _sound = new SoundSheet(this, () => _spatial.Show());
        _root.AddView(_sound.Root, Match());

        SetContentView(_root);

        // шапка не должна уезжать под строку состояния (в Windows её просто нет)
        int statusBar = 0;
        int resId = Resources!.GetIdentifier("status_bar_height", "dimen", "android");
        if (resId > 0) statusBar = Resources.GetDimensionPixelSize(resId);
        _root.SetPadding(0, statusBar, 0, 0);

        _ticker = new Handler(Looper.MainLooper!);
        _ticker.PostDelayed(_tick, 250);

        RequestMediaPermission();
        _ = InitAsync();
    }

    private static FrameLayout.LayoutParams Match()
        => new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);

    // ─── экран «сейчас играет» ────────────────────────────────────────────────
    private FrameLayout BuildPlayer()
    {
        var column = Skin.Column();
        column.SetBackgroundColor(new Color(Skin.Bg));

        // верхняя панель: свернуть в библиотеку, очередь, меню
        var bar = Skin.Row2();
        bar.SetPadding(Skin.Dp(10), Skin.Dp(10), Skin.Dp(10), Skin.Dp(4));
        var collapse = new GlyphButton(this, Glyph.Collapse, 44, 20, Skin.Text);
        collapse.Clicked += (_, _) => ShowLibrary();
        bar.AddView(collapse, Skin.Lp(Skin.Dp(44), Skin.Dp(44)));
        bar.AddView(new View(this), Skin.Lp(0, Skin.Dp(1), 1f));

        var queueButton = new GlyphButton(this, Glyph.Queue, 44, 20, Skin.Text);
        queueButton.Clicked += (_, _) => _queue.Show();
        bar.AddView(queueButton, Skin.Lp(Skin.Dp(44), Skin.Dp(44)));

        var menuButton = new GlyphButton(this, Glyph.Menu, 44, 18, Skin.Text);
        menuButton.Clicked += (_, _) => ShowMenu();
        bar.AddView(menuButton, Skin.Lp(Skin.Dp(44), Skin.Dp(44)));
        column.AddView(bar);

        // сцена: обложка или кассета
        _stage = new FrameLayout(this);
        var stageLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f);
        stageLp.LeftMargin = Skin.Dp(16);
        stageLp.RightMargin = Skin.Dp(16);
        column.AddView(_stage, stageLp);

        _cover = new ImageView(this);
        _cover.SetScaleType(ImageView.ScaleType.FitCenter);
        _cover.Clickable = true;
        _cover.Click += (_, _) => ToggleCassette();
        _stage.AddView(_cover, Match());

        _cassette = new CassetteView(this) { Visibility = ViewStates.Gone };
        _stage.AddView(_cassette, Match());

        // строка формата + значок HR
        // формат/название/исполнитель/альбом — один блок: на экране кассеты он не нужен
        _infoBlock = Skin.Column();
        var formatRow = Skin.Row2();
        formatRow.SetGravity(GravityFlags.CenterHorizontal);
        formatRow.SetPadding(Skin.Dp(20), Skin.Dp(10), Skin.Dp(20), 0);
        _format = Skin.Label("", 13, Skin.Accent, Skin.Regular);
        _format.Gravity = GravityFlags.Center;
        formatRow.AddView(_format);
        _hr = new ImageView(this);
        var hrBitmap = Walkman.Player.Droid.Assets.Bitmap("ui/hr_mark.png");
        if (hrBitmap is not null) _hr.SetImageBitmap(hrBitmap);
        _hr.Visibility = ViewStates.Gone;
        var hrLp = Skin.Lp(Skin.Dp(24), Skin.Dp(14));
        hrLp.LeftMargin = Skin.Dp(7);
        formatRow.AddView(_hr, hrLp);
        _infoBlock.AddView(formatRow);

        // название / исполнитель / альбом
        _title = Skin.Label("", 23, Skin.Text, Skin.Light);
        _title.Gravity = GravityFlags.Center;
        _title.SetPadding(Skin.Dp(20), Skin.Dp(6), Skin.Dp(20), 0);
        _title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        _title.Clickable = true;
        _infoBlock.AddView(_title);

        var under = Skin.Row2();
        under.SetGravity(GravityFlags.CenterHorizontal);
        under.SetPadding(Skin.Dp(20), Skin.Dp(4), Skin.Dp(20), 0);
        _artist = Skin.Label("", 14, Skin.Text2);
        under.AddView(_artist);
        _favoriteIcon = new ImageView(this);
        var fav = Walkman.Player.Droid.Assets.Bitmap("ui/favorite_off.png");
        if (fav is not null) _favoriteIcon.SetImageBitmap(fav);
        _favoriteIcon.Alpha = 0.7f;
        _favoriteIcon.Clickable = true;
        _favoriteIcon.Click += (_, _) => { _hub.ToggleFavorite(); UpdateTransport(); };
        var favLp = Skin.Lp(Skin.Dp(26), Skin.Dp(26));
        favLp.LeftMargin = Skin.Dp(10);
        under.AddView(_favoriteIcon, favLp);
        _infoBlock.AddView(under);

        _album = Skin.Label("", 13, Skin.Text3);
        _album.Gravity = GravityFlags.Center;
        _album.SetPadding(Skin.Dp(20), Skin.Dp(2), Skin.Dp(20), 0);
        _album.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        _infoBlock.AddView(_album);

        _status = Skin.Label("", 11, Skin.Text3);
        _status.Gravity = GravityFlags.Center;
        _status.SetPadding(Skin.Dp(20), Skin.Dp(4), Skin.Dp(20), 0);
        _infoBlock.AddView(_status);
        column.AddView(_infoBlock, Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        // полоса перемотки и время
        _seek = new SeekLine(this);
        _seek.Seeked += seconds => { _hub.Seek(seconds); UpdateProgress(); };
        column.AddView(_seek, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(40)));

        var times = Skin.Row2();
        times.SetPadding(Skin.Dp(20), 0, Skin.Dp(20), Skin.Dp(2));
        _position = Skin.Label("00:00", 11, Skin.Text3);
        _queuePos = Skin.Label("", 11, Skin.Text3);
        _queuePos.Gravity = GravityFlags.Center;
        _duration = Skin.Label("00:00", 11, Skin.Text3);
        _duration.Gravity = GravityFlags.Right;
        times.AddView(_position, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        times.AddView(_queuePos, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        times.AddView(_duration, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        column.AddView(times);

        // транспорт
        var transport = Skin.Row2();
        transport.SetGravity(GravityFlags.Center);
        transport.SetPadding(0, Skin.Dp(6), 0, Skin.Dp(18));

        _repeatIcon = TransportIcon("repeat_all", 36, () => { _hub.CycleRepeat(); UpdateTransport(); }, 0.5f);
        transport.AddView(_repeatIcon, Square(46));

        transport.AddView(TransportIcon("prev", 48, () => { _hub.Previous(); UpdateNowPlaying(); }), Square(48));

        var playHolder = new FrameLayout(this);
        playHolder.Background = null;
        _playIcon = new ImageView(this);
        _playIcon.SetScaleType(ImageView.ScaleType.FitCenter);
        playHolder.AddView(_playIcon, Match());
        playHolder.Clickable = true;
        playHolder.Click += (_, _) => { _hub.TogglePlay(); UpdateTransport(); };
        var playLp = new LinearLayout.LayoutParams(Skin.Dp(64), Skin.Dp(64));
        playLp.LeftMargin = Skin.Dp(18);
        playLp.RightMargin = Skin.Dp(18);
        transport.AddView(playHolder, playLp);

        transport.AddView(TransportIcon("next", 48, () => { _hub.Next(); UpdateNowPlaying(); }), Square(48));

        _shuffleIcon = TransportIcon("shuffle", 36, () => { _hub.ToggleShuffle(); UpdateTransport(); }, 0.55f);
        transport.AddView(_shuffleIcon, Square(46));

        column.AddView(transport);

        var frame = new FrameLayout(this);
        frame.AddView(column, Match());
        return frame;
    }

    private static LinearLayout.LayoutParams Square(int dp) => Skin.Lp(Skin.Dp(dp), Skin.Dp(dp));

    private ImageView TransportIcon(string asset, int sizeDp, Action click, float alpha = 1f)
    {
        var image = new ImageView(this);
        var bmp = Walkman.Player.Droid.Assets.Bitmap("ui/" + asset + ".png");
        if (bmp is not null) image.SetImageBitmap(bmp);
        image.SetScaleType(ImageView.ScaleType.FitCenter);
        image.Alpha = alpha;
        image.Clickable = true;
        image.Click += (_, _) => click();
        return image;
    }

    // ─── мини-плеер внизу библиотеки ──────────────────────────────────────────
    private View BuildMiniBar()
    {
        var bar = Skin.Row2();
        bar.SetBackgroundColor(new Color(unchecked((int)0xF2161616)));
        bar.SetPadding(Skin.Dp(14), Skin.Dp(8), Skin.Dp(6), Skin.Dp(8));
        bar.Clickable = true;
        bar.Click += (_, _) => ShowPlayer();

        _miniCover = new ImageView(this);
        _miniCover.SetScaleType(ImageView.ScaleType.CenterCrop);
        _miniCover.ClipToOutline = true;
        bar.AddView(_miniCover, Skin.Lp(Skin.Dp(48), Skin.Dp(48)));

        var text = Skin.Column();
        _miniTitle = Skin.Label("", 14, Skin.Text);
        _miniTitle.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        _miniArtist = Skin.Label("", 12, unchecked((int)0x99FFFFFF));
        text.AddView(_miniTitle);
        text.AddView(_miniArtist);
        var textLp = Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f);
        textLp.LeftMargin = Skin.Dp(12);
        bar.AddView(text, textLp);

        _miniPlay = new ImageView(this);
        _miniPlay.SetScaleType(ImageView.ScaleType.FitCenter);
        _miniPlay.Clickable = true;
        _miniPlay.Click += (_, _) => { _hub.TogglePlay(); UpdateTransport(); };
        bar.AddView(_miniPlay, Skin.Lp(Skin.Dp(38), Skin.Dp(38)));
        bar.AddView(TransportIcon("prev", 26, () => { _hub.Previous(); UpdateNowPlaying(); }), Skin.Lp(Skin.Dp(38), Skin.Dp(38)));
        bar.AddView(TransportIcon("next", 26, () => { _hub.Next(); UpdateNowPlaying(); }), Skin.Lp(Skin.Dp(44), Skin.Dp(44)));

        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        bar.LayoutParameters = lp;
        return bar;
    }

    // ─── навигация ────────────────────────────────────────────────────────────
    private void ShowPlayer()
    {
        _library.Root.Visibility = ViewStates.Gone;
        _player.Visibility = ViewStates.Visible;
        int height = _player.Height > 0 ? _player.Height : Skin.Dp(600);
        _player.TranslationY = height;
        _player.Animate()!.Cancel();
        _player.Animate()!.TranslationY(0f).SetDuration(230).Start();
        UpdateNowPlaying();
        UpdateTransport();
    }

    private void ShowLibrary()
    {
        int height = _player.Height > 0 ? _player.Height : Skin.Dp(600);
        _player.Animate()!.Cancel();
        _player.Animate()!.TranslationY(height).SetDuration(210)
            .WithEndAction(new Java.Lang.Runnable(() =>
            {
                _player.Visibility = ViewStates.Gone;
                _player.TranslationY = 0f;
                _library.Root.Visibility = ViewStates.Visible;
                _library.Busy = _library.Busy;   // пересобрать список
            }))!.Start();
    }

    private void ToggleCassette()
    {
        _showCassette = !_showCassette;
        _hub.SetCassetteScreen(_showCassette);
        FlipStage(() =>
        {
            ApplyCassetteLayout();
            UpdateNowPlaying();
        });
    }

    /// <summary>Переворот сцены: обложка «уходит» на 90°, на её месте появляется кассета.</summary>
    private void FlipStage(Action swap)
    {
        _stage.SetCameraDistance(Skin.Density * 12000f);
        _stage.Animate()!.Cancel();
        _stage.Animate()!.RotationY(90f).SetDuration(130)
            .WithEndAction(new Java.Lang.Runnable(() =>
            {
                swap();
                _stage.RotationY = -90f;
                _stage.Animate()!.RotationY(0f).SetDuration(150).Start();
            }))!.Start();
    }

    /// <summary>На экране кассеты под ней ничего не печатаем — только полоса и транспорт, как на Windows.</summary>
    private void ApplyCassetteLayout()
    {
        _cassette.Visibility = _showCassette ? ViewStates.Visible : ViewStates.Gone;
        _cover.Visibility = _showCassette ? ViewStates.Gone : ViewStates.Visible;
        _infoBlock.Visibility = _showCassette ? ViewStates.Gone : ViewStates.Visible;
    }

    private void ShowMenu()
    {
        var items = new[] { "Sound adjustments", "Visualizer (кассета)", "Очередь", "Настройки" };
        var dialog = new AlertDialog.Builder(this);
        dialog.SetTitle("WALKMAN");
        var sequence = items.Select(i => (Java.Lang.ICharSequence)new Java.Lang.String(i)).ToArray();
        dialog.SetItems(sequence, (_, e) =>
        {
            switch (e.Which)
            {
                case 0: _sound.Show(); break;
                case 1: ToggleCassette(); break;
                case 2: _queue.Show(); break;
                case 3: ShowSettings(); break;
            }
        });
        dialog.Show();
    }

    private void ShowSettings()
    {
        var settings = _hub.Settings;
        var names = new[]
        {
            "Продолжать с прошлого раза",
            "Автовоспроизведение",
            "Открывать на экране кассеты",
            "Уважать системную громкость",
            "Сводить всё в 48 кГц",
            "Читать теги при сканировании"
        };
        var checks = new[]
        {
            settings.ResumePosition, settings.AutoPlay, settings.StartOnCassette,
            settings.UseSystemVolume, settings.ForceWindowsRate, settings.ScanTags
        };
        var builder = new AlertDialog.Builder(this);
        builder.SetTitle("Настройки");
        builder.SetMultiChoiceItems(names, checks, (_, e) =>
        {
            bool value = e.IsChecked;
            switch (e.Which)
            {
                case 0: settings.ResumePosition = value; break;
                case 1: settings.AutoPlay = value; break;
                case 2: settings.StartOnCassette = value; break;
                case 3: settings.UseSystemVolume = value; break;
                case 4: settings.ForceWindowsRate = value; break;
                case 5: settings.ScanTags = value; break;
            }
        });
        builder.SetPositiveButton("Готово", (EventHandler<DialogClickEventArgs>?)null);
        builder.Show();
    }

    // ─── воспроизведение ──────────────────────────────────────────────────────
    private async Task PlayTrackAsync(LibraryTrack track)
    {
        var list = _library.VisibleTracks();
        int index = list.IndexOf(track);
        bool ok = index >= 0
            ? await _hub.PlayFromListAsync(list, index)
            : await _hub.PlayFromListAsync(new List<LibraryTrack> { track }, 0);
        if (!ok) Toast.MakeText(this, _hub.StatusLine, ToastLength.Short)?.Show();
        ShowPlayer();
        UpdateNowPlaying();
        UpdateTransport();
    }

    private async Task InitAsync()
    {
        try { await _hub.RestoreAsync(); }
        catch (Exception ex) { Files.Log("restore: " + ex.Message); }

        _showCassette = _hub.CassetteScreen;
        ApplyCassetteLayout();
        if (_hub.Current is not null && (_hub.Settings.AutoPlay || _hub.IsPlaying)) ShowPlayer();
        else ShowLibrary();

        _library.Refresh();
        UpdateNowPlaying();
        UpdateTransport();
    }

    private void Tick()
    {
        UpdateProgress();
        UpdateTransport();
        if (!ReferenceEquals(_hub.Current, _shownTrack)) UpdateNowPlaying();
        _ticker.PostDelayed(_tick, 250);
    }

    private void UpdateProgress()
    {
        double duration = _hub.Duration;
        double position = _hub.Position;
        _seek.Duration = duration;
        _seek.Position = position;
        _position.Text = Skin.Time(position);
        _duration.Text = Skin.Time(duration);
        int count = _hub.Queue.Count;
        _queuePos.Text = count > 1 ? (_hub.CurrentIndex + 1) + "/" + count : "";
    }

    private void UpdateNowPlaying()
    {
        var track = _hub.Current;
        if (track is null)
        {
            _title.Text = "Ничего не играет";
            _artist.Text = "";
            _album.Text = "";
            _format.Text = "";
            _hr.Visibility = ViewStates.Gone;
            _status.Text = _hub.StatusLine;
            _cover.SetImageBitmap(Walkman.Player.Droid.Assets.Bitmap("ui/no_track.png"));
            _stage.Background = null;
            _miniTitle.Text = "Ничего не играет";
            _miniArtist.Text = "";
            _miniCover.SetImageBitmap(null);
            ApplyCassetteLayout();
            return;
        }

        _title.Text = _hub.TagTitle.Length > 0 ? _hub.TagTitle : track.FileTitle;
        _artist.Text = _hub.TagArtist.Length > 0 ? _hub.TagArtist : track.Artist;
        _album.Text = _hub.TagAlbum.Length > 0 ? _hub.TagAlbum : (track.Album.Length > 0 ? track.Album : track.Kind);
        _format.Text = _hub.Format.Label;
        _hr.Visibility = _hub.Format.IsHiRes ? ViewStates.Visible : ViewStates.Gone;
        _status.Text = _hub.StatusLine;

        var cover = LibraryScreen.LoadBitmap(_hub.CoverPath) ?? LibraryScreen.LoadBitmap(track.Cover);
        if (cover is not null)
        {
            _cover.SetImageBitmap(cover);
            _cover.Background = null;
        }
        else
        {
            _cover.SetImageBitmap(Walkman.Player.Droid.Assets.Bitmap("ui/no_track.png"));
            _cover.Background = Skin.SceneBackground();
        }

        _miniTitle.Text = _title.Text;
        _miniArtist.Text = (_artist.Text ?? "") + (track.Kind.Length > 0 ? "   ·   " + track.Kind : "");
        var thumb = LibraryScreen.LoadBitmap(track.Cover);
        _miniCover.SetImageBitmap(thumb);
        if (thumb is null) _miniCover.Background = Skin.Round(unchecked((int)0xFF1E1E1E), 4);

        _cassette.Kind = track.Cassette;
        _cassette.TitleText = _title.Text ?? "";
        _cassette.ArtistText = _artist.Text ?? "";
        _cassette.PlayState = _hub.IsPlaying
            ? PlayState.Playing
            : (_hub.Engine.IsPaused ? PlayState.Paused : PlayState.Paused);
        _shownTrack = track;

        UpdateProgress();
    }

    private void UpdateTransport()
    {
        bool playing = _hub.IsPlaying;
        var glyph = Walkman.Player.Droid.Assets.Bitmap(playing ? "ui/pause.png" : "ui/play.png");
        if (glyph is not null)
        {
            _playIcon.SetImageBitmap(glyph);
            _miniPlay.SetImageBitmap(glyph);
        }
        string repeat = _hub.Repeat switch
        {
            RepeatMode.All => "repeat_all",
            RepeatMode.One => "repeat_one",
            _ => "repeat_all"
        };
        var repeatBitmap = Walkman.Player.Droid.Assets.Bitmap("ui/" + repeat + ".png");
        if (repeatBitmap is not null) _repeatIcon.SetImageBitmap(repeatBitmap);
        _repeatIcon.Alpha = _hub.Repeat == RepeatMode.Off ? 0.35f : 1f;
        _shuffleIcon.Alpha = _hub.Shuffle ? 1f : 0.35f;

        var favorite = Walkman.Player.Droid.Assets.Bitmap(_hub.IsFavorite(_hub.Current) ? "ui/favorite_on.png" : "ui/favorite_off.png");
        if (favorite is not null) _favoriteIcon.SetImageBitmap(favorite);

        if (_hub.Current is not null && _showCassette)
        {
            _cassette.PlayState = _hub.IsPlaying ? PlayState.Playing : PlayState.Paused;
        }
    }

    // ─── разрешения и SAF ────────────────────────────────────────────────────
    private void RequestMediaPermission()
    {
        string permission = Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu
            ? "android.permission.READ_MEDIA_AUDIO"
            : Android.Manifest.Permission.ReadExternalStorage;
        if (CheckSelfPermission(permission) != Permission.Granted)
            RequestPermissions(new[] { permission }, RequestMedia);
        else
            _ = RescanAsync();
    }

    private async Task RescanAsync()
    {
        try
        {
            _library.Busy = true;
            await _hub.RescanAsync();
        }
        catch (Exception ex) { Files.Log("scan: " + ex.Message); }
        finally
        {
            Files.Log($"scan done: {_hub.Library.Count} треков");
            _library.Busy = false;
            _library.Refresh();
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == RequestMedia && grantResults.Length > 0 && grantResults[0] == Permission.Granted)
            _ = RescanAsync();
    }

    private void PickFolder()
    {
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission);
        try { StartActivityForResult(intent, RequestTree); }
        catch (Exception ex) { Toast.MakeText(this, "Нет файлового менеджера: " + ex.Message, ToastLength.Long)?.Show(); }
    }

    private void PickFile()
    {
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("audio/*");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission);
        try { StartActivityForResult(intent, RequestFile); }
        catch (Exception ex) { Toast.MakeText(this, "Нет файлового менеджера: " + ex.Message, ToastLength.Long)?.Show(); }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (resultCode != Result.Ok || data?.Data is null) return;
        var uri = data.Data;

        if (requestCode == RequestTree)
        {
            try
            {
                ContentResolver?.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission);
            }
            catch (Exception ex) { Files.Log("persist tree: " + ex.Message); }

            _ = AddTreeAsync(uri);
        }
        else if (requestCode == RequestFile)
        {
            try
            {
                ContentResolver?.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission);
            }
            catch (Exception) { }

            _ = PlayUriAsync(uri);
        }
    }

    private async Task AddTreeAsync(Android.Net.Uri uri)
    {
        try
        {
            _library.Busy = true;
            await _hub.AddTreeAsync(uri);
        }
        catch (Exception ex) { Files.Log("add tree: " + ex.Message); }
        finally
        {
            Files.Log($"scan done: {_hub.Library.Count} треков");
            _library.Busy = false;
            _library.Refresh();
        }
    }

    private async Task PlayUriAsync(Android.Net.Uri uri)
    {
        string name = "";
        try
        {
            using var cursor = ContentResolver?.Query(uri, null, null, null, null);
            if (cursor is not null && cursor.MoveToFirst())
            {
                int index = cursor.GetColumnIndex(Android.Provider.OpenableColumns.DisplayName!);
                if (index >= 0) name = cursor.GetString(index) ?? "";
            }
        }
        catch (Exception) { }
        if (string.IsNullOrEmpty(name)) name = uri.LastPathSegment ?? "audio";

        var track = new LibraryTrack { Uri = uri.ToString()!, FileName = name };
        bool ok = await _hub.PlayFromListAsync(new List<LibraryTrack> { track }, 0);
        if (!ok) Toast.MakeText(this, _hub.StatusLine, ToastLength.Short)?.Show();
        ShowPlayer();
        UpdateNowPlaying();
        UpdateTransport();
    }

    // ─── жизненный цикл ──────────────────────────────────────────────────────
    protected override void OnResume()
    {
        base.OnResume();
        _library.Refresh();
        UpdateNowPlaying();
        UpdateTransport();
    }

    protected override void OnPause()
    {
        base.OnPause();
        _hub.SaveSession();
    }

    protected override void OnDestroy()
    {
        _ticker.RemoveCallbacksAndMessages(null);
        base.OnDestroy();
    }

    public override void OnBackPressed()
    {
        if (_spatial.Visible) { _spatial.Hide(); return; }
        if (_sound.Visible) { _sound.Hide(); return; }
        if (_queue.Visible) { _queue.Hide(); return; }
        if (_player.Visibility == ViewStates.Visible) { ShowLibrary(); return; }
        base.OnBackPressed();
    }
}
