using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32;
using Hoditman.Core.Cassette;

namespace Hoditman.PC;

public partial class MainWindow : Window
{
    private enum RepeatMode { Off, All, One }
    private enum LibTab { Tracks, Albums, Artists, Folders, Favorites, Archive, Streams }

    private static readonly string[] AudioExtensions =
    {
        ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".aiff", ".aif", ".wma", ".ape", ".dsf", ".dff"
    };

    private readonly PlayerEngine _engine = new();
    private readonly DispatcherTimer _timer;
    private readonly Random _random = new();

    // библиотека: один объект на путь, общий для библиотеки и очереди
    private readonly Dictionary<string, LibraryTrack> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _libraryFolders = new();
    private List<LibraryTrack> _library = new();
    private List<LibraryTrack> _sortedTracks = new();
    private List<LibraryGroup> _albums = new(), _artists = new(), _folders = new();
    private LibTab _tab = LibTab.Tracks;
    private LibraryGroup? _drill;
    private int _scanGeneration;

    // очередь воспроизведения
    private List<LibraryTrack> _items = new();
    private LibraryTrack? _currentTrack;
    private SoundWindow? _soundWindow;

    private bool _draggingSeek;
    private double _seekValueAtPress;
    private string? _seekLogPath;
    private bool _scanning;
    private bool _loading;
    private (int Index, bool Play, int Direction)? _pendingLoad;
    private bool _queueOpen;
    private bool _playerOpen = true;
    private bool _cassetteScreen;
    private RepeatMode _repeat = RepeatMode.Off;
    private bool _shuffle;
    private int _currentIndex = -1;
    private bool _suppressRestore;

    // громкость: 0…100 на ползунке, в движок идёт квадрат (слух логарифмический)
    private double _volume = 95;
    private bool _muted;
    private bool _volumeOpen;

    /// <summary>Снимки экрана и автотесты: звук всегда выключен, что бы ни было в сессии.</summary>
    public bool ForceSilent { get; set; }

    private readonly TranslateTransform _metaShift = new();
    private readonly string[]? _commandLineFiles;

    public static readonly DependencyProperty AlbumColumnsProperty =
        DependencyProperty.Register(nameof(AlbumColumns), typeof(int), typeof(MainWindow), new PropertyMetadata(2));

    /// <summary>Сколько плиток альбомов в ряд (зависит от ширины окна).</summary>
    public int AlbumColumns
    {
        get => (int)GetValue(AlbumColumnsProperty);
        set => SetValue(AlbumColumnsProperty, value);
    }

    public MainWindow() : this(null) { }

    /// <param name="commandLineFiles">Файлы из командной строки: их играем вместо восстановления сессии.</param>
    public MainWindow(string[]? commandLineFiles)
    {
        _commandLineFiles = commandLineFiles;
        if (commandLineFiles is { Length: > 0 }) _suppressRestore = true;

        InitializeComponent();
        WindowFit.Attach(this);
        WindowMotion.Attach(this, animateOpenClose: false);

        // настройки и положение окна читаем до показа окна, чтобы оно не прыгало из центра
        var early = LoadSession();
        if (early?.Settings is not null) Settings = early.Settings;
        if (early?.AlbumOrders is { } orders) _albumOrders = new Dictionary<string, List<string>>(orders, StringComparer.Ordinal);
        Loc.Set(Settings.Language);
        Loc.Changed += OnLanguageChanged;
        if (early is not null) RestorePlacement(early);

        // обложка и строки метаданных уезжают/приезжают вместе при смене трека
        foreach (var part in MetaParts) part.RenderTransform = _metaShift;
        InitGestures();

        TagCache.Load(Path.Combine(Path.GetDirectoryName(SessionPath) ?? AppContext.BaseDirectory, "tags.json"));
        _engine.Wear.Load(Path.Combine(Path.GetDirectoryName(SessionPath) ?? AppContext.BaseDirectory, "wear.json"));
        StartupTrace.Mark("InitializeComponent");
        if (early?.Sound is { } sound) _engine.Settings = sound;
        _engine.SetOutput(Settings.OutputMode, Settings.OutputDevice);
        LoadEffectData(firstRun: early?.Sound is null);
        StartupTrace.Mark("данные прошивки (Vinyl CSV + модель HFX)");
        _engine.Ended += (_, _) => Dispatcher.InvokeAsync(OnTrackEnded);
        _engine.Wear.ScarsEnabled = Settings.ShakeChews || Settings.ReelTouch;
        CassetteChoice.Maker = Settings.CassetteMaker;
        CassetteChoice.Pinned = CassetteChoice.ByName(Settings.PinnedCassette);
        App.SetAccent(Settings.Accent);
        _engine.RadioChanged += () => Dispatcher.InvokeAsync(OnRadio);
        _engine.Advanced += deck => Dispatcher.InvokeAsync(() => OnAdvanced(deck));
        _engine.SetJoin(Settings.Join, Settings.CrossfadeSeconds);
        LevelBars.Source = () => _engine.Levels;

        // Клик по полосе перемотки. Обычный XAML-обработчик не сработает: Slider сам
        // обрабатывает PreviewMouseLeftButtonDown (переход к точке), поэтому подписываемся
        // с handledEventsToo.
        Seek.ValueChanged += (_, e) =>
        {
            if (!_draggingSeek) return;
            TimeNow.Text = Format(e.NewValue);
            ScrubCassette(e.NewValue);
        };
        Seek.AddHandler(PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(Seek_PreviewMouseDown), handledEventsToo: true);
        Seek.AddHandler(PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler(Seek_PreviewMouseUp), handledEventsToo: true);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _timer.Tick += (_, _) => UpdateTransport();
        _timer.Start();

        SizeChanged += (_, _) => AlbumColumns = ActualWidth < 640 ? 2 : ActualWidth < 960 ? 3 : 4;

        UpdateEffectStatus();
        UpdateCassette(CassetteKind.Chf);
        ApplyVolume();
        ShowLibraryView(animate: false);

        // продолжаем с того места, где остановились (библиотека + очередь + трек + позиция),
        // но если файлы передали в командной строке — играем их
        Loaded += async (_, _) =>
        {
            if (_commandLineFiles is { Length: > 0 })
            {
                EnqueueAndPlay(_commandLineFiles);
                return;
            }
            await RestoreSessionAsync();
        };
    }

    private UIElement[] MetaParts => new UIElement[] { CoverFrame, FormatRow, TrackTitle, TrackArtist, AlbumLine };

    // ─── сохранение прошлой сессии ─────────────────────────────────────────
    private sealed class SessionState
    {
        public string? Folder { get; set; }                     // старый формат: одна папка
        public List<string> LibraryFolders { get; set; } = new();
        public List<string> Queue { get; set; } = new();
        public string? Track { get; set; }
        public double Position { get; set; }
        public string Repeat { get; set; } = "Off";
        public bool Shuffle { get; set; }
        public List<string> Favorites { get; set; } = new();
        public List<Hoditman.Core.Streams.RadioStation> Streams { get; set; } = new();
        public double Volume { get; set; } = 95;
        public bool Muted { get; set; }
        public List<string> ExcludedFolders { get; set; } = new();   // подпапки, убранные из библиотеки
        public Dictionary<string, List<string>> AlbumOrders { get; set; } = new();   // свой порядок в альбомах: ключ → пути
        public PlayerSettings? Settings { get; set; }
        public Hoditman.Core.Sound.SoundSettings? Sound { get; set; }                 // эквалайзер, HFX, Vinyl… — всё окно звука
        public double? WindowLeft { get; set; }                   // положение окна в обычном состоянии
        public double? WindowTop { get; set; }
        public double? WindowWidth { get; set; }
        public double? WindowHeight { get; set; }
        public bool WindowMaximized { get; set; }
    }

    /// <summary>Настройки плеера (окно «Настройки» меняет их и вызывает <see cref="SaveSettings"/>).</summary>
    public PlayerSettings Settings { get; private set; } = new();

    public void SaveSettings()
    {
        _engine.Wear.ScarsEnabled = Settings.ShakeChews || Settings.ReelTouch;
        if (!Settings.ReelTouch) _engine.Chain.Chew.Hold(0);
        var pinned = CassetteChoice.ByName(Settings.PinnedCassette);
        if (CassetteChoice.Maker != Settings.CassetteMaker || CassetteChoice.Pinned != pinned)
        {
            CassetteChoice.Maker = Settings.CassetteMaker;
            CassetteChoice.Pinned = pinned;
            Cassette.Kind = CassetteChoice.Dress(_cassetteKind);
            _engine.ApplySettings();
        }
        _engine.SetOutput(Settings.OutputMode, Settings.OutputDevice);
        _engine.SetJoin(Settings.Join, Settings.CrossfadeSeconds);
        SaveSession();
    }

    /// <summary>Для окна настроек: чем сейчас играем и почему, если пришлось отступить.</summary>
    public string OutputStatus() =>
        _engine.OutputNote is { } note ? _engine.OutputDescription + ". " + note : _engine.OutputDescription;

    /// <summary>
    /// Ставит окно туда, где оно было при закрытии. Если монитор с тех пор отключили
    /// и окно оказалось бы за экраном — оставляем по центру.
    /// </summary>
    private void RestorePlacement(SessionState state)
    {
        if (!Settings.RememberWindow || state.WindowLeft is not double left || state.WindowTop is not double top ||
            state.WindowWidth is not double width || state.WindowHeight is not double height)
            return;
        width = Math.Max(width, MinWidth);
        height = Math.Max(height, MinHeight);
        // заголовок окна (верхние 56 px) должен попадать на видимую часть рабочего стола
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var caption = new Rect(left + 40, top, Math.Max(10, width - 80), 56);
        if (!screen.IntersectsWith(caption) || Rect.Intersect(screen, caption).Width < 80) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        if (state.WindowMaximized) _startMaximized = true;
    }

    private bool _startMaximized;
    private (Rect Bounds, bool Maximized)? _lastPlacement;

    /// <summary>Обычное положение окна (у развёрнутого/свёрнутого — то, куда оно вернётся).</summary>
    private void CapturePlacement()
    {
        if (new System.Windows.Interop.WindowInteropHelper(this).Handle == IntPtr.Zero) return;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (bounds.IsEmpty || bounds.Width < 50 || bounds.Height < 50) return;
        _lastPlacement = (bounds, WindowState == WindowState.Maximized);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        CapturePlacement();      // после закрытия окна его границы уже не прочитать
        base.OnClosing(e);
    }

    /// <summary>Развернуть после показа (если окно закрыли развёрнутым): WindowFit знает монитор только у показанного окна.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_startMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Избранные треки (звёздочка у названия), полные пути; хранятся в session.json.</summary>
    private readonly HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Последняя ошибка сохранения сессии (для автотеста).</summary>
    public static string? SessionError { get; private set; }

    /// <summary>Почему не прочиталась сессия (для диагностики; null — прочиталась).</summary>
    public static string? SessionLoadError { get; private set; }

    private static string? _sessionPath;

    /// <summary>
    /// Файл состояния: %LOCALAPPDATA%\HoditmanPlayer\session.json, а если туда писать нельзя
    /// (например, песочница или права) — рядом с программой.
    /// </summary>
    public static string SessionPath => _sessionPath ??= ResolveSessionPath();

    /// <summary>Подменить файл состояния (автотесты не должны трогать настройки пользователя).</summary>
    public static void OverrideSessionPath(string? path) => _sessionPath = path;

    /// <summary>
    /// Первый запуск под новым именем: настройки, библиотека, теги и счётчики износа прежнего
    /// плеера копируются сюда. Старая папка остаётся как была.
    /// </summary>
    internal static void AdoptOldSettings(string target, string? source = null)
    {
        source ??= Path.Combine(Path.GetDirectoryName(target) ?? "", "WalkmanPlayer");
        if (Directory.Exists(target) || !Directory.Exists(source)) return;
        try
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source, "*.json"))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        }
        catch (Exception) { }          // не вышло — начинаем с чистых настроек
    }

    private static string ResolveSessionPath()
    {
        try
        {
            string local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HoditmanPlayer");
            AdoptOldSettings(local);
            Directory.CreateDirectory(local);
            string probe = Path.Combine(local, ".write-test");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
#if DEBUG
            // отдельный файл, чтобы Debug не перетирал сессию Release
            return Path.Combine(local, "session.debug.json");
#else
            return Path.Combine(local, "session.json");
#endif
        }
        catch (Exception)
        {
            return Path.Combine(AppContext.BaseDirectory, "session.json");
        }
    }

    private static SessionState? LoadSession()
    {
        try
        {
            if (!File.Exists(SessionPath)) { SessionLoadError = "нет файла " + SessionPath; return null; }
            return JsonSerializer.Deserialize<SessionState>(Hoditman.Core.Sound.SoundSettings.Upgrade(File.ReadAllText(SessionPath)));
        }
        catch (Exception ex)
        {
            SessionLoadError = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    private void SaveSession()
    {
        try
        {
            bool hasTrack = _currentIndex >= 0 && !string.IsNullOrEmpty(_engine.CurrentPath);
            var state = new SessionState
            {
                Folder = _libraryFolders.FirstOrDefault(),
                LibraryFolders = _libraryFolders.ToList(),
                Queue = _items.Select(i => i.Path).ToList(),
                Track = hasTrack ? _engine.CurrentPath : null,
                Position = hasTrack ? _engine.PositionSeconds : 0,
                Repeat = _repeat.ToString(),
                Shuffle = _shuffle,
                Favorites = _favorites.ToList(),
                Streams = _streams.ToList(),
                Volume = _volume,
                Muted = _muted,
                ExcludedFolders = _excludedFolders.ToList(),
                AlbumOrders = _albumOrders.ToDictionary(p => p.Key, p => p.Value.ToList()),
                Settings = Settings,
                Sound = _engine.Settings
            };
            if (IsLoaded) CapturePlacement();
            if (_lastPlacement is var (bounds, maximized))
            {
                state.WindowLeft = bounds.Left;
                state.WindowTop = bounds.Top;
                state.WindowWidth = bounds.Width;
                state.WindowHeight = bounds.Height;
                state.WindowMaximized = maximized;
            }
            else if (LoadSession() is { } old)
            {
                // окно ещё не показано — не теряем сохранённое положение
                state.WindowLeft = old.WindowLeft; state.WindowTop = old.WindowTop;
                state.WindowWidth = old.WindowWidth; state.WindowHeight = old.WindowHeight;
                state.WindowMaximized = old.WindowMaximized;
            }
            string? dir = Path.GetDirectoryName(SessionPath);
            if (dir is not null) Directory.CreateDirectory(dir);
            File.WriteAllText(SessionPath, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            SessionError = ex.GetType().Name + ": " + ex.Message;
        }
    }

    /// <summary>Возврат к библиотеке, очереди и последнему треку (встаёт на паузу в сохранённой позиции).</summary>
    public async Task RestoreSessionAsync()
    {
        StartupTrace.Mark("Loaded → восстановление");
        if (_suppressRestore) return;

        var state = LoadSession();
        if (state?.Settings is not null) Settings = state.Settings;
        if (state is null)
        {
            ShowPlayer(false, animate: false);
            AutoplayDemo();     // в Release это ничего не делает — просто пустая библиотека
            UpdateEffectStatus();
            return;
        }

        ApplyRepeatState(Enum.TryParse<RepeatMode>(state.Repeat, true, out var mode) ? mode : RepeatMode.Off);
        ApplyShuffleState(state.Shuffle);
        _streams = state.Streams ?? new();
        _favorites.Clear();
        foreach (var f in state.Favorites ?? new List<string>()) _favorites.Add(Norm(f));
        state.Track = string.IsNullOrEmpty(state.Track) ? null : Norm(state.Track);
        _volume = Math.Clamp(state.Volume, 0, 100);
        _muted = state.Muted;
        VolumeSlider.Value = _volume;
        ApplyVolume();

        _libraryFolders.Clear();
        foreach (var f in state.LibraryFolders ?? new List<string>())
            if (!_libraryFolders.Contains(Norm(f), StringComparer.OrdinalIgnoreCase)) _libraryFolders.Add(Norm(f));
        if (_libraryFolders.Count == 0 && !string.IsNullOrEmpty(state.Folder)) _libraryFolders.Add(Norm(state.Folder!));
        _excludedFolders.Clear();
        foreach (var f in state.ExcludedFolders ?? new List<string>()) _excludedFolders.Add(Norm(f));

        // 1) библиотека
        var folders = _libraryFolders.Where(Directory.Exists).ToList();
        List<LibraryTrack> scanned = new();
        if (folders.Count > 0)
        {
            SetBusy(true, Loc.T("status_restoring"));
            var excluded = _excludedFolders.ToList();
            try { scanned = await Task.Run(() => BuildItems(folders.SelectMany(EnumerateAudio)
                      .Where(p => !IsUnder(p, excluded)).Distinct(StringComparer.OrdinalIgnoreCase))); }
            catch (Exception) { scanned = new List<LibraryTrack>(); }
            finally { SetBusy(false, null); }
        }
        StartupTrace.Mark($"папки просканированы ({scanned.Count} файлов)");
        _library = Canon(scanned);
        RebuildGroups();
        ShowLibraryView(animate: false);

        // 2) очередь: сохранённая, а у старых сессий — вся библиотека
        var queuePaths = (state.Queue is { Count: > 0 } ? state.Queue.Select(Norm).ToList() : _library.Select(t => t.Path).ToList())
            .Where(Playable).ToList();
        if (queuePaths.Count == 0 && !string.IsNullOrEmpty(state.Track) && Playable(state.Track))
            queuePaths.Add(state.Track!);
        foreach (string url in queuePaths.Where(Hoditman.Core.Streams.RadioLink.Is)) StreamTrack(url);
        var missing = queuePaths.Where(p => !_byPath.ContainsKey(p)).ToList();
        if (missing.Count > 0) Canon(await Task.Run(() => BuildItems(missing)));
        _items = queuePaths.Where(_byPath.ContainsKey).Select(p => _byPath[p]).ToList();
        RefreshLibrary();
        UpdateQueueStatus();
        StartTagScan(_library.Concat(_items).Distinct().ToList());
        StartupTrace.Mark("библиотека и очередь показаны");

        if (_items.Count == 0)
        {
            ShowPlayer(false, animate: false);
            AutoplayDemo();
            UpdateEffectStatus();
            return;
        }

        // «Продолжать с того же места» выключено: очередь остаётся, но начинаем с её начала
        bool resume = Settings.ResumePosition;
        int index = resume ? _items.FindIndex(i => string.Equals(i.Path, state.Track, StringComparison.OrdinalIgnoreCase)) : -1;
        Library.SelectedIndex = index >= 0 ? index : 0;

        if (!await LoadSelectedAsync(play: false)) return;
        StartupTrace.Mark("трек загружен");
        StartupTrace.Flush();
        ShowPlayer(resume || Settings.AutoPlay, animate: false);

        if (resume && index >= 0 && state.Position > 1 && _engine.Duration > 0)
        {
            _engine.SetPositionWhilePaused(state.Position);
            Seek.Value = Math.Clamp(_engine.PositionSeconds, 0, _engine.Duration);
            TimeNow.Text = Format(_engine.PositionSeconds);
        }
        if (Settings.AutoPlay && !_engine.IsPlaying && (_engine.Radio is null || Settings.Network)) Play_Click(this, new RoutedEventArgs());
        UpdateEffectStatus();
    }

    // ─── данные из прошивки ────────────────────────────────────────────────
    private void LoadEffectData(bool firstRun)
    {
        try
        {
            using var csv = AppAssets.Open("assets/data/vinyl_types.csv");
            if (csv is not null)
            {
                using var reader = new StreamReader(csv);
                _engine.Chain.Vinyl.LoadCsv(reader);
            }
        }
        catch (Exception ex) { StatusLine.Text = "vinyl: " + ex.Message; }

        try
        {
            var bin = AppAssets.ReadAll("assets/data/hfx_net.bin");
            if (bin is not null)
            {
                _engine.Chain.Hfx.LoadModel(bin,
                    AppAssets.ReadAll("assets/data/hfx_net.cfg") ?? new byte[20]);
                _engine.Chain.Hfx.SetMode(Hoditman.Core.Sound.HfxProcessor.Mode.NetModel);
            }
        }
        catch (Exception ex) { StatusLine.Text = "hfx: " + ex.Message; }

        try
        {
            var rxt = AppAssets.ReadAll("assets/data/rxt_rooms.bin");
            if (rxt is not null) _engine.Chain.Rxt.Load(rxt);
        }
        catch (Exception ex) { StatusLine.Text = "rxt: " + ex.Message; }

        // при первом запуске — HFX включён, как на Hoditman; дальше — то, что выбрал пользователь
        if (firstRun) _engine.Settings.HfxEnabled = true;
        _engine.Settings.ApplyTo(_engine.Chain);
    }

    // ─── треки: создание, единый объект на путь, теги, обложки ─────────────
    /// <summary>Готовит треки (читает заголовки файлов) — можно звать в фоне.</summary>
    private static List<LibraryTrack> BuildItems(IEnumerable<string> paths)
    {
        var fresh = new List<LibraryTrack>();
        foreach (var path in paths)
        {
            if (Array.IndexOf(AudioExtensions, Path.GetExtension(path).ToLowerInvariant()) < 0) continue;
            string label;
            try
            {
                label = new Hoditman.Core.Library.TrackInfo { Path = path }.Decision.Kind.ToString().ToUpperInvariant();
            }
            catch (Exception)
            {
                label = "UNKNOWN";
            }
            var track = new LibraryTrack { Path = Norm(path), Kind = label };
            if (TagCache.TryGet(path) is { } tags) track.SetTags(tags.Title, tags.Artist, tags.Album, tags.Number);
            fresh.Add(track);
            if (fresh.Count >= 20000) break;
        }
        return fresh;
    }

    /// <summary>Единый вид пути: «D:/a/b\c.flac» и «D:\a\b\c.flac» — один и тот же трек.</summary>
    private static string Norm(string path)
    {
        if (Hoditman.Core.Streams.RadioLink.Is(path)) return path;
        try { return Path.GetFullPath(path); }
        catch (Exception) { return path; }
    }

    /// <summary>Заменяет свежесозданные треки уже известными объектами (UI-поток).</summary>
    private List<LibraryTrack> Canon(IEnumerable<LibraryTrack> tracks)
    {
        var result = new List<LibraryTrack>();
        foreach (var t in tracks)
        {
            if (_byPath.TryGetValue(t.Path, out var known)) result.Add(known);
            else { _byPath[t.Path] = t; result.Add(t); }
        }
        return result;
    }

    /// <summary>
    /// Теги в фоне: из кэша мгновенно, остальные — ffprobe в 4 потока. По окончании
    /// пересобираем альбомы/исполнителей и подтягиваем обложки.
    /// </summary>
    private void StartTagScan(List<LibraryTrack> tracks)
    {
        int generation = Interlocked.Increment(ref _scanGeneration);
        var todo = tracks.Where(t => !t.HasTags || t.Number < 0).ToList();
        if (todo.Count == 0) { RebuildGroups(); RefreshLibraryView(); StartCoverScan(generation); return; }

        int done = 0;
        LibraryScanStatus.Text = Loc.F("reading_tags", 0, todo.Count);
        Task.Run(() =>
        {
            Parallel.ForEach(todo, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (t, loop) =>
            {
                if (generation != _scanGeneration) { loop.Stop(); return; }
                var tags = TagCache.Read(t.Path);
                t.SetTags(tags.Title, tags.Artist, tags.Album, Math.Max(0, tags.Number));
                int n = Interlocked.Increment(ref done);
                if (n % 25 == 0)
                    Dispatcher.BeginInvoke(() => LibraryScanStatus.Text = Loc.F("reading_tags", n, todo.Count));
            });
            TagCache.Save();
        }).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (generation != _scanGeneration) return;
            LibraryScanStatus.Text = "";
            RebuildGroups();
            RefreshLibraryView();
            StartCoverScan(generation);
        }));
    }

    /// <summary>Обложки альбомов в фоне: картинка из папки или из файла; трекам — обложка их альбома.</summary>
    private void StartCoverScan(int generation)
    {
        var albums = _albums.ToList();
        Task.Run(() =>
        {
            foreach (var album in albums)
            {
                if (generation != _scanGeneration) return;
                var cover = album.Tracks.FirstOrDefault(t => t.Cover is not null)?.Cover
                            ?? CoverCache.Thumbnail(album.Tracks[0].Path);
                album.Cover = cover;
                foreach (var t in album.Tracks) if (t.Cover is null) t.Cover = cover;
            }
        }).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            foreach (var g in _artists.Concat(_folders))
                g.Cover ??= g.Tracks.FirstOrDefault(t => t.Cover is not null)?.Cover;
        }));
    }

    private void RebuildGroups()
    {
        _sortedTracks = _library.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        _albums = LibraryGrouping.Albums(_library, _albumOrders);
        _artists = LibraryGrouping.Artists(_library);
        _folders = LibraryGrouping.Folders(_library);
        foreach (var g in _albums.Concat(_artists).Concat(_folders))
            g.Cover = g.Tracks.FirstOrDefault(t => t.Cover is not null)?.Cover;

        // вложенный список пересобран — найдём ту же группу заново
        if (_drill is not null)
        {
            var pool = _drill.Kind switch { GroupKind.Album => _albums, GroupKind.Artist => _artists, _ => _folders };
            _drill = pool.FirstOrDefault(g => g.Title == _drill.Title && g.Key == _drill.Key) ?? _drill;
        }
    }

    // ─── библиотека: вкладки и списки ──────────────────────────────────────
    /// <summary>Вкладки на длинных языках не влезают: колесо мыши листает их вбок.</summary>
    private void Tabs_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.ScrollableWidth <= 0) return;
        sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta / 3.0);
        e.Handled = true;
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        (sender as FrameworkElement)?.BringIntoView();
        if (LibraryList is null) return;     // ещё идёт InitializeComponent
        _tab = sender == TabAlbums ? LibTab.Albums
             : sender == TabArtists ? LibTab.Artists
             : sender == TabFolders ? LibTab.Folders
             : sender == TabFavorites ? LibTab.Favorites
             : sender == TabArchive ? LibTab.Archive
             : sender == TabStreams ? LibTab.Streams
             : LibTab.Tracks;
        _drill = null;
        ShowLibraryView();
    }

    private List<LibraryTrack> FavoriteTracks()
    {
        var known = _favorites.Where(Playable).ToList();
        foreach (string url in known.Where(Hoditman.Core.Streams.RadioLink.Is)) StreamTrack(url);
        var missing = known.Where(p => !_byPath.ContainsKey(p)).ToList();
        if (missing.Count > 0) Canon(BuildItems(missing));
        return known.Where(_byPath.ContainsKey).Select(p => _byPath[p])
            .OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private void RefreshLibraryView()
    {
        if (_albumDrag is { Active: true }) return;      // строку держат: список обновится, когда её отпустят
        ShowLibraryView(animate: false);
    }

    /// <param name="slide">0 — проявление снизу, +1 — вглубь (справа), −1 — назад (слева).</param>
    private void ShowLibraryView(bool animate = true, int slide = 0)
    {
        DrillHeader.Visibility = _drill is null ? Visibility.Collapsed : Visibility.Visible;
        AddStreamButton.Visibility = InStreams ? Visibility.Visible : Visibility.Collapsed;
        ShowPlaces();
        bool grid = _drill is null && _tab == LibTab.Albums;
        AlbumGrid.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
        LibraryList.Visibility = grid ? Visibility.Collapsed : Visibility.Visible;

        IList source;
        if (_drill is not null)
        {
            DrillTitle.Text = _drill.Title;
            DrillSubtitle.Text = _drill.Kind == GroupKind.Album
                ? $"{_drill.Subtitle} · {Words.Tracks(_drill.Tracks.Count)}"
                : _drill.Subtitle;
            source = _drill.Tracks;
        }
        else
        {
            source = _tab switch
            {
                LibTab.Albums => _albums,
                LibTab.Artists => _artists,
                LibTab.Folders => _folders,
                LibTab.Favorites => FavoriteTracks(),
                LibTab.Archive => _archived.Select(a => a.Track).ToList(),
                LibTab.Streams => _streams.Select(s => StreamTrack(s.Url)).ToList(),
                _ => _sortedTracks
            };
        }

        string query = _searchQuery;
        bool searching = query.Length > 0;
        if (searching) source = FilterLibrary(source, query);

        if (grid) { AlbumGrid.ItemsSource = null; AlbumGrid.ItemsSource = source; }
        else { LibraryList.ItemsSource = null; LibraryList.ItemsSource = source; }

        bool empty = source.Count == 0;
        LibraryEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        bool noLibrary = _library.Count == 0;
        if (InStreams && !searching)
        {
            LibraryEmptyText.Text = Loc.T("streams_empty");
            LibraryEmptyHint.Text = Loc.T("streams_empty_hint");
            LibraryEmptyButton.Visibility = Visibility.Collapsed;
        }
        else if (searching && !noLibrary)
        {
            LibraryEmptyText.Text = Loc.T("nothing_found");
            LibraryEmptyHint.Text = Loc.F("search_empty_hint", query);
            LibraryEmptyButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            bool own = _tab is LibTab.Favorites or LibTab.Archive && !noLibrary;
            LibraryEmptyText.Text = !own ? Loc.T("library_empty") : _tab == LibTab.Archive ? Loc.T("archive_empty") : Loc.T("no_favorites");
            LibraryEmptyHint.Text = !own ? Loc.T("library_empty_hint_win") : _tab == LibTab.Archive ? Loc.T("archive_empty_hint_win") : Loc.T("favorites_hint_win");
            LibraryEmptyButton.Visibility = own ? Visibility.Collapsed : Visibility.Visible;
        }

        if (!animate) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        LibraryContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        LibraryContentShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(slide * 40, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
        LibraryContentShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(slide == 0 ? 14 : 0, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
    }

    // ─── библиотека: поиск ─────────────────────────────────────────────────
    private string _searchQuery = "";
    private DispatcherTimer? _searchTimer;

    /// <summary>
    /// Фильтр текущего списка: все слова запроса (без учёта регистра и ё/е) должны найтись
    /// в названии, исполнителе, альбоме или имени файла трека; у групп — в названии/подписи
    /// или в любом из их треков.
    /// </summary>
    private static IList FilterLibrary(IList source, string query)
    {
        var words = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Match(string hay) => words.All(w => hay.Contains(w, StringComparison.Ordinal));
        static string TrackText(LibraryTrack t) => Normalize($"{t.Title} {t.Artist} {t.Album} {t.FileTitle}");
        return source switch
        {
            IEnumerable<LibraryTrack> tracks => tracks.Where(t => Match(TrackText(t))).ToList(),
            IEnumerable<LibraryGroup> groups => groups.Where(g =>
                Match(Normalize($"{g.Title} {g.Subtitle}")) || g.Tracks.Any(t => Match(TrackText(t)))).ToList(),
            _ => source
        };
    }

    private static string Normalize(string s) => s.ToLowerInvariant().Replace('ё', 'е');

    private void SearchOpen_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void OpenSearch()
    {
        LibraryTitle.Visibility = Visibility.Collapsed;
        SearchButton.Visibility = Visibility.Collapsed;
        SearchBar.Visibility = Visibility.Visible;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void CloseSearch()
    {
        SearchBox.Text = "";
        _searchTimer?.Stop();
        SearchBar.Visibility = Visibility.Collapsed;
        LibraryTitle.Visibility = Visibility.Visible;
        SearchButton.Visibility = Visibility.Visible;
        if (_searchQuery.Length > 0) { _searchQuery = ""; ShowLibraryView(animate: false); }
    }

    private void SearchClose_Click(object sender, RoutedEventArgs e) => CloseSearch();

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseSearch(); e.Handled = true; }
        else if (e.Key == Key.Enter)
        {
            // Enter — сыграть найденные треки с первого
            ApplySearch();
            if (LibraryList.Visibility == Visibility.Visible && LibraryList.ItemsSource is IList<LibraryTrack> { Count: > 0 } found)
                _ = PlayFromListAsync(found, 0);
            e.Handled = true;
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchTimer ??= CreateSearchTimer();
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private DispatcherTimer CreateSearchTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        t.Tick += (_, _) => { t.Stop(); ApplySearch(); };
        return t;
    }

    private void ApplySearch()
    {
        _searchTimer?.Stop();
        string q = SearchBox.Text.Trim();
        if (q == _searchQuery) return;
        _searchQuery = q;
        ShowLibraryView(animate: false);
    }

    /// <summary>Автотест: открыть поиск с запросом (для снимка экрана).</summary>
    public void SearchForTest(string query)
    {
        OpenSearch();
        SearchBox.Text = query;
        ApplySearch();
    }

    private void LibraryList_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list || e.OriginalSource is not DependencyObject source) return;
        ListBoxItem? container;
        try { container = ItemsControl.ContainerFromElement(list, source) as ListBoxItem; }
        catch (Exception) { return; }
        if (container is null) return;

        switch (container.DataContext)
        {
            case LibraryGroup group:
                _drill = group;
                ShowLibraryView(slide: 1);
                break;
            case LibraryTrack track when list.ItemsSource is IList<LibraryTrack> tracks:
                _ = PlayFromListAsync(tracks, tracks.IndexOf(track));
                break;
        }
    }

    // ─── библиотека: удаление папок ────────────────────────────────────────
    private readonly List<string> _excludedFolders = new();

    /// <summary>Путь (файл или папка) лежит в одной из папок списка или совпадает с ней.</summary>
    private static bool IsUnder(string path, IEnumerable<string> folders)
    {
        foreach (var f in folders)
        {
            string root = f.TrimEnd('\\', '/');
            if (path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Правая кнопка по папке: убрать её из библиотеки или очистить библиотеку целиком.</summary>
    private List<(LibraryTrack Track, Hoditman.Core.Sound.TrackWear.Entry Entry)> _archived = new();

    /// <summary>Треки с историей плёнки; трек ищется в библиотеке по тому же ключу, что у износа.</summary>
    private List<(LibraryTrack, Hoditman.Core.Sound.TrackWear.Entry)> Archived()
    {
        var byKey = new Dictionary<string, LibraryTrack>(StringComparer.Ordinal);
        foreach (var t in _sortedTracks.Concat(_items))          // и треки, открытые мимо библиотеки
        {
            byKey.TryAdd(Hoditman.Core.Sound.TrackWear.KeyOf(t.Artist, t.HasTags ? t.Title : "", t.Path), t);
            byKey.TryAdd(Hoditman.Core.Sound.TrackWear.KeyOf(t.Artist, t.Title, t.Path), t);      // теги ещё не прочитаны: название — из имени файла
            byKey.TryAdd(Hoditman.Core.Sound.TrackWear.KeyOf("", "", t.Path), t);
        }
        return _engine.Wear.Archive().Where(e => byKey.ContainsKey(e.Key)).Select(e => (byKey[e.Key], e)).ToList();
    }

    /// <summary>Правая кнопка по треку в архиве: что на нынешней кассете, вернуть старую, удалить из архива.</summary>
    private void ArchiveMenu(ListBoxItem container, LibraryTrack track)
    {
        int at = _archived.FindIndex(a => a.Track == track);
        if (at < 0) return;
        var e = _archived[at].Entry;
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = Loc.F("archive_now", e.Plays, e.Tears, e.Splices), IsEnabled = false });
        for (int i = 0; i < e.Old.Count; i++)
        {
            int index = i;
            var tape = e.Old[i];
            var item = new MenuItem { Header = Loc.F("archive_restore", tape.Retired.ToString("d"), tape.Plays, tape.Tears) };
            item.Click += (_, _) => { _engine.Wear.Restore(e.Key, index); _engine.ApplySettings(); RefreshLibraryView(); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var forget = new MenuItem { Header = Loc.T("archive_forget") };
        forget.Click += (_, _) => { _engine.Wear.Forget(e.Key); _engine.ApplySettings(); RefreshLibraryView(); };
        menu.Items.Add(forget);
        menu.PlacementTarget = container;
        menu.IsOpen = true;
    }

    private void LibraryList_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list || e.OriginalSource is not DependencyObject source) return;
        ListBoxItem? container;
        try { container = ItemsControl.ContainerFromElement(list, source) as ListBoxItem; }
        catch (Exception) { return; }
        if (_tab == LibTab.Archive && _drill is null && container?.DataContext is LibraryTrack archived)
        {
            ArchiveMenu(container, archived);
            e.Handled = true;
            return;
        }
        if (InStreams && container?.DataContext is LibraryTrack stream)
        {
            StreamMenu(container, stream);
            e.Handled = true;
            return;
        }
        if (container?.DataContext is not LibraryGroup { Kind: GroupKind.Folder, Tracks.Count: > 0 } group) return;

        string folder = group.Tracks[0].Folder;
        var menu = new ContextMenu();
        var remove = new MenuItem { Header = Loc.F("remove_from_library", group.Title) };
        remove.Click += (_, _) => RemoveFolderFromLibrary(folder);
        var clear = new MenuItem { Header = Loc.T("clear_library") };
        clear.Click += (_, _) => ClearLibrary();
        menu.Items.Add(remove);
        menu.Items.Add(clear);
        menu.Items.Add(new MenuItem { Header = Loc.T("files_not_deleted_disk"), IsEnabled = false });
        menu.PlacementTarget = container;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>
    /// Убирает папку (со всеми подпапками) из библиотеки. Если это корневая папка библиотеки —
    /// она больше не сканируется; если подпапка — запоминаем её в исключениях, чтобы
    /// пересканирование корня не вернуло её обратно. Очередь и файлы на диске не трогаем.
    /// </summary>
    private void RemoveFolderFromLibrary(string folder)
    {
        folder = Norm(folder);
        var scope = new[] { folder };
        _library.RemoveAll(t => IsUnder(t.Folder, scope));
        _libraryFolders.RemoveAll(r => IsUnder(r, scope));
        if (IsUnder(folder, _libraryFolders) && !_excludedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            _excludedFolders.Add(folder);
        _excludedFolders.RemoveAll(x => !IsUnder(x, _libraryFolders));   // исключения без корня не нужны
        if (_drill is not null && _drill.Tracks.All(t => IsUnder(t.Folder, scope))) _drill = null;
        RebuildGroups();
        ShowLibraryView();
        SaveSession();
    }

    private void ClearLibrary()
    {
        _library.Clear();
        _libraryFolders.Clear();
        _excludedFolders.Clear();
        _drill = null;
        RebuildGroups();
        ShowLibraryView();
        SaveSession();
    }

    private void DrillBack_Click(object sender, RoutedEventArgs e)
    {
        _drill = null;
        ShowLibraryView(slide: -1);
    }

    private void DrillPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_drill is { Tracks.Count: > 0 }) _ = PlayFromListAsync(_drill.Tracks, 0);
    }

    /// <summary>
    /// Клик по треку в библиотеке: очередью становится текущий список, трек играет, а библиотека
    /// остаётся на экране — плеер открывается мини-плеером внизу.
    /// </summary>
    private async Task PlayFromListAsync(IList<LibraryTrack> tracks, int index)
    {
        if (index < 0 || index >= tracks.Count) return;
        _items = tracks.ToList();
        RefreshLibrary();
        UpdateQueueStatus();
        Library.SelectedIndex = index;
        await LoadSelectedAsync(play: true);
    }

    private async void AddLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Loc.T("pick_library_folder") };
        if (dialog.ShowDialog() != true) return;
        await AddLibraryFolderAsync(dialog.FolderName);
    }

    private async Task AddLibraryFolderAsync(string folder)
    {
        if (_scanning) return;
        folder = Norm(folder);
        if (!_libraryFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) _libraryFolders.Add(folder);
        _excludedFolders.RemoveAll(x => IsUnder(x, new[] { folder }));     // добавили заново — снова целиком
        var excluded = _excludedFolders.ToList();
        SetBusy(true, Loc.T("scanning_folder"));
        LibraryScanStatus.Text = Loc.T("scanning_folder");
        try
        {
            var fresh = Canon(await Task.Run(() => BuildItems(EnumerateAudio(folder).Where(p => !IsUnder(p, excluded)))));
            var known = new HashSet<LibraryTrack>(_library);
            _library.AddRange(fresh.Where(t => known.Add(t)));
            LibraryScanStatus.Text = "";
            RebuildGroups();
            ShowLibraryView();
            StartTagScan(fresh);
            SaveSession();
        }
        catch (Exception ex)
        {
            LibraryScanStatus.Text = Loc.F("status_scan_error", ex.Message);
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    // ─── свой порядок: перетаскивание строк ────────────────────────────────
    private Dictionary<string, List<string>> _albumOrders = new(StringComparer.Ordinal);
    private List<LibraryTrack> _placed = new();
    private RowDrag _albumDrag = null!, _queueDrag = null!;

    private void InitRowDrag()
    {
        _albumDrag = new RowDrag(LibraryList, Root, () => _drill is { Kind: GroupKind.Album } && _searchQuery.Length == 0, MoveInAlbum);
        _queueDrag = new RowDrag(Library, Root, () => !_loading && _items.Count > 1, MoveInQueue);
    }

    /// <summary>Номера треков видны только в открытом альбоме.</summary>
    private void ShowPlaces()
    {
        foreach (var t in _placed) t.Place = "";
        _archived = new();
        if (_drill is null && _tab == LibTab.Archive)
        {
            // архив: вместо номера — что было с плёнкой
            _archived = Archived();
            _placed = _archived.Select(a => a.Track).ToList();
            foreach (var (track, e) in _archived) track.Place = Loc.F("archive_line", e.Plays, e.AllTears, e.Changes);
            OrderResetButton.Visibility = Visibility.Collapsed;
            return;
        }
        _placed = _drill is { Kind: GroupKind.Album } album ? album.Tracks.ToList() : new List<LibraryTrack>();
        bool discs = _placed.Any(t => t.Number >= 2000);
        foreach (var t in _placed) t.Place = Hoditman.Core.Library.AlbumOrder.Label(t.Number, discs);
        OrderResetButton.Visibility = _drill is not null && _albumOrders.ContainsKey(_drill.Key) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MoveInAlbum(int from, int to)
    {
        if (_drill is not { Kind: GroupKind.Album } album) return;
        if (from != to)
        {
            // порядок — по списку, который был на экране: библиотека могла пересобраться, пока строку держали
            int none = -1;
            var order = LibraryList.Items.Cast<LibraryTrack>().Select(t => t.Path).ToList();
            Hoditman.Core.Library.AlbumOrder.Move(order, from, to, ref none);
            _albumOrders[album.Key] = order;
            var sorted = LibraryGrouping.SortAlbum(album.Tracks.ToList(), order);
            album.Tracks.Clear();
            album.Tracks.AddRange(sorted);
            SaveSession();
        }
        KeepScroll(LibraryList, RefreshLibraryView);
    }

    private void OrderReset_Click(object sender, RoutedEventArgs e)
    {
        if (_drill is null || !_albumOrders.Remove(_drill.Key)) return;
        var sorted = LibraryGrouping.SortAlbum(_drill.Tracks.ToList(), null);
        _drill.Tracks.Clear();
        _drill.Tracks.AddRange(sorted);
        RefreshLibraryView();
        SaveSession();
    }

    private void MoveInQueue(int from, int to)
    {
        if (from == to) return;
        var items = _items.ToList();
        Hoditman.Core.Library.AlbumOrder.Move(items, from, to, ref _currentIndex);
        _items = items;
        KeepScroll(Library, RefreshLibrary);
        Library.SelectedIndex = _currentIndex;
        UpdateQueuePosition();
        SaveSession();
    }

    /// <summary>Список перечитали — он остаётся на том же месте, а не прыгает в начало.</summary>
    private static void KeepScroll(ListBox list, Action refresh)
    {
        var viewer = RowDrag.Find(list);
        double at = viewer?.VerticalOffset ?? 0;
        refresh();
        list.UpdateLayout();
        viewer?.ScrollToVerticalOffset(at);
    }

    // ─── очередь ───────────────────────────────────────────────────────────
    private void AddToQueue(List<LibraryTrack> fresh)
    {
        if (fresh.Count > 0) _items = _items.Concat(fresh).ToList();
        RefreshLibrary();
        if (Library.SelectedIndex < 0 && _items.Count > 0) Library.SelectedIndex = 0;
        UpdateQueueStatus();
        StartTagScan(fresh);
    }

    private void AddFiles(IEnumerable<string> paths) => AddToQueue(Canon(BuildItems(paths)));

    /// <summary>Список аудиофайлов в папке (рекурсивно) — можно звать в фоне.</summary>
    private static List<string> EnumerateAudio(string folder)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
        };
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.*", options))
        {
            if (Array.IndexOf(AudioExtensions, Path.GetExtension(file).ToLowerInvariant()) >= 0) found.Add(file);
            if (found.Count >= 20000) break;
        }
        return found;
    }

    /// <summary>Демо-трек из комплекта. Есть только в Debug-сборке (в Release его нет).</summary>
    public void AutoplayDemo()
    {
#if DEBUG
        string demo = Path.Combine(AppContext.BaseDirectory, "assets", "demo.wav");
        if (!File.Exists(demo)) return;
        EnqueueAndPlay(new[] { demo });
#endif
    }

    /// <summary>Открыть файлы, переданные в командной строке (или перетащенные на exe).</summary>
    public void EnqueueAndPlay(IEnumerable<string> files)
    {
        _suppressRestore = true;
        int before = _items.Count;
        AddFiles(files);
        if (_items.Count > before) Library.SelectedIndex = before;
        if (_items.Count > 0)
        {
            ShowPlayer(true);
            PlaySelected();
        }
    }

    /// <summary>
    /// Открыть перетащенные файлы и/или папки: папка добавляется в библиотеку и разворачивается
    /// в очередь, первый файл сразу играет.
    /// </summary>
    public void OpenFiles(IEnumerable<string> paths)
    {
        var files = new List<string>();
        var folders = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                folders.Add(path);
                files.AddRange(EnumerateAudio(path));
            }
            else if (File.Exists(path) && LooksLikeAudio(path))
            {
                files.Add(path);
            }
        }

        if (files.Count == 0) return;
        EnqueueAndPlay(files);
        foreach (var folder in folders)
        {
            if (!_libraryFolders.Contains(Norm(folder), StringComparer.OrdinalIgnoreCase)) _libraryFolders.Add(Norm(folder));
            _excludedFolders.RemoveAll(x => IsUnder(x, new[] { Norm(folder) }));
            var known = new HashSet<LibraryTrack>(_library);
            _library.AddRange(Canon(BuildItems(EnumerateAudio(folder))).Where(t => known.Add(t)));
        }
        if (folders.Count > 0) { RebuildGroups(); RefreshLibraryView(); }
        SaveSession();
    }

    public static bool LooksLikeAudio(string path)
        => Array.IndexOf(AudioExtensions, Path.GetExtension(path).ToLowerInvariant()) >= 0;

    private void RefreshLibrary()
    {
        Library.ItemsSource = null;
        Library.ItemsSource = _items;
    }

    /// <summary>
    /// Язык сменился: XAML-тексты обновились сами (привязки {local:Tr}), а строки, собранные
    /// в коде (подписи групп, пустая библиотека, счётчик очереди, строка формата), пересобираем.
    /// </summary>
    private void OnLanguageChanged()
    {
        RebuildGroups();
        ShowLibraryView(animate: false);
        UpdateQueueStatus();
        Window_StateChanged(null, EventArgs.Empty);
        if (_engine.CurrentPath.Length == 0) TrackTitle.Text = Loc.T("nothing_playing");
        else if (FormatLine.Text.Length > 0) FormatLine.Text = _engine.Format.Label;
    }

    private void UpdateQueueStatus()
        => QueueStatus.Text = _items.Count == 0 ? Loc.T("queue_empty") : Words.Tracks(_items.Count);

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = Loc.T("audio_files") + "|*.mp3;*.flac;*.wav;*.m4a;*.aac;*.ogg;*.opus;*.aiff;*.aif;*.wma;*.ape;*.dsf;*.dff|" + Loc.T("all_files") + "|*.*"
        };
        if (dialog.ShowDialog() != true) return;
        AddFiles(dialog.FileNames);
        ShowQueue(true);
    }

    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Loc.T("pick_folder") };
        if (dialog.ShowDialog() != true) return;

        if (_scanning) return;
        string folder = dialog.FolderName;
        SetBusy(true, Loc.T("scanning_folder"));
        try
        {
            var items = await Task.Run(() => BuildItems(EnumerateAudio(folder)));
            AddToQueue(Canon(items));
            SaveSession();
            SetBusy(false, items.Count == 0 ? Loc.T("folder_no_audio") : null);
        }
        catch (Exception ex)
        {
            SetBusy(false, Loc.F("status_scan_error", ex.Message));
        }
    }

    /// <summary>Очистить очередь: остановить звук, вернуться в библиотеку.</summary>
    private void ClearQueue_Click(object sender, RoutedEventArgs e)
    {
        _engine.Stop();
        _items = new List<LibraryTrack>();
        _currentIndex = -1;
        if (_currentTrack is not null) _currentTrack.IsCurrent = false;
        _currentTrack = null;
        RefreshLibrary();
        UpdateQueueStatus();

        TrackTitle.Text = Loc.T("nothing_playing");
        TrackArtist.Text = AlbumLine.Text = FormatLine.Text = QueuePosition.Text = "";
        HrBadge.Visibility = Visibility.Collapsed;
        SetCover(null);
        TimeNow.Text = TimeTotal.Text = "00:00";
        Seek.Value = 0;
        SetPlayGlyphs(false);
        Cassette.SetPlayState(PlayState.Paused);

        ShowQueue(false);
        ShowPlayer(false);
        SaveSession();
    }

    /// <summary>Фоновая работа (сканирование папок). Курсор не трогаем: плеер остаётся живым.</summary>
    private void SetBusy(bool busy, string? status)
    {
        _scanning = busy;
        if (status is not null) StatusLine.Text = status;
    }

    // ─── перетаскивание файлов на окно ─────────────────────────────────────
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private void Window_Drop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
        OpenFiles(paths);
    }

    // ─── окно без системного заголовка ─────────────────────────────────────
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Значок «развернуть»/«восстановить». Размер развёрнутого окна задаёт WindowFit
    /// (рабочая область монитора — панель задач остаётся видна).
    /// </summary>
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        Frame.BorderThickness = new Thickness(max ? 0 : 1);
        MaximizeGlyph.Data = Geometry.Parse(max
            ? "M2.5,0.5 H10.5 V8.5 M0.5,2.5 H8.5 V10.5 H0.5 Z"
            : "M0.5,0.5 H10.5 V10.5 H0.5 Z");
        MaximizeButton.ToolTip = Loc.T(max ? "restore" : "maximize");
    }

    // ─── плеер поверх библиотеки ───────────────────────────────────────────
    private void Collapse_Click(object sender, RoutedEventArgs e) => ShowPlayer(false);

    private void MiniPlayer_Click(object sender, MouseButtonEventArgs e) => ShowPlayer(true);

    /// <summary>Плеер выезжает снизу; библиотека под ним чуть отъезжает вглубь и темнеет.</summary>
    private void ShowPlayer(bool open, bool animate = true)
    {
        _playerOpen = open;
        double height = Math.Max(Root.ActualHeight, 700);
        if (open) PlayerLayer.Visibility = Visibility.Visible;
        UpdateMiniPlayer();
        if (animate) TrackFlight();

        if (!animate)
        {
            PlayerSlide.BeginAnimation(TranslateTransform.YProperty, null);
            LibraryScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            LibraryScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            LibraryLayer.BeginAnimation(OpacityProperty, null);
            PlayerSlide.Y = open ? 0 : height;
            LibraryScale.ScaleX = LibraryScale.ScaleY = open ? 0.94 : 1;
            LibraryLayer.Opacity = open ? 0.4 : 1;
            if (!open) PlayerLayer.Visibility = Visibility.Collapsed;
            UpdateFlight();
            return;
        }

        var duration = TimeSpan.FromMilliseconds(open ? 380 : 300);
        IEasingFunction ease = open
            ? new QuinticEase { EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseIn };
        var slide = new DoubleAnimation { To = open ? 0 : height, Duration = duration, EasingFunction = ease };
        slide.Completed += (_, _) =>
        {
            if (!_playerOpen) PlayerLayer.Visibility = Visibility.Collapsed;
            UpdateFlight();
        };
        PlayerSlide.BeginAnimation(TranslateTransform.YProperty, slide);

        var scale = new DoubleAnimation { To = open ? 0.94 : 1, Duration = duration, EasingFunction = ease };
        LibraryScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        LibraryScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        LibraryLayer.BeginAnimation(OpacityProperty, new DoubleAnimation { To = open ? 0.4 : 1, Duration = duration });
    }

    private void UpdateMiniPlayer()
    {
        bool has = _currentIndex >= 0 && _items.Count > 0;
        MiniPlayer.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (!has) return;
        MiniTitle.Text = TrackTitle.Text;
        MiniArtist.Text = TrackArtist.Text;
        MiniCover.Background = CoverImage.Source is { } src ? new ImageBrush(src) { Stretch = Stretch.UniformToFill } : null;
    }

    // ─── воспроизведение ───────────────────────────────────────────────────
    private void Library_DoubleClick(object sender, MouseButtonEventArgs e) => PlaySelected();

    private async void PlaySelected() => await LoadSelectedAsync(play: true);

    /// <summary>
    /// Загружает выбранный трек. play = false — только показать (восстановление сессии).
    /// direction: +1 «вперёд», −1 «назад», 0 — просто сменить (обложка уезжает в ту же сторону).
    /// Пока трек грузится, новые нажатия не теряются: запоминаем последнее и грузим его следом.
    /// </summary>
    private async Task<bool> LoadSelectedAsync(bool play, int direction = 0)
    {
        if (Library.SelectedItem is not LibraryTrack item) return false;
        if (_loading)
        {
            // предыдущий ещё грузится: экран сразу показывает выбранный, загрузка — следом
            _pendingLoad = (Library.SelectedIndex, play, direction);
            PreviewTrack(item);
            if (_swiped != 0) SlideIn(_swiped);
            return false;
        }

        _loading = true;
        _currentIndex = Library.SelectedIndex;
        StatusLine.Text = Loc.F("status_loading", Path.GetFileName(item.Path));

        bool animate = _playerOpen && _engine.Duration > 0 && !_cassetteScreen;
        bool loaded;
        try
        {
            // файл декодируется в фоне, а экран тем временем уже переключается на новый трек
            var load = Task.Run(() => _engine.Load(item.Path));
            int swiped = _swiped;             // обложку уже увёл свайп — она просто въезжает новой
            if (animate && swiped == 0) await AnimateTrackOutAsync(direction);
            PreviewTrack(item);
            if (swiped != 0) SlideIn(swiped);
            else if (animate) AnimateTrackIn(direction);
            loaded = await load;
        }
        finally
        {
            _loading = false;
        }

        // пока грузился этот трек, перелистнули дальше — грузим последний выбранный
        if (_pendingLoad is { } next)
        {
            _pendingLoad = null;
            if (next.Index >= 0 && next.Index < _items.Count)
            {
                Library.SelectedIndex = next.Index;
                return await LoadSelectedAsync(next.Play, next.Direction);
            }
        }

        if (!loaded)
        {
            MessageBox.Show(this, _engine.LastError ?? Loc.T("open_failed"), Loc.T("file"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        ApplyTrackPresentation();
        UpdateEffectStatus();

        if (play && !_engine.Wear.Apart && MayPlay(item.Path))
        {
            _engine.Play();
            SetPlayGlyphs(true);
            Cassette.SetPlayState(PlayState.Playing);
            ShowQueue(false);
        }
        else
        {
            SetPlayGlyphs(false);
            Cassette.SetPlayState(PlayState.Paused);
        }

        SaveSession();
        return true;
    }

    /// <summary>
    /// Сразу при перелистывании — то, что уже известно о треке из списка (название, исполнитель,
    /// альбом, обложка), не дожидаясь, пока ffmpeg разберёт файл. После загрузки всё уточняется.
    /// </summary>
    private void PreviewTrack(LibraryTrack item)
    {
        LoadLyrics(item.Path);
        TrackTitle.Text = item.Title;
        TrackArtist.Text = item.Artist.Length > 0 ? item.Artist : item.FolderName;
        AlbumLine.Text = item.Album;
        FormatLine.Text = "";
        HrBadge.Visibility = Visibility.Collapsed;
        CoverImage.Source = item.Cover;
        BackdropImage.Source = item.Cover;
        CoverPlaceholder.Visibility = item.Cover is null ? Visibility.Visible : Visibility.Collapsed;
        TimeNow.Text = "00:00";
        Seek.Value = 0;
        Cassette.TitleText = TrackTitle.Text;
        Cassette.ArtistText = TrackArtist.Text;
        UpdateMiniPlayer();
    }

    /// <summary>Старый трек уезжает в сторону переключения и гаснет (≈ 150 мс, пока грузится новый).</summary>
    private async Task AnimateTrackOutAsync(int direction)
    {
        var d = TimeSpan.FromMilliseconds(150);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        _metaShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation { To = -direction * 44, Duration = d, EasingFunction = ease });
        foreach (var part in MetaParts)
            part.BeginAnimation(OpacityProperty, new DoubleAnimation { To = 0, Duration = d });
        BackdropImage.BeginAnimation(OpacityProperty, new DoubleAnimation { To = 0.2, Duration = d });
        await Task.Delay(d);
    }

    /// <summary>Новый трек въезжает с противоположной стороны; обложка чуть раньше текста.</summary>
    private void AnimateTrackIn(int direction)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _metaShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(direction * 44, 0, TimeSpan.FromMilliseconds(340)) { EasingFunction = ease });
        int i = 0;
        foreach (var part in MetaParts)
        {
            part.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220 + 50 * i++)) { EasingFunction = ease });
        }
        BackdropImage.BeginAnimation(OpacityProperty, new DoubleAnimation { To = 0.6, Duration = TimeSpan.FromMilliseconds(600) });
    }

    private void ApplyTrackPresentation()
    {
        var track = _engine.Track!;
        var format = _engine.Format;
        if (_engine.Radio is not null)
        {
            SetCover(null);
            if (_currentTrack is not null) _currentTrack.IsCurrent = false;
            _currentTrack = _currentIndex >= 0 && _currentIndex < _items.Count ? _items[_currentIndex] : null;
            if (_currentTrack is not null) _currentTrack.IsCurrent = true;
            HrBadge.Visibility = Visibility.Collapsed;
            UpdateQueuePosition();
            UpdateCassette(track.Decision.Kind);
            UpdateFavoriteIcon(animate: false);
            OnRadioShown();
            return;
        }

        string title = !string.IsNullOrWhiteSpace(_engine.TagTitle)
            ? _engine.TagTitle!
            : (!string.IsNullOrWhiteSpace(track.Title) ? track.Title! : Path.GetFileNameWithoutExtension(track.Path));

        TrackTitle.Text = title;
        TrackArtist.Text = !string.IsNullOrWhiteSpace(_engine.TagArtist)
            ? _engine.TagArtist!
            : (Path.GetFileName(Path.GetDirectoryName(track.Path) ?? "") ?? "");
        AlbumLine.Text = _engine.TagAlbum ?? "";

        FormatLine.Text = format.Label;
        HrBadge.Visibility = format.IsHiRes ? Visibility.Visible : Visibility.Collapsed;

        SetCover(_engine.CoverPath);
        TimeTotal.Text = Format(_engine.Duration);
        Seek.Maximum = Math.Max(1, _engine.Duration);
        Seek.Value = 0;

        // отметка «играет» в списках
        if (_currentTrack is not null) _currentTrack.IsCurrent = false;
        _currentTrack = _currentIndex >= 0 && _currentIndex < _items.Count ? _items[_currentIndex] : null;
        if (_currentTrack is not null)
        {
            _currentTrack.IsCurrent = true;
            if (!_currentTrack.HasTags) _currentTrack.SetTags(_engine.TagTitle ?? "", _engine.TagArtist ?? "", _engine.TagAlbum ?? "");
        }

        UpdateQueuePosition();
        UpdateCassette(track.Decision.Kind);
        UpdateFavoriteIcon(animate: false);
        UpdateMiniPlayer();
        TopTitle.Text = "";
    }

    // ─── картинки экрана Now Playing (из APK NW-A300, drawable-xxhdpi) ─────
    private static readonly Dictionary<string, BitmapImage> UiImages = new();

    private static BitmapImage Ui(string name)
    {
        if (UiImages.TryGetValue(name, out var cached)) return cached;
        var bmp = new BitmapImage(new Uri($"pack://application:,,,/assets/ui/{name}.png", UriKind.Absolute));
        bmp.Freeze();
        UiImages[name] = bmp;
        return bmp;
    }

    /// <summary>
    /// Обложка строго 1:1. Ширина — 62 % панели (по бокам остаётся воздух), но не больше,
    /// чем позволяет высота: под обложкой должны поместиться формат, название, исполнитель, альбом.
    /// </summary>
    private void ArtArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        const double reservedBelow = 200;
        double byWidth = ArtArea.ActualWidth * 0.62;
        double byHeight = ArtArea.ActualHeight - reservedBelow;
        double side = Math.Floor(Math.Clamp(Math.Min(byWidth, byHeight), 140, 520));
        CoverFrame.Width = side;
        CoverFrame.Height = side;
        UpdateCassetteOrientation();
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        string path = _engine.CurrentPath;
        if (string.IsNullOrEmpty(path) || _currentIndex < 0) return;
        if (!_favorites.Remove(path)) _favorites.Add(path);
        UpdateFavoriteIcon(animate: true);
        if (_tab == LibTab.Favorites && _drill is null) RefreshLibraryView();
        SaveSession();
    }

    private void UpdateFavoriteIcon(bool animate)
    {
        bool on = !string.IsNullOrEmpty(_engine.CurrentPath) && _favorites.Contains(_engine.CurrentPath);
        FavoriteIcon.Source = Ui(on ? "favorite_on" : "favorite_off");
        FavoriteIcon.Opacity = on ? 1.0 : 0.7;     // в A300 выключенная звезда тонируется primary_disable
        if (!animate) return;

        // звезда «выпрыгивает» при включении и чуть проседает при выключении
        var pop = new DoubleAnimation(on ? 1.45 : 0.75, 1, TimeSpan.FromMilliseconds(on ? 520 : 300))
        {
            EasingFunction = new ElasticEase { Oscillations = 1, Springiness = 4, EasingMode = EasingMode.EaseOut }
        };
        FavoriteScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        FavoriteScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    /// <summary>F12 — диагностика; пробел — пауза; Esc — закрыть очередь / свернуть плеер.</summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F12:
                DiagnosticsPanel.Visibility = DiagnosticsPanel.Visibility == Visibility.Visible
                    ? Visibility.Collapsed : Visibility.Visible;
                e.Handled = true;
                break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control && !_playerOpen:
                OpenSearch();
                e.Handled = true;
                break;
            case Key.Space when Keyboard.FocusedElement is not TextBox && (NextPressed || _fast):
                SetFast(true);
                e.Handled = true;
                break;
            case Key.Space when Keyboard.FocusedElement is not TextBox:
                Play_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.Escape:
                if (SearchBar.Visibility == Visibility.Visible && !_playerOpen) CloseSearch();
                else if (_queueOpen) ShowQueue(false);
                else if (_lyricsShown) ShowLyrics(false);
                else if (_cassetteScreen) ShowCassetteScreen(false);
                else if (_playerOpen && _currentIndex >= 0) ShowPlayer(false);
                e.Handled = true;
                break;
        }
    }

    private void SetCover(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            CoverImage.Source = null;
            BackdropImage.Source = null;
            CoverPlaceholder.Visibility = Visibility.Visible;
            return;
        }
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            CoverImage.Source = bmp;
            BackdropImage.Source = bmp;     // фон — та же обложка, размытая
            CoverPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch (Exception)
        {
            CoverImage.Source = null;
            BackdropImage.Source = null;
            CoverPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private CassetteKind _cassetteKind = CassetteKind.Chf;      // по качеству файла, до выбора серии

    private void UpdateCassette(CassetteKind kind)
    {
        _cassetteKind = kind;
        Cassette.Kind = CassetteChoice.Dress(kind);
        Cassette.TitleText = TrackTitle.Text;
        Cassette.ArtistText = TrackArtist.Text;
    }

    /// <summary>Play/pause: картинки A300, при смене — короткий «отскок».</summary>
    private void SetPlayGlyphs(bool playing)
    {
        var image = Ui(playing ? "pause" : "play");
        bool changed = PlayIcon.Source != image;
        PlayIcon.Source = image;
        MiniPlayIcon.Source = image;
        if (!changed) return;
        var pop = new DoubleAnimation(0.82, 1, TimeSpan.FromMilliseconds(380))
        {
            EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut }
        };
        PlayIconScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        PlayIconScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_items.Count == 0) return;
        if (!_engine.HasTrack || _currentIndex < 0) { PlaySelected(); return; }

        if (_engine.IsPlaying)
        {
            _engine.Pause();
            SetPlayGlyphs(false);
            Cassette.SetPlayState(PlayState.Paused);
        }
        else
        {
            if (_engine.Wear.Apart || !MayPlay(_engine.CurrentPath)) return;
            _engine.Play();
            SetPlayGlyphs(true);
            Cassette.SetPlayState(PlayState.Playing);
        }
    }

    private void StopPlayback()
    {
        _engine.Stop();
        SetPlayGlyphs(false);
        Seek.Value = 0;
        TimeNow.Text = "00:00";
        Cassette.SetPlayState(PlayState.Paused);
    }

    private void Prev_Click(object sender, RoutedEventArgs e) { if (!StepCassette(-1)) StepTrack(-1); }

    private void Next_Click(object sender, RoutedEventArgs e) { if (FastJustEnded) return; if (!StepCassette(1)) StepTrack(1); }

    private void StepTrack(int direction)
    {
        if (_items.Count == 0) return;
        // пока предыдущий ещё грузится, шагаем от того трека, что стоит в очереди на загрузку
        int from = _pendingLoad?.Index ?? (_loading ? Library.SelectedIndex : _currentIndex);
        int index;
        if (_shuffle && _items.Count > 1)
        {
            index = direction > 0 && from == _currentIndex ? ShuffledNext() : RandomExcept(from);
            _shuffled = null;
        }
        else
        {
            index = Math.Clamp(from + direction, 0, _items.Count - 1);
        }
        Library.SelectedIndex = index;
        _ = LoadSelectedAsync(play: true, direction: _shuffle ? 1 : direction);
    }

    private int RandomExcept(int index)
    {
        int other = _random.Next(_items.Count - 1);
        return other >= index && index >= 0 ? other + 1 : other;
    }

    private LibraryTrack? _shuffled;                 // случайный следующий выбран заранее: его нужно успеть открыть

    private int ShuffledNext()
    {
        int at = _shuffled is null ? -1 : _items.IndexOf(_shuffled);
        if (at < 0 || at == _currentIndex) at = RandomExcept(_currentIndex);
        _shuffled = _items[at];
        return at;
    }

    /// <summary>Что заиграет само после текущего трека (−1 — ничего). Те же правила, что в OnTrackEnded.</summary>
    private int ComingIndex()
    {
        if (_currentIndex < 0 || _currentIndex >= _items.Count) return -1;
        if (_repeat == RepeatMode.One) return _currentIndex;
        if (_shuffle && _items.Count > 1) return ShuffledNext();
        if (_currentIndex + 1 < _items.Count) return _currentIndex + 1;
        return _repeat == RepeatMode.All ? 0 : -1;
    }

    /// <summary>Под конец трека — открыть следующий; передумали (очередь, повтор, перемешивание) — открыть другой.</summary>
    private void PlanNext()
    {
        if (Settings.Join == Hoditman.Core.Sound.JoinMode.Off || _loading || !_engine.IsPlaying || _engine.Radio is not null) return;
        double left = _engine.Duration - _engine.PositionSeconds;
        if (left > 20 + Settings.CrossfadeSeconds)
        {
            if (_engine.NextPath is not null) _engine.CancelNext();      // отмотали назад
            return;
        }
        int next = ComingIndex();
        if (next < 0) { if (_engine.NextPath is not null) _engine.CancelNext(); return; }
        var now = _items[_currentIndex];
        var then = _items[next];
        if (then.IsStream) { if (_engine.NextPath is not null) _engine.CancelNext(); return; }     // к станции подключаемся, только когда до неё дойдёт
        bool sameAlbum = now != then && now.Album.Length > 0 && now.Album == then.Album && now.Folder == then.Folder;
        _engine.PrepareNext(then.Path, gapless: Settings.AlbumsGapless && sameAlbum);
    }

    /// <summary>Следующий трек уже звучит — перевести на него экран, не трогая звук.</summary>
    private void OnAdvanced(TrackDeck deck)
    {
        if (_loading || _engine.CurrentPath != deck.Path) return;        // уже выбрали другой руками
        int index = ComingIndex();
        if (index < 0 || _items[index].Path != deck.Path) index = _items.FindIndex(t => t.Path == deck.Path);
        if (index < 0) return;
        _shuffled = null;
        _currentIndex = index;
        Library.SelectedIndex = index;
        PreviewTrack(_items[index]);
        if (_playerOpen && !_cassetteScreen && !_lyricsShown) AnimateTrackIn(1);
        ApplyTrackPresentation();
        UpdateEffectStatus();
        SaveSession();
    }

    private void OnTrackEnded()
    {
        if (_engine.Radio is { State: Hoditman.Core.Streams.LiveState.Failed })
        {
            StopPlayback();                      // станция молчит: остаёмся на ней, Play попробует ещё раз
            TrackArtist.Text = Loc.T("stream_failed");
            return;
        }
        if (_repeat == RepeatMode.One && _currentIndex >= 0)
        {
            Library.SelectedIndex = _currentIndex;
            PlaySelected();
            return;
        }

        if (_shuffle) { StepTrack(1); return; }

        bool hasNext = _currentIndex + 1 < _items.Count;
        if (hasNext || _repeat == RepeatMode.All)
        {
            Library.SelectedIndex = hasNext ? _currentIndex + 1 : 0;
            _ = LoadSelectedAsync(play: true, direction: 1);
            return;
        }

        StopPlayback();
    }

    private void Repeat_Click(object sender, RoutedEventArgs e)
    {
        ApplyRepeatState(_repeat switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        });
        UpdateEffectStatus();
        SaveSession();
    }

    private void ApplyRepeatState(RepeatMode mode)
    {
        _repeat = mode;
        // как в A300: «все» и «выкл» — одна картинка (выкл приглушена), «один» — со значком 1
        RepeatIcon.Source = Ui(mode == RepeatMode.One ? "repeat_one" : "repeat_all");
        RepeatIcon.BeginAnimation(OpacityProperty,
            new DoubleAnimation { To = mode == RepeatMode.Off ? 0.5 : 1.0, Duration = TimeSpan.FromMilliseconds(200) });
    }

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        ApplyShuffleState(!_shuffle);
        UpdateEffectStatus();
        SaveSession();
    }

    private void ApplyShuffleState(bool on)
    {
        _shuffle = on;
        ShuffleIcon.BeginAnimation(OpacityProperty,
            new DoubleAnimation { To = on ? 1.0 : 0.5, Duration = TimeSpan.FromMilliseconds(200) });
    }

    // ─── громкость ─────────────────────────────────────────────────────────
    private void ApplyVolume()
    {
        _engine.Volume = _muted || ForceSilent ? 0 : Math.Pow(_volume / 100.0, 2);   // 95 → 0.90, как было
        if (VolumeText is null) return;      // ещё идёт InitializeComponent
        bool silent = _muted || _volume <= 0;
        VolumeMuteCross.Visibility = silent ? Visibility.Visible : Visibility.Collapsed;
        VolumeWaveSmall.Visibility = !silent ? Visibility.Visible : Visibility.Collapsed;
        VolumeWaveBig.Visibility = !silent && _volume > 50 ? Visibility.Visible : Visibility.Collapsed;
        VolumeText.Text = _muted ? "—" : $"{_volume:0}";
        VolumeIcon.Opacity = _muted ? 0.45 : _volumeOpen ? 1.0 : 0.7;
        VolumeSlider.Opacity = _volumeOpen ? (_muted ? 0.4 : 1.0) : 0;
    }

    /// <summary>Наведение: капсула громкости раскрывается вправо до середины обложки.</summary>
    private void Volume_MouseEnter(object sender, MouseEventArgs e) => SetVolumeOpen(true);

    private void Volume_MouseLeave(object sender, MouseEventArgs e)
    {
        if (VolumeSlider.IsMouseCaptureWithin) return;    // тянем ползунок — не сворачиваем
        SetVolumeOpen(false);
    }

    /// <summary>Высота раскрытой капсулы громкости (растёт вверх от значка).</summary>
    private const double VolumeOpenHeight = 200;

    private void SetVolumeOpen(bool open)
    {
        if (_volumeOpen == open) return;
        _volumeOpen = open;
        double target = open ? VolumeOpenHeight : 44;
        var d = TimeSpan.FromMilliseconds(open ? 280 : 220);
        var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseInOut };

        VolumeHost.BeginAnimation(HeightProperty, new DoubleAnimation { To = target, Duration = d, EasingFunction = ease });
        ((SolidColorBrush)VolumeHost.Background).BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation { To = open ? Color.FromArgb(0xE6, 0x16, 0x16, 0x16) : Color.FromArgb(0, 0x16, 0x16, 0x16), Duration = d });
        ((SolidColorBrush)VolumeHost.BorderBrush).BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation { To = open ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0, 0xFF, 0xFF, 0xFF), Duration = d });

        var fade = new DoubleAnimation { To = open ? (_muted ? 0.4 : 1) : 0, Duration = d, BeginTime = open ? TimeSpan.FromMilliseconds(90) : TimeSpan.Zero };
        VolumeSlider.BeginAnimation(OpacityProperty, fade);
        VolumeText.BeginAnimation(OpacityProperty, new DoubleAnimation { To = open ? 1 : 0, Duration = d, BeginTime = fade.BeginTime });
        VolumeIcon.Opacity = _muted ? 0.45 : open ? 1.0 : 0.7;
    }

    private void VolumeButton_Click(object sender, RoutedEventArgs e)
    {
        _muted = !_muted;
        if (!_muted && _volume <= 0) { _volume = 30; VolumeSlider.Value = 30; }
        ApplyVolume();
        VolumeSlider.BeginAnimation(OpacityProperty, null);
        VolumeSlider.Opacity = _volumeOpen ? (_muted ? 0.4 : 1.0) : 0;
        SaveSession();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _volume = Math.Round(e.NewValue);
        if (_muted && VolumeSlider.IsMouseCaptureWithin) _muted = false;   // потянули ползунок — звук вернулся
        ApplyVolume();
    }

    private void Volume_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + (e.Delta > 0 ? 5 : -5), 0, 100);
        if (_muted) { _muted = false; ApplyVolume(); }
        e.Handled = true;
    }

    // ─── перемотка ─────────────────────────────────────────────────────────
    private void Seek_DragStarted(object sender, DragStartedEventArgs e) => _draggingSeek = true;

    private void Seek_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _draggingSeek = false;
        _engine.Seek(Seek.Value);
        Cassette.Scrub(null);
    }

    /// <summary>Автотест: писать в файл, что пришло от клика по полосе перемотки.</summary>
    public void EnableSeekLog(string? path)
    {
        _seekLogPath = path;
        try { if (path is not null) File.AppendAllText(path, $"лог включён {DateTime.Now:HH:mm:ss}{Environment.NewLine}"); }
        catch (Exception) { }
    }

    private void LogSeek(string what, double ratio, double seconds)
    {
        if (_seekLogPath is null) return;
        try
        {
            File.AppendAllText(_seekLogPath,
                $"{DateTime.Now:HH:mm:ss.fff} {what}: доля полосы {ratio:F3} → {seconds:F2} с, " +
                $"позиция движка {_engine.PositionSeconds:F2} с, длина трека {_engine.Duration:F1} с, " +
                $"ширина полосы {Seek.ActualWidth:F0}{Environment.NewLine}");
        }
        catch (Exception) { }
    }

    /// <summary>Клик по полосе перемотки: сразу прыгаем в это место, без перетаскивания.</summary>
    private void Seek_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingSeek = true;
        SeekToPointer(e);
        _seekValueAtPress = Seek.Value;
        ScrubCassette(Seek.Value);                            // катушки — сразу за ползунком, звук — когда отпустят
        LogSeek("mouse down", Seek.Maximum > 0 ? Seek.Value / Seek.Maximum : 0, Seek.Value);
    }

    private void Seek_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        SeekToPointer(e);
        _draggingSeek = false;
        // если тянули — доигрываем до места, где отпустили
        if (_engine.Duration > 0 && Math.Abs(Seek.Value - _engine.PositionSeconds) > 0.05) _engine.Seek(Seek.Value);
        Cassette.Scrub(null);
        _seekValueAtPress = Seek.Value;
        LogSeek("mouse up", Seek.Maximum > 0 ? Seek.Value / Seek.Maximum : 0, Seek.Value);
    }

    private void SeekToPointer(MouseButtonEventArgs e)
    {
        if (Seek.ActualWidth < 1) return;
        double ratio = Math.Clamp(e.GetPosition(Seek).X / Seek.ActualWidth, 0, 1);
        Seek.Value = ratio * Seek.Maximum;
        TimeNow.Text = Format(Seek.Value);
    }

    // ─── навигация: меню, очередь, кассета ─────────────────────────────────
    private void Queue_Click(object sender, RoutedEventArgs e) => ShowQueue(!_queueOpen);

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        if (MenuButton.ContextMenu is null) return;
        MenuButton.ContextMenu.PlacementTarget = MenuButton;
        MenuButton.ContextMenu.Placement = PlacementMode.Bottom;
        MenuButton.ContextMenu.IsOpen = true;
    }

    private void MenuSound_Click(object sender, RoutedEventArgs e) => OpenSoundWindow();

    private void MenuVisualizer_Click(object sender, RoutedEventArgs e) 
    {
        if (_lyricsShown)
        {
            ShowLyrics(false);              // из текста — сразу на кассету
            if (_cassetteScreen) return;
        }
        ShowCassetteScreen(!_cassetteScreen);
    }

    private void QueueClose_Click(object sender, RoutedEventArgs e) => ShowQueue(false);

    private void QueueOverlay_Tap(object sender, MouseButtonEventArgs e) => ShowQueue(false);

    private void ShowQueue(bool open)
    {
        if (open == _queueOpen && (open || QueueOverlay.Visibility != Visibility.Visible)) return;
        if (open)
        {
            QueueSheet.Height = Math.Max(420, Root.ActualHeight * 0.74);
            QueueOverlay.Visibility = Visibility.Visible;
            if (_currentIndex >= 0 && _currentIndex < _items.Count) Library.ScrollIntoView(_items[_currentIndex]);
        }
        _queueOpen = open;
        AnimateQueue(open);
    }

    /// <summary>Лист очереди выезжает снизу, сцена под ним размывается и темнеет.</summary>
    private void AnimateQueue(bool open)
    {
        var d = TimeSpan.FromMilliseconds(open ? 340 : 240);
        IEasingFunction ease = open
            ? new QuinticEase { EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseIn };
        var slide = new DoubleAnimation { To = open ? 0 : QueueSheet.Height, Duration = d, EasingFunction = ease };
        if (open && QueueShift.Y <= 0) slide.From = QueueSheet.Height;
        slide.Completed += (_, _) =>
        {
            if (!_queueOpen) QueueOverlay.Visibility = Visibility.Collapsed;
        };
        QueueShift.BeginAnimation(TranslateTransform.YProperty, slide);
        QueueSheet.BeginAnimation(OpacityProperty, new DoubleAnimation { To = open ? 1 : 0, Duration = d });
        QueueDim.BeginAnimation(OpacityProperty, new DoubleAnimation { To = open ? 1 : 0, Duration = d });
        StageBlur.BeginAnimation(BlurEffect.RadiusProperty,
            new DoubleAnimation { To = open ? 22 : 0, Duration = d, EasingFunction = ease });
    }

    /// <summary>
    /// Визуализатор: обложка с названием «переворачивается» ребром, и с обратной стороны
    /// появляется кассета. Перемотка и транспорт остаются на месте.
    /// </summary>
    private async void ShowCassetteScreen(bool cassette)
    {
        if (_cassetteScreen == cassette) return;
        _cassetteScreen = cassette;
        if (cassette) UpdateCassette(_engine.Track?.Decision.Kind ?? CassetteKind.Chf);

        // размытая обложка за кассетой плавно уходит в чёрный (и возвращается вместе с обложкой)
        Backdrop.BeginAnimation(OpacityProperty, new DoubleAnimation
        {
            To = cassette ? 0 : 1,
            Duration = TimeSpan.FromMilliseconds(cassette ? 700 : 500),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        });

        FrameworkElement from = cassette ? ArtGroup : CassetteHost, to = cassette ? CassetteHost : ArtGroup;
        ScaleTransform fromFlip = cassette ? ArtFlip : CassetteFlip, toFlip = cassette ? CassetteFlip : ArtFlip;

        var half = TimeSpan.FromMilliseconds(170);
        fromFlip.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation { To = 0, Duration = half, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
        fromFlip.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation { To = 0.94, Duration = half });
        await Task.Delay(half);
        if (_cassetteScreen != cassette) return;    // успели переключить обратно

        from.Visibility = Visibility.Collapsed;
        to.Visibility = Visibility.Visible;
        UpdateFullCassette();
        toFlip.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } });
        toFlip.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>Мгновенно, без анимации (снимки экрана).</summary>
    private void SetCassetteImmediate(bool cassette)
    {
        _cassetteScreen = cassette;
        if (cassette) UpdateCassette(_engine.Track?.Decision.Kind ?? CassetteKind.Chf);
        Backdrop.BeginAnimation(OpacityProperty, null);
        Backdrop.Opacity = cassette ? 0 : 1;
        foreach (var flip in new[] { ArtFlip, CassetteFlip })
        {
            flip.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            flip.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            flip.ScaleX = flip.ScaleY = 1;
        }
        ArtGroup.Visibility = cassette ? Visibility.Collapsed : Visibility.Visible;
        CassetteHost.Visibility = cassette ? Visibility.Visible : Visibility.Collapsed;
        UpdateFullCassette();
    }

    /// <summary>
    /// В широкой области (окно на весь экран) кассета плавно ложится горизонтально —
    /// поворот на 90° по часовой, надпись на наклейке читается слева направо.
    /// </summary>
    private void UpdateCassetteOrientation()
    {
        double w = ArtArea.ActualWidth - 20, h = ArtArea.ActualHeight - 4;
        if (w < 10 || h < 10) return;
        bool landscape = _fullCassette || w > h * 1.05;
        if (landscape == _cassetteLandscape) return;
        _cassetteLandscape = landscape;
        CassetteTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation
        {
            To = landscape ? 90 : 0,
            Duration = TimeSpan.FromMilliseconds(IsLoaded && _cassetteScreen ? 450 : 0),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        });
    }

    private bool _cassetteLandscape;

    // ─── звук ──────────────────────────────────────────────────────────────
    private void OpenSoundWindow()
    {
        if (_soundWindow is null || !_soundWindow.IsLoaded)
        {
            _soundWindow = new SoundWindow(_engine);
            // настройки звука сохраняются через полсекунды после последней правки (ползунок не пишет файл на каждый шаг)
            _soundWindow.SettingsChanged += (_, _) => { _soundSaveTimer.Stop(); _soundSaveTimer.Start(); };
            _soundWindow.Closed += (_, _) => SaveSession();
            ShowOverPlayer(_soundWindow);
        }
        else
        {
            _soundWindow.Activate();
        }
    }

    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _soundSaveTimerField;
    private DispatcherTimer _soundSaveTimer => _soundSaveTimerField ??= CreateSoundSaveTimer();

    private DispatcherTimer CreateSoundSaveTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) => { t.Stop(); SaveSession(); };
        return t;
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is null || !_settingsWindow.IsLoaded)
        {
            _settingsWindow = new SettingsWindow(Settings, SaveSettings);
            _settingsWindow.AttachDiscord(Discord);
            _settingsWindow.AttachOutput(OutputStatus);
            ShowOverPlayer(_settingsWindow);
        }
        else
        {
            _settingsWindow.Activate();
        }
    }

    private void MenuSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsWindow();

    /// <summary>
    /// Дочернее окно открывается ровно поверх плеера, тем же размером; дальше — обычное окно,
    /// его можно двигать.
    /// </summary>
    private void ShowOverPlayer(Window child)
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        child.Owner = this;
        child.WindowStartupLocation = WindowStartupLocation.Manual;
        child.Left = bounds.Left;
        child.Top = bounds.Top;
        child.Width = bounds.Width;
        child.Height = bounds.Height;
        if (WindowState == WindowState.Maximized) child.WindowState = WindowState.Maximized;
        child.Show();
    }

    private void UpdateEffectStatus()
    {
        var s = _engine.Settings;
        var parts = new List<string> { s.HfxEnabled ? "HFX AI" : "HFX off" };
        if (s.VinylEnabled) parts.Add("Vinyl " + s.VinylType);
        if (s.EqualizerEnabled) parts.Add("EQ");
        if (s.DeepBassLevel != 0) parts.Add($"CB {s.DeepBassLevel:+#;-#;0}");
        if (s.BassPhaseEnabled) parts.Add("DC");
        if (s.RxtMode != Hoditman.Core.Sound.RxtMode.Off) parts.Add("RXT " + s.RxtMode);
        if (s.HeadphoneEqActive) parts.Add(s.HeadphoneProfile!.Headphones);
        if (s.NormalizerEnabled) parts.Add("DN");
        parts.Add(_repeat == RepeatMode.Off ? "repeat off" : "repeat " + _repeat.ToString().ToLowerInvariant());
        if (_shuffle) parts.Add("shuffle");
        StatusLine.Text = string.Join(" · ", parts);
    }

    private void UpdateTransport()
    {
        CheckTorn();
        bool live = Live;
        Seek.Visibility = live ? Visibility.Hidden : Visibility.Visible;
        if (live)
        {
            TimeNow.Text = Format(_engine.PositionSeconds);
            TimeTotal.Text = Loc.T("stream_live");
            MiniProgress.ScaleX = 0;
        }
        Cassette.Played = live ? 0.5 : _engine.Duration > 0 ? _engine.PositionSeconds / _engine.Duration : 0;
        PlanNext();
        if (_engine.Duration > 0 && !_draggingSeek && _currentIndex >= 0)
        {
            Seek.Value = Math.Clamp(_engine.PositionSeconds, 0, _engine.Duration);
            TimeNow.Text = Format(_engine.PositionSeconds);
            MiniProgress.ScaleX = Math.Clamp(_engine.PositionSeconds / _engine.Duration, 0, 1);
        }

        if (_fullCassette) _sideControls.Sync();
        UpdateDiscord();

        double peak = _engine.LastBlockPeak;
        LevelLabel.Text = _engine.IsPlaying
            ? (peak > 0.001 ? Loc.F("level_db", Math.Round(20 * Math.Log10(peak))) : Loc.T("level_silence"))
            : "";
    }

    // ─── Discord Rich Presence ─────────────────────────────────────────────
    private DiscordPresence? _discord;
    public DiscordPresence Discord => _discord ??= CreateDiscord();

    private DiscordPresence CreateDiscord()
    {
        var d = new DiscordPresence();
        Closed += (_, _) => d.Dispose();       // при выходе статус в Discord убирается
        return d;
    }

    /// <summary>Каждый тик таймера: настройки и «что играет» (отправка — только при изменениях).</summary>
    private void UpdateDiscord()
    {
        // автотесты и снимки экрана не трогают профиль Discord пользователя
        bool enabled = Settings.DiscordPresence && !ForceSilent;
        if (!enabled && _discord is null) return;
        Discord.Configure(enabled, DiscordPresence.EffectiveAppId(Settings.DiscordAppId));
        LibraryTrack? t = _currentIndex >= 0 && _currentIndex < _items.Count ? _items[_currentIndex] : null;
        if (t is null || !_engine.HasTrack) { Discord.Update(null); return; }
        string? cover = enabled && Settings.DiscordCovers && !t.IsStream ? Covers.Get(t.Artist, t.Album, t.Title) : null;
        Discord.Update(new DiscordPresence.NowPlaying(t.IsStream ? TrackTitle.Text : t.Title, t.IsStream ? t.Title : t.Artist, t.Album, t.Kind,
            _engine.IsPlaying, _engine.PositionSeconds, _engine.Duration, cover));
    }

    private CoverLookup? _covers;
    private CoverLookup Covers => _covers ??= new CoverLookup(CoverLookup.DefaultCacheFile());

    private void UpdateQueuePosition()
    {
        QueuePosition.Text = _items.Count == 0 ? "" : $"{_currentIndex + 1}/{_items.Count}";
    }

    private static string Format(double seconds)
    {
        if (seconds < 0 || double.IsNaN(seconds)) seconds = 0;
        int total = (int)seconds;
        return $"{total / 60:00}:{total % 60:00}";
    }

    // ─── диагностика для автотеста ─────────────────────────────────────────
    public PlayerEngine EngineForDiagnostics => _engine;

    public string UiStatus =>
        $"трек='{TrackTitle.Text}' · формат='{FormatLine.Text}' · HR={HrBadge.Visibility} · " +
        $"экран={(_cassetteScreen ? "кассета" : _playerOpen ? "now playing" : "библиотека")} · {StatusLine.Text} · {LevelLabel.Text}";

    /// <summary>
    /// Автотест: подготовить плеер. В Release демо-трека в комплекте нет, поэтому если
    /// библиотека пуста — открываем синтезированный сигнал тем же путём, что и Drop.
    /// </summary>
    public async Task<string> PrepareForUiTestAsync()
    {
        if (_engine.Duration > 0) return "трек уже загружен: " + Path.GetFileName(_engine.CurrentPath);

        string file = SelfTest.ResolveTestFile(AppContext.BaseDirectory, out bool synthesized);
        OpenFiles(new[] { file });
        for (int i = 0; i < 80 && _engine.Duration <= 0; i++) await Task.Delay(100);
        return $"{(synthesized ? "открыт синтезированный тестовый сигнал" : "открыт demo.wav")}, " +
               $"длительность {_engine.Duration:F1} с";
    }

    /// <summary>Автотест: пройтись по меню и экранам так же, как это делает пользователь.</summary>
    public string NavigationForTest()
    {
        var report = new List<string>();
        try
        {
            // 0) восстановленный трек стоит на паузе — включаем, чтобы проверить и звук
            if (!_engine.IsPlaying && _engine.Duration > 0) Play_Click(this, new RoutedEventArgs());
            report.Add("воспроизведение запущено = " + _engine.IsPlaying);

            // 1) выпадающее меню: Sound adjustments, Visualizer
            MenuButton.ContextMenu!.PlacementTarget = MenuButton;
            MenuButton.ContextMenu.IsOpen = true;
            report.Add("меню открылось: " + string.Join(", ", MenuButton.ContextMenu.Items
                .OfType<MenuItem>().Select(m => m.Header?.ToString())));
            MenuButton.ContextMenu.IsOpen = false;

            // список воспроизведения — кнопка очереди на верхней панели
            Queue_Click(this, new RoutedEventArgs());
            report.Add("кнопка списка воспроизведения открыла очередь = " + _queueOpen);
            ShowQueue(false);

            // библиотека: свернуть плеер стрелкой и развернуть мини-плеером
            Collapse_Click(this, new RoutedEventArgs());
            report.Add("стрелка свернула плеер в библиотеку = " + !_playerOpen);
            // клик по треку в библиотеке играет его, но плеер не разворачивает
            if (_sortedTracks.Count > 0)
            {
                _ = PlayFromListAsync(_sortedTracks, 0);
                report.Add($"клик по треку в библиотеке: плеер остался свёрнут = {!_playerOpen}, мини-плеер = {MiniPlayer.Visibility}");
            }
            ShowPlayer(true);
            report.Add("мини-плеер развернул плеер = " + _playerOpen);

            ClickMenuItem("Sound adjustments");
            bool soundOk = _soundWindow is not null && _soundWindow.IsVisible;
            report.Add("пункт «Sound adjustments» открыл окно звука = " + soundOk);
            _soundWindow?.Close();
            _soundWindow = null;

            ClickMenuItem("Visualizer");
            report.Add("пункт «Visualizer» → кассета = " + _cassetteScreen);
            ClickMenuItem("Visualizer");
            report.Add("пункт «Visualizer» → снова обложка = " + !_cassetteScreen);

            _soundWindow = new SoundWindow(_engine) { Owner = this };
            _soundWindow.Show();
            _soundWindow.UpdateLayout();
            _soundWindow.Close();
            _soundWindow = null;

            // транспорт: повтор (выкл → все → один → выкл) и перемешивание
            var repeatStates = new List<string>();
            for (int i = 0; i < 3; i++)
            {
                Repeat_Click(this, new RoutedEventArgs());
                repeatStates.Add(_repeat.ToString());
            }
            report.Add("повтор: " + string.Join(" → ", repeatStates));

            Shuffle_Click(this, new RoutedEventArgs());
            bool shuffled = _shuffle;
            Shuffle_Click(this, new RoutedEventArgs());
            report.Add($"перемешать: вкл={shuffled}, выкл={!_shuffle}");

            // сессия: сохранили → прочитали обратно
            SaveSession();
            var restored = LoadSession();
            report.Add($"сессия {SessionPath}: трек='{Path.GetFileName(restored?.Track ?? "")}', " +
                       $"позиция={restored?.Position:F1} с, повтор={restored?.Repeat}, папки={restored?.LibraryFolders.Count}, " +
                       $"очередь={restored?.Queue.Count}" +
                       (SessionError is null ? "" : " ОШИБКА: " + SessionError));

            // приём файлов: перетаскивание включено, путь Drop работает
            report.Add($"перетаскивание включено = {AllowDrop}");
            if (!string.IsNullOrEmpty(_engine.CurrentPath))
            {
                int beforeCount = _items.Count;
                OpenFiles(new[] { _engine.CurrentPath });
                report.Add($"файл принят через путь Drop: треков было {beforeCount}, стало {_items.Count}, " +
                           $"выбран '{Path.GetFileName(_engine.CurrentPath)}'");
            }

            // положение кнопки play относительно центра окна
            var playCenter = PlayButton.TranslatePoint(new Point(PlayButton.ActualWidth / 2, 0), Root);
            report.Add($"центр play X={playCenter.X:F1} при ширине {Root.ActualWidth:F0} (центр окна {Root.ActualWidth / 2:F1})");

            // перемотка на середину (как клик по полосе: значение из доли ширины)
            if (_engine.Duration > 1)
            {
                double target = _engine.Duration / 2;
                Seek.Value = target;
                TimeNow.Text = Format(target);
                _engine.Seek(Seek.Value);
                report.Add($"клик по середине полосы ({target:F1} с) → позиция {_engine.PositionSeconds:F1} с");

                double nearEnd = _engine.Duration * 0.75;
                Seek.Value = nearEnd;
                _engine.Seek(Seek.Value);
                report.Add($"клик на 75 % полосы ({nearEnd:F1} с) → позиция {_engine.PositionSeconds:F1} с");
            }
            report.Add($"геометрия полосы: ширина {Seek.ActualWidth:F0}, высота {Seek.ActualHeight:F0}");

            // библиотека: убрать первую папку (как правой кнопкой → «Удалить из библиотеки»)
            if (_folders.Count > 0)
            {
                int before = _library.Count;
                var group = _folders[0];
                RemoveFolderFromLibrary(group.Tracks[0].Folder);
                report.Add($"удаление папки «{group.Title}» из библиотеки: треков {before} → {_library.Count}, " +
                           $"корней {_libraryFolders.Count}, исключений {_excludedFolders.Count}, очередь {_items.Count}");
            }
        }
        catch (Exception ex)
        {
            report.Add("ОШИБКА навигации: " + ex.GetType().Name + ": " + ex.Message);
        }

        SetCassetteImmediate(false);
        UpdateEffectStatus();
        return string.Join("; ", report);
    }

    private void ClickMenuItem(string header)
    {
        foreach (var item in MenuButton.ContextMenu!.Items.OfType<MenuItem>())
        {
            if ((item.Header?.ToString() ?? "") != header) continue;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            return;
        }
        throw new InvalidOperationException($"в меню нет пункта «{header}»");
    }

    // ─── снимки экрана для визуальной проверки ─────────────────────────────
    /// <summary>Автотест: открыть окно «Звук» и оставить его на экране (для снимка).</summary>
    public void OpenSoundWindowForTest()
    {
        OpenSoundWindow();
        _soundWindow?.Activate();
        _soundWindow?.OpenPresetDropDownForTest();
    }

    /// <summary>Снимок окна «Звук» (для визуальной проверки).</summary>
    public void SnapshotSettingsWindow(string path)
    {
        // автотест не должен трогать реестр: окно показывает тестовую ветку
        _settingsWindow = new SettingsWindow(Settings, () => { }, new FileAssociation(@"Software\HoditmanPlayerAssocTest"));
        ShowOverPlayer(_settingsWindow);
        _settingsWindow.SkipIntroForTest();
        _settingsWindow.UpdateLayout();
        if (_settingsWindow.Content is FrameworkElement content) SnapshotElement(content, path);
    }

    public void SnapshotSoundWindow(string path)
    {
        OpenSoundWindow();
        _soundWindow?.SkipIntroForTest();
        _soundWindow?.UpdateLayout();
        if (Environment.GetCommandLineArgs().Any(a => a.Equals("--soundend", StringComparison.OrdinalIgnoreCase)))
            _soundWindow?.ScrollToEndForTest();
        if (_soundWindow?.Content is FrameworkElement content) SnapshotElement(content, path);
    }

    /// <summary>Автотест: окно выбора RXT на странице <paramref name="page"/> (0…3), без звука.</summary>
    public void SnapshotRxtWindow(string path, int page)
    {
        OpenSoundWindow();
        _soundWindow?.SkipIntroForTest();
        _soundWindow?.ShowRxtForTest(page);
        if (_soundWindow?.Content is FrameworkElement content) SnapshotElement(content, path);
    }

    /// <summary>Автотест: карточка коррекции наушников или каталог с запросом, без звука.</summary>
    public async Task SnapshotHeadphonesAsync(string path, string query, bool catalog)
    {
        OpenSoundWindow();
        _soundWindow!.SkipIntroForTest();
        string report = await _soundWindow.ShowHeadphonesForTest(query, catalog);
        await Task.Delay(500);          // переключатели доезжают до места
        if (_soundWindow.Content is FrameworkElement content) SnapshotElement(content, path);
        if (report.Length > 0) File.WriteAllText(path + ".txt", report);
    }

    /// <summary>Автотест: показать подсказку перетаскивания (для снимка экрана).</summary>
    public void ShowDropHintForTest() => DropHint.Visibility = Visibility.Visible;

    /// <summary>Автотест: открыть верхнее меню (для снимка экрана).</summary>
    public void ShowMenuForTest()
    {
        if (MenuButton.ContextMenu is null) return;
        MenuButton.ContextMenu.PlacementTarget = MenuButton;
        MenuButton.ContextMenu.Placement = PlacementMode.Bottom;
        MenuButton.ContextMenu.IsOpen = true;
    }

    public void ShowQueueForTest()
    {
        ShowQueue(true);
        QueueShift.BeginAnimation(TranslateTransform.YProperty, null);
        QueueSheet.BeginAnimation(OpacityProperty, null);
        QueueDim.BeginAnimation(OpacityProperty, null);
        StageBlur.BeginAnimation(BlurEffect.RadiusProperty, null);
        QueueShift.Y = 0;
        QueueSheet.Opacity = QueueDim.Opacity = 1;
        StageBlur.Radius = 22;
    }

    public void ShowCassetteForTest() => SetCassetteImmediate(true);

    /// <summary>Снимок: библиотека, вкладка по номеру (0 — треки, 1 — альбомы, …).</summary>
    public void ShowLibraryForTest(int tab)
    {
        ShowPlayer(false, animate: false);
        var tabs = new[] { TabTracks, TabAlbums, TabArtists, TabFolders, TabFavorites, TabArchive };
        tabs[Math.Clamp(tab, 0, tabs.Length - 1)].IsChecked = true;
        LibraryContent.BeginAnimation(OpacityProperty, null);
        LibraryContent.Opacity = 1;
        LibraryContentShift.BeginAnimation(TranslateTransform.XProperty, null);
        LibraryContentShift.BeginAnimation(TranslateTransform.YProperty, null);
        LibraryContentShift.X = LibraryContentShift.Y = 0;
    }

    /// <summary>Снимок: раскрытая капсула громкости.</summary>
    public void ShowVolumeForTest()
    {
        SetVolumeOpen(true);
        foreach (var el in new UIElement[] { VolumeSlider, VolumeText }) el.BeginAnimation(OpacityProperty, null);
        VolumeHost.BeginAnimation(HeightProperty, null);
        VolumeHost.Height = VolumeOpenHeight;
        ((SolidColorBrush)VolumeHost.Background).BeginAnimation(SolidColorBrush.ColorProperty, null);
        ((SolidColorBrush)VolumeHost.Background).Color = Color.FromArgb(0xE6, 0x16, 0x16, 0x16);
        ((SolidColorBrush)VolumeHost.BorderBrush).BeginAnimation(SolidColorBrush.ColorProperty, null);
        ((SolidColorBrush)VolumeHost.BorderBrush).Color = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
        VolumeSlider.Opacity = VolumeText.Opacity = 1;
    }

    public void Snapshot(string path)
    {
        if (Content is FrameworkElement content) SnapshotElement(content, path);
    }

    private static void SnapshotElement(FrameworkElement content, string path)
    {
        content.UpdateLayout();
        int width = (int)Math.Ceiling(content.ActualWidth);
        int height = (int)Math.Ceiling(content.ActualHeight);
        if (width < 2 || height < 2) return;

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    public string SoundWindowForTest()
    {
        try
        {
            var w = new SoundWindow(_engine) { Owner = this };
            w.Show();
            w.UpdateLayout();
            w.Close();
            return "окно «Звук» открылось без ошибок";
        }
        catch (Exception ex)
        {
            return "ОШИБКА окна «Звук»: " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Interlocked.Increment(ref _scanGeneration);    // остановить фоновое чтение тегов
        SaveSession();
        TagCache.Save();
        _timer.Stop();
        _engine.Dispose();
        _engine.Wear.Flush();
        base.OnClosed(e);
    }
}
