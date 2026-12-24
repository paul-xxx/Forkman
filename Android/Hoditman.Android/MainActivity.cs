using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Hoditman.Droid.Core;
using Hoditman.Droid.Ui;

namespace Hoditman.Droid;

/// <summary>
/// Одно окно, как MainWindow Windows-плеера: сцена из двух слоёв (библиотека и выезжающий
/// поверх неё плеер), очередь — лист поверх размытой сцены, «Sound adjustment» и «Настройки» —
/// страницы на весь экран вместо отдельных окон.
/// </summary>
[Activity(MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask,
    Theme = "@android:style/Theme.Material.NoActionBar",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden
                         | ConfigChanges.ScreenLayout | ConfigChanges.UiMode | ConfigChanges.SmallestScreenSize)]
public class MainActivity : Activity
{
    private const int RequestTree = 1001;
    private const int RequestFile = 1002;
    private const int RequestMedia = 1003;

    private readonly PlayerHub _hub = PlayerHub.Instance;

    private FrameLayout _root = null!;
    private FrameLayout _stage = null!;
    private LibraryScreen _library = null!;
    private PlayerScreen _player = null!;
    private QueueSheet _queue = null!;
#if TESTBUILD
    internal static PlayerScreen? PlayerForTest { get; private set; }
    internal ShakeSensor? ShakeForTest => _shake;
    internal static MainActivity? Current { get; private set; }
    internal static LibraryScreen? LibraryForTest { get; private set; }
#endif
    private SoundScreen _sound = null!;
    private SettingsScreen _settings = null!;
    private FoldersScreen _folders = null!;
    private ThemesScreen _themes = null!;

    private bool _playerOpen;
    private CoverFlight _flight = null!;
    private Handler _ticker = null!;
    private Java.Lang.Runnable _tick = null!;
    private LibraryTrack? _shownTrack;
    private int _shownQueueCount = -1;
    private int _shownLibraryCount = -1;
    private bool _treeForQueue;
    private EventHandler? _onTrack, _onState, _onLibrary, _onQueue;
    /// <summary>Сессия восстанавливается один раз за жизнь процесса (не при пересоздании Activity).</summary>
    private static bool _restored;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Boot.Init(this);
        base.OnCreate(savedInstanceState);

        // фон уходит под строку состояния и панель навигации, содержимое получает отступы
        Window!.SetDecorFitsSystemWindows(false);
        Window.SetStatusBarColor(Color.Transparent);
        Window.SetNavigationBarColor(Color.Transparent);
        Window.NavigationBarContrastEnforced = false;
        Window.SetBackgroundDrawable(new Android.Graphics.Drawables.ColorDrawable(Color.Black));

        _root = new FrameLayout(this);
        _root.SetBackgroundColor(Color.Black);

        _stage = new FrameLayout(this);
        _root.AddView(_stage, Fill());

        Skin.SetAccent(_hub.Settings.Accent);
        _library = new LibraryScreen(this);
#if TESTBUILD
        LibraryForTest = _library;
#endif
        _library.PlayRequested += (list, index) => _ = PlayAsync(list, index);
        _library.AddFolderRequested += () => PickFolder(forQueue: false);
        _library.SettingsRequested += () => _settings.Show();
        _library.MiniPlayerClicked += () => ShowPlayer(true);
        _library.FoldersRequested += () => _folders.Show();
        _library.MiniDragging += OnMiniDrag;
        _library.MiniReleased += OnMiniReleased;
        _stage.AddView(_library.Root, Fill());

        _player = new PlayerScreen(this) ;
#if TESTBUILD
        PlayerForTest = _player;
        Current = this;
#endif
        _player.Root.Visibility = ViewStates.Gone;
        _player.CollapseRequested += () => ShowPlayer(false);
        _player.QueueRequested += () => _queue.Show();
        _player.MenuRequested += ShowMenu;
        _player.Dragging += OnPlayerDrag;
        _player.DragReleased += OnPlayerDragReleased;
        _player.FullCassetteChanged += HideSystemBars;
        _hub.Chewed += _player.Chew;
        _hub.NetworkNeeded += AskNetwork;
        _hub.StreamFailed += SayStreamFailed;
        _stage.AddView(_player.Root, Fill());
        _flight = new CoverFlight(this, _stage, _player, _library);

        _queue = new QueueSheet(this);
        _queue.AddFileRequested += PickFile;
        _queue.AddFolderRequested += () => PickFolder(forQueue: true);
        _queue.OpenChanged += BlurStage;
        _root.AddView(_queue.Root, Fill());

        _sound = new SoundScreen(this);
        _root.AddView(_sound.Root, Fill());

        _settings = new SettingsScreen(this);
        _settings.AddFolderRequested += () => PickFolder(forQueue: false);
        _settings.RescanRequested += () => _ = RescanAsync();
        _settings.FoldersRequested += () => _folders.Show();
        _settings.LanguageChanged += ChangeLanguage;
        _settings.ThemesRequested += () => _themes.Show();
        _root.AddView(_settings.Root, Fill());

        _folders = new FoldersScreen(this);
        _folders.Changed += () => { _library.Refresh(); _settings.Refresh(); };
        _root.AddView(_folders.Root, Fill());
        _themes = new ThemesScreen(this);
        _themes.CassetteChanged += () => _player.UpdateCassette();
        _themes.AccentChanged += () => { Skin.SetAccent(_hub.Settings.Accent); Recreate(); };
        _root.AddView(_themes.Root, Fill());
        if (ThemesScreen.Reopen)
        {
            ThemesScreen.Reopen = false;
            _themes.ShowTab(1);
            _root.Post(() => { _settings.Show(); _themes.Show(); });
        }

        _root.SetOnApplyWindowInsetsListener(new InsetsListener(ApplyInsets));
        SetContentView(_root);

        _onTrack = (_, _) => RunOnUiThread(OnTrackChanged);
        _onState = (_, _) => RunOnUiThread(() =>
        {
            _player.UpdateTransport(animate: false);
            _library.UpdateMiniProgress();
        });
        _onLibrary = (_, _) => RunOnUiThread(() =>
        {
            _library.Refresh();
            _settings.Refresh();
        });
        _onQueue = (_, _) => RunOnUiThread(() => { if (_queue.Visible) _queue.Refresh(); });
        _hub.TrackChanged += _onTrack;
        _hub.StateChanged += _onState;
        _hub.LibraryChanged += _onLibrary;
        _hub.QueueChanged += _onQueue;

        _ticker = new Handler(Looper.MainLooper!);
        _tick = new Java.Lang.Runnable(Tick);
        _ticker.PostDelayed(_tick, 200);

#if TESTBUILD
        TestHooks.Read(Intent);
#endif
        RequestMediaPermission();
        _ = InitAsync();
    }

    private static FrameLayout.LayoutParams Fill() => new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);

    private void ApplyInsets(int top, int bottom)
    {
        _library.ApplyInsets(top, bottom);
        _player.ApplyInsets(top, bottom);
        _queue.ApplyInsets(top, bottom);
        _sound.ApplyInsets(top, bottom);
        _settings.ApplyInsets(top, bottom);
        _folders.ApplyInsets(top, bottom);
        _themes.ApplyInsets(top, bottom);
    }

    private sealed class InsetsListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        private readonly Action<int, int> _apply;

        public InsetsListener(Action<int, int> apply) { _apply = apply; }

        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
            _apply(bars.Top, bars.Bottom);
            return WindowInsets.Consumed!;
        }
    }

    /// <summary>Кассета на весь экран: панели системы прячутся, свайп от края показывает их на время.</summary>
    private void HideSystemBars(bool hide)
    {
        var controller = Window?.InsetsController;
        if (controller is null) return;
        controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
        if (hide) controller.Hide(WindowInsets.Type.SystemBars());
        else controller.Show(WindowInsets.Type.SystemBars());
    }

    // ─── слои: библиотека ↔ плеер (ShowPlayer) ───────────────────────────────
    private void ShowPlayer(bool open, bool animate = true)
    {
        if (open && _hub.Current is null) return;
        _playerOpen = open;
        if (open) _player.Open = true;       // закрытие — когда слой уйдёт, чтобы кассета не прыгала на ходу
        var layer = _player.Root;
        var lib = _library.Root;
        float height = Math.Max(_root.Height, Skin.Dp(700));
        if (open)
        {
            layer.Visibility = ViewStates.Visible;
            _player.Refresh();
        }
        else _player.CloseVolume();
        _library.UpdateMiniPlayer();

        layer.Animate()!.Cancel();
        lib.Animate()!.Cancel();
        if (!animate)
        {
            layer.TranslationY = open ? 0 : height;
            lib.ScaleX = lib.ScaleY = open ? 0.94f : 1f;
            lib.Alpha = open ? 0.4f : 1f;
            if (!open) layer.Visibility = ViewStates.Gone;
            _player.Open = open;
            _flight.Update();
            return;
        }
        if (open && layer.TranslationY == 0 && layer.Visibility == ViewStates.Visible && lib.Alpha < 0.5f) return;
        if (open && layer.TranslationY == 0) layer.TranslationY = height;

        Android.Animation.ITimeInterpolator ease = open ? new DecelerateInterpolator(2.5f) : new AccelerateInterpolator(1.6f);
        long duration = open ? 380 : 300;
        layer.Animate()!.TranslationY(open ? 0 : height).SetDuration(duration).SetInterpolator(ease)!
            .WithEndAction(new Java.Lang.Runnable(() =>
            {
                if (!_playerOpen) layer.Visibility = ViewStates.Gone;
                _player.Open = _playerOpen;
                _flight.Update();
            }))!.Start();
        lib.PivotX = lib.Width / 2f;
        lib.PivotY = lib.Height * 0.3f;
        lib.Animate()!.ScaleX(open ? 0.94f : 1f).ScaleY(open ? 0.94f : 1f).Alpha(open ? 0.4f : 1f)
            .SetDuration(duration).SetInterpolator(ease)!.Start();
    }

    /// <summary>Свайп вниз: плеер едет за пальцем, библиотека под ним проявляется.</summary>
    private void OnPlayerDrag(float dy)
    {
        if (!_playerOpen) return;
        float height = Math.Max(_root.Height, 1);
        float p = Math.Clamp(dy / height, 0f, 1f);
        _player.Root.Animate()!.Cancel();
        _library.Root.Animate()!.Cancel();
        _player.Root.TranslationY = dy;
        _flight.Update();
        var lib = _library.Root;
        lib.PivotX = lib.Width / 2f;
        lib.PivotY = lib.Height * 0.3f;
        lib.ScaleX = lib.ScaleY = 0.94f + 0.06f * p;
        lib.Alpha = 0.4f + 0.6f * p;
    }

    /// <summary>Свайп вверх по мини-плееру: Now Playing выезжает снизу за пальцем.</summary>
    private void OnMiniDrag(float dy)
    {
        if (_playerOpen || _hub.Current is null) return;
        var layer = _player.Root;
        float height = Math.Max(_root.Height, 1);
        if (layer.Visibility != ViewStates.Visible)
        {
            layer.Visibility = ViewStates.Visible;
            _player.Refresh();
        }
        layer.Animate()!.Cancel();
        _library.Root.Animate()!.Cancel();
        float p = Math.Clamp(dy / height, 0f, 1f);
        layer.TranslationY = height - dy;
        _flight.Update();
        var lib = _library.Root;
        lib.PivotX = lib.Width / 2f;
        lib.PivotY = lib.Height * 0.3f;
        lib.ScaleX = lib.ScaleY = 1f - 0.06f * p;
        lib.Alpha = 1f - 0.6f * p;
    }

    private void OnMiniReleased(float dy, float velocity)
    {
        if (_playerOpen || _hub.Current is null) return;
        float height = Math.Max(_root.Height, 1);
        if (dy > height * 0.2f || velocity > 1100 * Skin.Density)
        {
            ShowPlayer(true);
            return;
        }
        var layer = _player.Root;
        layer.Animate()!.TranslationY(height).SetDuration(220).SetInterpolator(new DecelerateInterpolator(2f))!
            .WithEndAction(new Java.Lang.Runnable(() =>
            {
                if (!_playerOpen) layer.Visibility = ViewStates.Gone;
                _flight.Update();
            }))!.Start();
        _library.Root.Animate()!.ScaleX(1f).ScaleY(1f).Alpha(1f).SetDuration(220).Start();
    }

    /// <summary>Отпустили дальше четверти экрана или смахнули — в библиотеку, иначе плеер возвращается.</summary>
    private void OnPlayerDragReleased(float dy, float velocity)
    {
        if (!_playerOpen) return;
        float height = Math.Max(_root.Height, 1);
        if (dy > height * 0.25f || velocity > 1100 * Skin.Density)
        {
            ShowPlayer(false);
            return;
        }
        _player.Root.Animate()!.TranslationY(0).SetDuration(260).SetInterpolator(new DecelerateInterpolator(2f))!.Start();
        _library.Root.Animate()!.ScaleX(0.94f).ScaleY(0.94f).Alpha(0.4f).SetDuration(260).Start();
    }

    /// <summary>Сцена под очередью размывается (StageBlur Radius 22), Android 12+.</summary>
    private void BlurStage(bool on)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.S) return;
        if (!on) { _stage.SetRenderEffect(null); return; }
        var anim = Android.Animation.ValueAnimator.OfFloat(1f, 22f);
        anim!.SetDuration(300);
        anim.Update += (_, a) =>
        {
            if (a.Animation?.AnimatedValue is not Java.Lang.Float f || !_queue.Visible) return;
            float r = f.FloatValue() * Skin.Density;
            _stage.SetRenderEffect(RenderEffect.CreateBlurEffect(r, r, Shader.TileMode.Clamp!));
        };
        anim.Start();
    }

    /// <summary>Меню ⋮ — светлое, как ContextMenu Windows-плеера.</summary>
    private void ShowMenu(View anchor)
    {
        Popups.ShowLight(anchor, new List<(string?, Action?)>
        {
            (Tr.S(Resource.String.menu_sound), () => _sound.Show()),
            (Tr.S(Resource.String.menu_visualizer), () => _player.ToggleCassette()),
            (null, null),
            (Tr.S(Resource.String.menu_settings), () => _settings.Show())
        });
    }

    // ─── состояние ────────────────────────────────────────────────────────────
    private void Tick()
    {
        UpdateShake();                       // включили, поставили на паузу, выбрали Direct
        if (_playerOpen) _player.UpdateProgress();
        _library.UpdateMiniProgress();
        if (!PlayerHub.SameTrack(_hub.Current, _shownTrack) && !(_hub.Current is null && _shownTrack is null)) OnTrackChanged();
        if (_queue.Visible && _shownQueueCount != _hub.Queue.Count)
        {
            _shownQueueCount = _hub.Queue.Count;
            _queue.Refresh();
        }
        if (_shownLibraryCount != _hub.Library.Count)
        {
            _shownLibraryCount = _hub.Library.Count;
            _library.Refresh();
        }
        _ticker.PostDelayed(_tick, 200);
    }

    /// <summary>Первый поток: только здесь плеер просит сеть, при запуске и для своих файлов она не нужна.</summary>
    private void AskNetwork(Action then)
        => Dialogs.Show(this, Tr.S(Resource.String.net_title), Tr.S(Resource.String.net_text), null, Tr.S(Resource.String.net_allow), () => { then(); return true; });

    private void SayStreamFailed(string name) => Toast.MakeText(this, name + ": " + Tr.S(Resource.String.stream_failed), ToastLength.Long)?.Show();

    private void OnTrackChanged()
    {
        _shownTrack = _hub.Current;
        _player.UpdateNowPlaying();
        _player.UpdateTransport(animate: false);
        _library.UpdateMiniPlayer();
        _library.Invalidate();
        if (_queue.Visible) _queue.Refresh();
        if (_hub.Current is null && _playerOpen) ShowPlayer(false);
    }

    private async Task PlayAsync(IList<LibraryTrack> list, int index)
    {
        bool ok = await _hub.PlayFromListAsync(list, index);
        if (!ok)
        {
            Toast.MakeText(this, _hub.StatusLine, ToastLength.Short)?.Show();
            return;
        }
        // трек играет прямо из библиотеки: Now Playing открывается мини-плеером или свайпом вверх
        OnTrackChanged();
    }

    private async Task InitAsync()
    {
        if (!_restored)
        {
            _restored = true;
            try { await _hub.RestoreAsync(); }
            catch (Exception ex) { Files.Log("restore: " + ex.Message); }
        }

        _player.ShowCassette(_hub.Settings.StartOnCassette || _hub.CassetteScreen, animate: false);
        OnTrackChanged();
        _library.Refresh();
        if (_hub.Current is not null && (_hub.Settings.AutoPlay || _hub.IsPlaying)) ShowPlayer(true, animate: false);
        else ShowPlayer(false, animate: false);
#if TESTBUILD
        await TestHooks.RunAsync(Intent, () => ShowPlayer(true, animate: false));
#endif
    }

    // ─── разрешения и SAF ─────────────────────────────────────────────────────
    private void RequestMediaPermission()
    {
        string permission = Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu
            ? "android.permission.READ_MEDIA_AUDIO"
            : Android.Manifest.Permission.ReadExternalStorage;
        var wanted = new List<string>();
        if (CheckSelfPermission(permission) != Permission.Granted) wanted.Add(permission);
        // Android 13+: без разрешения на уведомления не будет кнопок в шторке
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu
            && CheckSelfPermission("android.permission.POST_NOTIFICATIONS") != Permission.Granted)
            wanted.Add("android.permission.POST_NOTIFICATIONS");
        if (wanted.Count > 0) RequestPermissions(wanted.ToArray(), RequestMedia);
        if (!wanted.Contains(permission)) _ = RescanAsync();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != RequestMedia) return;
        for (int i = 0; i < permissions.Length && i < grantResults.Length; i++)
            if (permissions[i] != "android.permission.POST_NOTIFICATIONS" && grantResults[i] == Permission.Granted)
                _ = RescanAsync();
    }

    private async Task RescanAsync()
    {
        try { await _hub.RescanAsync(); }
        catch (Exception ex) { Files.Log("scan: " + ex.Message); }
        _library.Refresh();
        _settings.Refresh();
    }

    private void PickFolder(bool forQueue)
    {
        _treeForQueue = forQueue;
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission);
        try { StartActivityForResult(intent, RequestTree); }
        catch (Exception ex) { Toast.MakeText(this, Tr.F(Resource.String.no_file_manager, ex.Message), ToastLength.Long)?.Show(); }
    }

    private void PickFile()
    {
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("audio/*");
        intent.PutExtra(Intent.ExtraAllowMultiple, true);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission);
        try { StartActivityForResult(intent, RequestFile); }
        catch (Exception ex) { Toast.MakeText(this, Tr.F(Resource.String.no_file_manager, ex.Message), ToastLength.Long)?.Show(); }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (resultCode != Result.Ok || data is null) return;

        if (requestCode == RequestTree && data.Data is { } tree)
        {
            try { ContentResolver?.TakePersistableUriPermission(tree, ActivityFlags.GrantReadUriPermission); }
            catch (Exception ex) { Files.Log("persist tree: " + ex.Message); }
            _ = AddTreeAsync(tree, _treeForQueue);
        }
        else if (requestCode == RequestFile)
        {
            var uris = new List<Android.Net.Uri>();
            if (data.ClipData is { } clip)
                for (int i = 0; i < clip.ItemCount; i++)
                    if (clip.GetItemAt(i)?.Uri is { } u) uris.Add(u);
            if (uris.Count == 0 && data.Data is { } single) uris.Add(single);
            foreach (var u in uris)
            {
                try { ContentResolver?.TakePersistableUriPermission(u, ActivityFlags.GrantReadUriPermission); }
                catch (Exception) { }
            }
            _ = OpenUrisAsync(uris);
        }
    }

    private async Task AddTreeAsync(Android.Net.Uri tree, bool forQueue)
    {
        int before = _hub.Library.Count;
        try { await _hub.AddTreeAsync(tree); }
        catch (Exception ex) { Files.Log("add tree: " + ex.Message); }
        _library.Refresh();
        _settings.Refresh();
        if (!forQueue) return;

        // «+ Папка» в очереди: треки этой папки (content://…/tree/<id>/document/…) встают в очередь и играют
        string prefix = tree.ToString() + "/document/";
        var found = _hub.SortedTracks.FindAll(t => t.Uri.StartsWith(prefix, StringComparison.Ordinal));
        if (found.Count > 0) await PlayAsync(found, 0);
        else if (_hub.Library.Count == before)
            Toast.MakeText(this, Tr.S(Resource.String.folder_no_music), ToastLength.Short)?.Show();
    }

    private async Task OpenUrisAsync(List<Android.Net.Uri> uris)
    {
        if (uris.Count == 0) return;
        await _hub.OpenUrisAsync(uris);
        if (_queue.Visible) _queue.Refresh();
        OnTrackChanged();
    }

    // ─── жизненный цикл ──────────────────────────────────────────────────────
    private ShakeSensor? _shake;
    private bool _resumed;

    /// <summary>Датчик нужен, только когда эксперимент включён, плеер на экране и играет.</summary>
    private void UpdateShake()
    {
        bool on = _resumed && _hub.Settings.ShakeChews && _hub.IsPlaying && !_hub.Sound.DirectSource;
        if (on && _shake is null)
        {
            _shake = new ShakeSensor(this);
            _shake.Shaken += _hub.Shock;
        }
        _shake?.Listen(on);
    }

    private float _tapX, _tapY;

    /// <summary>Короткое нажатие видит и кассета, что бы ни лежало сверху.</summary>
    public override bool DispatchTouchEvent(MotionEvent? e)
    {
        if (e is { PointerCount: 1 } && _playerOpen && !_queue.Visible && !_sound.Visible && !_settings.Visible && !_folders.Visible && !_themes.Visible)
        {
            if (e.ActionMasked == MotionEventActions.Down) (_tapX, _tapY) = (e.RawX, e.RawY);
            else if (e.ActionMasked == MotionEventActions.Up && e.EventTime - e.DownTime < 400
                && Math.Abs(e.RawX - _tapX) + Math.Abs(e.RawY - _tapY) < ViewConfiguration.Get(this)!.ScaledTouchSlop) _player.TapScrew(e.RawX, e.RawY);
        }
        return base.DispatchTouchEvent(e);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
        _hub.Engine.Background = false;
        UpdateShake();
        OnTrackChanged();
    }

    protected override void OnPause()
    {
        base.OnPause();
        _resumed = false;
        _hub.Engine.Background = true;
        UpdateShake();
        _hub.SaveSession();
    }

    protected override void OnDestroy()
    {
        _ticker.RemoveCallbacksAndMessages(null);
        // Activity пересоздаётся при смене языка: старые подписки не должны трогать старые экраны
        _hub.TrackChanged -= _onTrack;
        _hub.NetworkNeeded -= AskNetwork;
        _hub.StreamFailed -= SayStreamFailed;
        _hub.StateChanged -= _onState;
        _hub.Chewed -= _player.Chew;
        _shake?.Listen(false);
        _hub.LibraryChanged -= _onLibrary;
        _hub.QueueChanged -= _onQueue;
        base.OnDestroy();
    }

    /// <summary>Язык интерфейса: Activity получает ресурсы на выбранном языке.</summary>
    protected override void AttachBaseContext(Context? @base)
        => base.AttachBaseContext(@base is null ? null : Tr.Wrap(@base));

    private void ChangeLanguage(string tag)
    {
        if (tag == Tr.Language) return;
        Tr.SetLanguage(this, tag);
        _hub.Relocalize();
        MediaControl.Relocalize();
        Recreate();
    }

#pragma warning disable CS0672, CS0618
    public override void OnBackPressed()
    {
        if (_player.VolumeOpen) { _player.CloseVolume(); return; }
        if (_folders.Visible) { _folders.Hide(); return; }
        if (_themes.Visible) { _themes.Hide(); return; }
        if (_sound.Visible) { if (!_sound.Back()) _sound.Hide(); return; }
        if (_settings.Visible) { _settings.Hide(); return; }
        if (_queue.Visible) { _queue.Hide(); return; }
        if (_playerOpen)
        {
            if (_player.LyricsShown) { _player.ShowLyrics(false); return; }
            if (_player.CassetteScreen) { _player.ShowCassette(false, animate: true); return; }
            ShowPlayer(false);
            return;
        }
        if (_library.Back()) return;
        // как сворачивание окна: музыка продолжает играть, пока жив процесс
        MoveTaskToBack(true);
    }
#pragma warning restore CS0672, CS0618
}
