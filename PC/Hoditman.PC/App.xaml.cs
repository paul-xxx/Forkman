using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Hoditman.PC;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // режим автопроверки без интерфейса: пишет отчёт и выходит
        if (Array.Exists(e.Args, a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            int code = SelfTest.Run(AppContext.BaseDirectory);
            Shutdown(code);
            return;
        }

        // Discord Rich Presence против поддельного канала (настоящий Discord не трогается)
        if (Array.Exists(e.Args, a => a.Equals("--discordtest", StringComparison.OrdinalIgnoreCase)))
        {
            string report = DiscordPresence.SelfTest();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "discordtest.txt"), report);
            Shutdown(report.Contains("ОШИБКА") ? 1 : 0);
            return;
        }

        // вывод WASAPI без звука: поток тишины в общем режиме + опрос эксклюзива (карта не захватывается)
        if (Array.Exists(e.Args, a => a.Equals("--wasapitest", StringComparison.OrdinalIgnoreCase)))
        {
            string report = WasapiOut.SelfTest();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "wasapitest.txt"), report);
            Shutdown(report.Contains("ОШИБКА") ? 1 : 0);
            return;
        }

        // движок через новый вывод при громкости 0; «excl» — ещё и прямой режим (карта на ~1 с)
        if (Array.Exists(e.Args, a => a.Equals("--outputtest", StringComparison.OrdinalIgnoreCase)))
        {
            string? file = Array.Find(e.Args, a => File.Exists(a));
            string report = SelfTest.OutputTest(AppContext.BaseDirectory,
                Array.Exists(e.Args, a => a.Equals("excl", StringComparison.OrdinalIgnoreCase)), file);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "outputtest.txt"), report);
            Shutdown(report.Contains("ОШИБКА") ? 1 : 0);
            return;
        }

        // обложки для Discord: разбор и сравнение без сети; --covertest live — ещё и настоящий поиск
        if (Array.Exists(e.Args, a => a.Equals("--covertest", StringComparison.OrdinalIgnoreCase)))
        {
            string report = CoverLookup.SelfTest(Array.Exists(e.Args, a => a.Equals("live", StringComparison.OrdinalIgnoreCase)));
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "covertest.txt"), report);
            Shutdown(report.Contains("ОШИБКА") ? 1 : 0);
            return;
        }

        // ассоциация с аудиофайлами без интерфейса; --assoctest проверяет в тестовой ветке реестра
        if (Array.Exists(e.Args, a => a.Equals("--assoctest", StringComparison.OrdinalIgnoreCase)))
        {
            string report = FileAssociation.SelfTest();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "assoctest.txt"), report);
            Shutdown(report.Contains("ОШИБКА") ? 1 : 0);
            return;
        }
        if (Array.Exists(e.Args, a => a.Equals("--register", StringComparison.OrdinalIgnoreCase)))
        {
            new FileAssociation().Register(FileAssociation.CurrentExe);
            Shutdown(0);
            return;
        }
        if (Array.Exists(e.Args, a => a.Equals("--unregister", StringComparison.OrdinalIgnoreCase)))
        {
            new FileAssociation().Unregister();
            Shutdown(0);
            return;
        }

        int folderTestIndex =Array.FindIndex(e.Args, a => a.Equals("--foldertest", StringComparison.OrdinalIgnoreCase));
        if (folderTestIndex >= 0)
        {
            string folder = folderTestIndex + 1 < e.Args.Length ? e.Args[folderTestIndex + 1] : AppContext.BaseDirectory;
            SelfTest.FolderTest(folder);
            Shutdown(0);
            return;
        }

        // --probetest <список.txt> <итог.json>: формат и теги по каждому файлу списка (сверка разбора)
        int probeTestIndex = Array.FindIndex(e.Args, a => a.Equals("--probetest", StringComparison.OrdinalIgnoreCase));
        if (probeTestIndex >= 0 && probeTestIndex + 2 < e.Args.Length)
        {
            var rows = File.ReadAllLines(e.Args[probeTestIndex + 1])
                .Where(l => l.Length > 0)
                .Select(path =>
                {
                    var f = MediaProbe.Probe(path);
                    var t = MediaProbe.ReadTags(path);
                    return new { path, f.CodecName, f.SampleRate, f.Channels, f.BitDepth, f.BitRate, f.Duration, f.Label, t.Title, t.Artist, t.Album };
                })
                .ToList();
            File.WriteAllText(e.Args[probeTestIndex + 2], System.Text.Json.JsonSerializer.Serialize(rows,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Shutdown(0);
            return;
        }

        int loadTestIndex = Array.FindIndex(e.Args, a => a.Equals("--loadtest", StringComparison.OrdinalIgnoreCase));
        if (loadTestIndex >= 0 && loadTestIndex + 1 < e.Args.Length)
        {
            Shutdown(SelfTest.LoadTest(e.Args[loadTestIndex + 1]));
            return;
        }

        int playTestIndex = Array.FindIndex(e.Args, a => a.Equals("--playtest", StringComparison.OrdinalIgnoreCase));
        if (playTestIndex >= 0)
        {
            string? file = playTestIndex + 1 < e.Args.Length && !e.Args[playTestIndex + 1].StartsWith("--")
                ? e.Args[playTestIndex + 1] : null;
            int code = SelfTest.PlayTest(AppContext.BaseDirectory, file, seconds: 1.5);
            Shutdown(code);
            return;
        }

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) ShowError(ex);
        };
        base.OnStartup(e);

        // файлы из командной строки (в том числе перетащенные на значок exe)
        var files = Array.FindAll(e.Args, a =>
            !a.StartsWith("--", StringComparison.Ordinal) &&
            File.Exists(a) && Hoditman.PC.MainWindow.LooksLikeAudio(a));

        // отдельный файл состояния (чтобы автотесты не трогали настройки пользователя)
        int sessionIndex = Array.FindIndex(e.Args, a => a.Equals("--session", StringComparison.OrdinalIgnoreCase));
        if (sessionIndex >= 0 && sessionIndex + 1 < e.Args.Length)
            Hoditman.PC.MainWindow.OverrideSessionPath(e.Args[sessionIndex + 1]);

        // одна копия плеера: если он уже запущен, второй запуск просто передаёт файлы ему
        if (!TryBecomeFirstInstance(files))
        {
            Shutdown(0);
            return;
        }

        StartupTrace.Mark("OnStartup");
        FFTools.Warmup();                       // встроенный ffmpeg распаковывается в фоне (только первый запуск)
        var window = new MainWindow(files);
        StartupTrace.Mark("MainWindow создан");
        MainWindow = window;

        // снимки экрана делаются без звука: --shot или --mute
        if (Array.Exists(e.Args, a => a.Equals("--mute", StringComparison.OrdinalIgnoreCase) ||
                                      a.Equals("--shot", StringComparison.OrdinalIgnoreCase)))
        {
            window.ForceSilent = true;
            Hoditman.PC.WindowMotion.Disabled = true;
            window.EngineForDiagnostics.Volume = 0;
        }
        window.Show();
        StartupTrace.Mark("Show");
        // снимок развёрнутого окна: --maximize (рядом со снимком пишутся границы окна и рабочей области)
        if (Array.Exists(e.Args, a => a.Equals("--maximize", StringComparison.OrdinalIgnoreCase)))
            window.WindowState = WindowState.Maximized;
        StartDropListener(window);

        // автотест интерфейса: через N секунд записать состояние движка и закрыться
        int uiTestIndex = Array.FindIndex(e.Args, a => a.Equals("--uitest", StringComparison.OrdinalIgnoreCase));
        if (uiTestIndex >= 0)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                string prepare = await window.PrepareForUiTestAsync();
                var engine = window.EngineForDiagnostics;
                string navigationResult = window.NavigationForTest();
                string soundResult = window.SoundWindowForTest();
                string report =
                    $"окно открыто, трек='{window.UiStatus}'{Environment.NewLine}" +
                    prepare + Environment.NewLine +
                    navigationResult + Environment.NewLine + soundResult + Environment.NewLine +
                    $"движок: позиция {engine.PositionSeconds:F2} с, IsPlaying={engine.IsPlaying}, " +
                    $"блоков {engine.BlocksProcessed}, пик {(engine.LastBlockPeak > 0.001 ? "есть" : "ТИШИНА")} {engine.LastBlockPeak:F3}, " +
                    $"ошибка={engine.LastError ?? "нет"}";
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hoditman-player-uitest.txt"), report);
                Shutdown(engine.LastBlockPeak > 0.001 ? 0 : 1);
            };
            timer.Start();
        }

        // отладка клика по полосе перемотки: --seeklog <файл> (окно поверх остальных)
        int seekLogIndex = Array.FindIndex(e.Args, a => a.Equals("--seeklog", StringComparison.OrdinalIgnoreCase));
        if (seekLogIndex >= 0 && seekLogIndex + 1 < e.Args.Length)
        {
            window.EnableSeekLog(e.Args[seekLogIndex + 1]);
            var logTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            logTimer.Tick += (_, _) =>
            {
                logTimer.Stop();
                window.Topmost = true;
                window.Activate();
            };
            logTimer.Start();
        }

        // открыть меню и оставить окно на экране (для внешнего снимка): --menu
        if (Array.Exists(e.Args, a => a.Equals("--menu", StringComparison.OrdinalIgnoreCase)))
        {
            var menuTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            menuTimer.Tick += (_, _) =>
            {
                menuTimer.Stop();
                window.Topmost = true;          // чтобы окно попало на снимок экрана
                window.Activate();
                if (Array.Exists(e.Args, a => a.Equals("--sound", StringComparison.OrdinalIgnoreCase)))
                    window.OpenSoundWindowForTest();
                else
                    window.ShowMenuForTest();
            };
            menuTimer.Start();
        }

        // жесты, полёт обложки и кассета на всё окно — без мыши и звука, кадры в папку
        int gestureIndex = Array.FindIndex(e.Args, a => a.Equals("--gesturetest", StringComparison.OrdinalIgnoreCase));
        if (gestureIndex >= 0 && gestureIndex + 1 < e.Args.Length)
        {
            string folder = e.Args[gestureIndex + 1];
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                int code = 1;
                try { code = await window.GestureTestAsync(folder); }
                catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "gestures.txt"), "[ОШИБКА] " + ex); }
                Shutdown(code);
            });
        }

        // стык треков и сведение: звук до эффектов сверяется с идеалом, динамик молчит
        int joinIndex = Array.FindIndex(e.Args, a => a.Equals("--jointest", StringComparison.OrdinalIgnoreCase));
        if (joinIndex >= 0 && joinIndex + 1 < e.Args.Length)
        {
            string folder = e.Args[joinIndex + 1];
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                int code = 1;
                try { code = await window.JoinTestAsync(folder); }
                catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "join.txt"), "[ОШИБКА] " + ex); }
                Shutdown(code);
            });
        }

        // снимки для README, без звука
        int shotsIndex = Array.FindIndex(e.Args, a => a.Equals("--shots", StringComparison.OrdinalIgnoreCase));
        if (shotsIndex >= 0 && shotsIndex + 1 < e.Args.Length)
        {
            string folder = e.Args[shotsIndex + 1];
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                try { await window.ShotsAsync(folder); }
                catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "error.txt"), ex.ToString()); }
                Shutdown(0);
            });
        }

        // тексты песен: караоке, обычный, без текста — без звука, снимки и отчёт в папку
        int lyricsIndex = Array.FindIndex(e.Args, a => a.Equals("--lyricstest", StringComparison.OrdinalIgnoreCase));
        if (lyricsIndex >= 0 && lyricsIndex + 1 < e.Args.Length)
        {
            string folder = e.Args[lyricsIndex + 1];
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                int code = 1;
                try { code = await window.LyricsTestAsync(folder); }
                catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "lyrics.txt"), "[ОШИБКА] " + ex); }
                Shutdown(code);
            });
        }

        // снимок окна для визуальной проверки: --shot <файл.png> [--cassette] [--queue]
        int shotIndex = Array.FindIndex(e.Args, a => a.Equals("--shot", StringComparison.OrdinalIgnoreCase));
        if (shotIndex >= 0 && shotIndex + 1 < e.Args.Length)
        {
            string shotPath = e.Args[shotIndex + 1];
            bool cassette = Array.Exists(e.Args, a => a.Equals("--cassette", StringComparison.OrdinalIgnoreCase));
            bool queue = Array.Exists(e.Args, a => a.Equals("--queue", StringComparison.OrdinalIgnoreCase));
            bool volume = Array.Exists(e.Args, a => a.Equals("--volume", StringComparison.OrdinalIgnoreCase));
            bool sound = Array.Exists(e.Args, a => a.Equals("--soundshot", StringComparison.OrdinalIgnoreCase));
            bool settings = Array.Exists(e.Args, a => a.Equals("--settingsshot", StringComparison.OrdinalIgnoreCase));
            int libraryIndex = Array.FindIndex(e.Args, a => a.Equals("--library", StringComparison.OrdinalIgnoreCase));
            int libraryTab = libraryIndex >= 0 && libraryIndex + 1 < e.Args.Length && int.TryParse(e.Args[libraryIndex + 1], out int t) ? t : 0;

            var shotTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            shotTimer.Tick += async (_, _) =>
            {
                shotTimer.Stop();
                try
                {
                    bool drop = Array.Exists(e.Args, a => a.Equals("--droptest", StringComparison.OrdinalIgnoreCase));
                    if (drop) window.ShowDropHintForTest();
                    else if (queue) window.ShowQueueForTest();
                    else if (cassette) window.ShowCassetteForTest();
                    else if (libraryIndex >= 0)
                    {
                        window.ShowLibraryForTest(libraryTab);
                        int searchIndex = Array.FindIndex(e.Args, a => a.Equals("--search", StringComparison.OrdinalIgnoreCase));
                        if (searchIndex >= 0 && searchIndex + 1 < e.Args.Length) window.SearchForTest(e.Args[searchIndex + 1]);
                    }
                    else if (volume) window.ShowVolumeForTest();
                    window.UpdateLayout();
                    int rxtIndex = Array.FindIndex(e.Args, a => a.Equals("--rxtshot", StringComparison.OrdinalIgnoreCase));
                    if (rxtIndex >= 0)
                        window.SnapshotRxtWindow(shotPath,
                            rxtIndex + 1 < e.Args.Length && int.TryParse(e.Args[rxtIndex + 1], out int vp) ? vp : 0);
                    else if (Array.FindIndex(e.Args, a => a is "--headphones" or "--catalog") is >= 0 and var hp && hp + 1 < e.Args.Length)
                        await window.SnapshotHeadphonesAsync(shotPath, e.Args[hp + 1], e.Args[hp] == "--catalog");
                    else if (sound) window.SnapshotSoundWindow(shotPath);
                    else if (settings) window.SnapshotSettingsWindow(shotPath);
                    else window.Snapshot(shotPath);
                    System.IO.File.WriteAllText(shotPath + ".bounds.txt",
                            $"окно {window.Left:F0},{window.Top:F0} {window.ActualWidth:F0}×{window.ActualHeight:F0}; " +
                            $"рабочая область {SystemParameters.WorkArea}");
                    if (Hoditman.PC.MainWindow.SessionLoadError is { } err)
                        System.IO.File.WriteAllText(shotPath + ".session.txt", err);
                }
                catch (Exception ex)
                {
                    System.IO.File.AppendAllText(
                        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hoditman-player-crash.log"),
                        $"shot failed: {ex}{Environment.NewLine}");
                }
                Shutdown(0);
            };
            shotTimer.Start();
        }
    }

    /// <summary>Цвет акцента во всём плеере, сразу: кисти в ресурсах подключены как DynamicResource.</summary>
    public static void SetAccent(string? key)
    {
        uint rgb = Hoditman.Core.Library.AccentTheme.Rgb(key);
        var resources = Current.Resources;
        foreach (string name in System.Linq.Enumerable.ToArray(System.Linq.Enumerable.OfType<string>(resources.Keys)))
        {
            if (!name.StartsWith("Accent", StringComparison.Ordinal)) continue;
            string tail = name["Accent".Length..];
            byte alpha = tail.Length == 0 ? (byte)255 : tail == "Dim" ? (byte)0x66 : Convert.ToByte(tail, 16);
            var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            resources[name] = brush;
        }
    }

    // ─── одна копия плеера и передача файлов работающему окну ───────────────
#if DEBUG
    // Debug-сборка живёт отдельно от Release: свой mutex и своё событие, иначе запуск
    // Debug при открытом Release молча передавал бы файлы в Release и закрывался.
    private const string SingleInstanceMutex = @"Local\HoditmanPlayer.Debug.SingleInstance";
    private const string DropEventName = @"Local\HoditmanPlayer.Debug.DropFiles";
#else
    private const string SingleInstanceMutex = @"Local\HoditmanPlayer.SingleInstance";
    private const string DropEventName = @"Local\HoditmanPlayer.DropFiles";
#endif

    private Mutex? _instanceMutex;
    private EventWaitHandle? _dropEvent;
    private volatile bool _dropListenerStop;

    /// <summary>Файл-порталь: сюда второй запуск пишет пути, которые надо открыть.</summary>
    private static string DropFilePath
    {
        get
        {
            string? dir = Path.GetDirectoryName(Hoditman.PC.MainWindow.SessionPath);
            return Path.Combine(dir ?? AppContext.BaseDirectory, "pending-drop.txt");
        }
    }

    /// <summary>true — мы первая копия; false — файлы передали работающей и надо выйти.</summary>
    private bool TryBecomeFirstInstance(string[] files)
    {
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutex, out bool isFirst);
            if (isFirst) return true;

            _instanceMutex.Dispose();
            _instanceMutex = null;
            if (files.Length > 0) ForwardToRunningInstance(files);
            return false;
        }
        catch (Exception)
        {
            // именованные объекты недоступны — работаем как обычная копия
            return true;
        }
    }

    private static void ForwardToRunningInstance(string[] files)
    {
        try
        {
            File.WriteAllLines(DropFilePath, files);
            using var ready = EventWaitHandle.OpenExisting(DropEventName);
            ready.Set();
        }
        catch (Exception)
        {
            // работающая копия не отвечает — ничего не ломаем, просто выходим
        }
    }

    /// <summary>Слушаем сигнал «пришли файлы» и открываем их в работающем окне.</summary>
    private void StartDropListener(MainWindow window)
    {
        try
        {
            _dropEvent = new EventWaitHandle(false, EventResetMode.AutoReset, DropEventName);
        }
        catch (Exception)
        {
            return;
        }

        var thread = new Thread(() =>
        {
            while (!_dropListenerStop)
            {
                bool signalled;
                try { signalled = _dropEvent.WaitOne(300); }
                catch (Exception) { return; }
                if (!signalled) continue;

                try
                {
                    if (!File.Exists(DropFilePath)) continue;
                    string[] paths = File.ReadAllLines(DropFilePath).Where(p => p.Length > 0).ToArray();
                    File.Delete(DropFilePath);
                    if (paths.Length == 0) continue;
                    window.Dispatcher.Invoke(() => window.OpenFiles(paths));
                }
                catch (Exception) { }
            }
        })
        {
            IsBackground = true,
            Name = "hoditman-drop-listener"
        };
        thread.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _dropListenerStop = true;
        try { _instanceMutex?.ReleaseMutex(); } catch (Exception) { }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private void OnUnhandled(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ShowError(e.Exception);
        e.Handled = true;
    }

    private static void ShowError(Exception ex)
    {
        try
        {
            string log = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hoditman-player-crash.log");
            System.IO.File.AppendAllText(log, $"{DateTime.Now:u}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
            MessageBox.Show($"{ex.Message}{Environment.NewLine}{Environment.NewLine}{Loc.F("error_details", log)}",
                Loc.T("error_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception) { }
    }
}
