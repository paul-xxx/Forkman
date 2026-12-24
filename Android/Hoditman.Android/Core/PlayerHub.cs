using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Hoditman.Core.Streams;
using System.Threading.Tasks;
using Hoditman.Core.Sound;
using Hoditman.Droid.Audio;

namespace Hoditman.Droid.Core;

/// <summary>
/// Одна точка состояния плеера — то, чем в Windows-версии были <c>MainWindow</c> + <c>PlayerEngine</c>.
/// Здесь живут движок, настройки звука, библиотека, очередь, громкость, повтор и перемешивание,
/// сессия (продолжение с того же места). Экраны только читают состояние и вызывают методы.
/// </summary>
public sealed class PlayerHub
{
    public static PlayerHub Instance { get; } = new();

    private PlayerHub() { }

    public AudioEngine Engine { get; } = new();
    public SoundSettings Sound { get; private set; } = new();
    public PlayerSettings Settings { get; set; } = new();

    // ─── библиотека ──────────────────────────────────────────────────────────
    private readonly Dictionary<string, LibraryTrack> _byUri = new(StringComparer.Ordinal);
    public List<LibraryTrack> Library { get; private set; } = new();
    public List<LibraryTrack> SortedTracks { get; private set; } = new();
    public List<LibraryGroup> Albums { get; private set; } = new();
    public List<LibraryGroup> Artists { get; private set; } = new();
    public List<LibraryGroup> Folders { get; private set; } = new();
    public HashSet<string> Favorites { get; } = new(StringComparer.Ordinal);
    /// <summary>Деревья SAF, добавленные пользователем (content://…/tree/…).</summary>
    public List<string> LibraryTrees { get; } = new();
    public List<string> ExcludedFolders { get; } = new();
    /// <summary>Скрытые папки: треки в них и во всех вложенных не показываются в библиотеке.</summary>
    public HashSet<string> HiddenFolders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string LibraryScanStatus { get; private set; } = "";
    public bool IsScanning { get; private set; }

    // ─── свой порядок ────────────────────────────────────────────────────────
    /// <summary>Альбомы, где треки переставили руками: ключ альбома → адреса треков по порядку.</summary>
    public Dictionary<string, List<string>> AlbumOrders { get; private set; } = new(StringComparer.Ordinal);

    /// <param name="shown">Треки в том порядке, в каком их видел палец: пока строку держали, библиотека могла пересобраться.</param>
    public void MoveInAlbum(string key, IEnumerable<LibraryTrack> shown, int from, int to)
    {
        int none = -1;
        var order = shown.Select(t => t.Uri).ToList();
        Hoditman.Core.Library.AlbumOrder.Move(order, from, to, ref none);
        AlbumOrders[key] = order;
        SortAlbumAgain(key);
        SaveSession();
    }

    private void SortAlbumAgain(string key)
    {
        if (Albums.FirstOrDefault(a => a.Key == key) is not { } album) return;
        var sorted = LibraryGrouping.SortAlbum(album.Tracks.ToList(), AlbumOrders.GetValueOrDefault(key));
        album.Tracks.Clear();
        album.Tracks.AddRange(sorted);
    }

    /// <summary>Вернуть альбому порядок по номерам из тегов.</summary>
    public void ResetAlbumOrder(LibraryGroup album)
    {
        if (!AlbumOrders.Remove(album.Key)) return;
        SortAlbumAgain(album.Key);
        SaveSession();
    }

    public void MoveInQueue(int from, int to)
    {
        int current = CurrentIndex;
        var queue = Queue.ToList();
        Hoditman.Core.Library.AlbumOrder.Move(queue, from, to, ref current);
        Queue = queue;
        CurrentIndex = current;
        if (_pendingLoad is { } next)                   // трек ещё открывается: он тоже мог сдвинуться
        {
            int index = next.Index;
            Hoditman.Core.Library.AlbumOrder.Move(Enumerable.Range(0, queue.Count).ToList(), from, to, ref index);
            _pendingLoad = (index, next.Play);
        }
        QueueChanged?.Invoke(this, EventArgs.Empty);
        SaveSession();
    }

    // ─── очередь ─────────────────────────────────────────────────────────────
    public List<LibraryTrack> Queue { get; private set; } = new();
    public int CurrentIndex { get; private set; } = -1;
    public LibraryTrack? Current => CurrentIndex >= 0 && CurrentIndex < Queue.Count ? Queue[CurrentIndex] : null;

    public string? CoverPath { get; private set; }
    public string TagTitle { get; private set; } = "";
    public string TagArtist { get; private set; } = "";
    public string TagAlbum { get; private set; } = "";
    public string HfxDescription { get; private set; } = "";
    public string StatusLine { get; private set; } = "";

    public RepeatMode Repeat { get; private set; } = RepeatMode.Off;
    public bool Shuffle { get; private set; }
    public double Volume { get; private set; } = 95;
    public bool Muted { get; private set; }
    public bool CassetteScreen { get; private set; }

    public bool IsPlaying => Engine.IsPlaying;
    public double Position => Engine.PositionSeconds;
    public double Duration => Engine.Duration;

    // ─── события для экранов ─────────────────────────────────────────────────
    public event EventHandler? TrackChanged;
    public event EventHandler? StateChanged;
    public event EventHandler? PositionChanged;
    public event EventHandler? LibraryChanged;
    public event EventHandler? QueueChanged;
    public event EventHandler? EffectsChanged;
    public event EventHandler? StatusChanged;
    /// <summary>Перемотка пользователем (для MediaSession: позиция в шторке прыгает только тогда).</summary>
    public event EventHandler? Seeked;

    private readonly Random _random = new();
    private bool _loading;
    private (int Index, bool Play)? _pendingLoad;
    private CancellationTokenSource? _saveCts;

    // ─── инициализация ───────────────────────────────────────────────────────
    public void Init(Android.Content.Context context)
    {
        var session = SessionStore.Load();
        if (session?.Settings is not null) Settings = session.Settings;
        Sound = session?.Sound ?? new SoundSettings();

        Engine.Wear.Load(Path.Combine(Files.BaseDir, "wear.json"));
        LoadEffectData();
        Engine.Settings = Sound;
        Engine.Volume = Muted ? 0 : Math.Pow(Volume / 100.0, 2);
        ApplySound();

        Engine.PositionChanged += (_, _) => PositionChanged?.Invoke(this, EventArgs.Empty);
        Engine.StateChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
        // конец трека приходит из звукового потока: дальше всё делаем в главном потоке,
        // как Dispatcher.InvokeAsync(OnTrackEnded) в Windows-плеере
        var main = new Android.OS.Handler(Android.OS.Looper.MainLooper!);
        Engine.Ended += (_, _) => main.Post(OnTrackEnded);
        Engine.RadioChanged += () => main.Post(OnRadio);
        Engine.Advanced += feed => main.Post(() => OnAdvanced(feed));
        Engine.SetJoin(Settings.Join, Settings.CrossfadeSeconds);
        Engine.Wear.ScarsEnabled = Settings.ShakeChews || Settings.ReelTouch;
        Hoditman.Core.Cassette.CassetteChoice.Maker = Settings.CassetteMaker;
        Hoditman.Core.Cassette.CassetteChoice.Pinned = Hoditman.Core.Cassette.CassetteChoice.ByName(Settings.PinnedCassette);
        // следующий трек готовится и при выключенном экране: такт — от самого звука, раз в полсекунды
        Engine.PositionChanged += (_, _) =>
        {
            long now = System.Environment.TickCount64;
            if (now - _planned < 500) return;
            _planned = now;
            main.Post(PlanNext);
        };

        if (session is not null) RestoreFrom(session);
    }

    /// <summary>Данные из прошивки: Vinyl CSV, модель HFX, отклики RXT.</summary>
    private void LoadEffectData()
    {
        try
        {
            using var csv = Assets.Open("data/vinyl_types.csv");
            if (csv is not null)
            {
                using var reader = new StreamReader(csv);
                Engine.Chain.Vinyl.LoadCsv(reader);
            }
        }
        catch (Exception ex) { Files.Log("vinyl csv: " + ex.Message); }

        try
        {
            var bin = Assets.ReadAll("data/hfx_net.bin");
            if (bin is not null)
            {
                Engine.Chain.Hfx.LoadModel(bin, Assets.ReadAll("data/hfx_net.cfg") ?? new byte[20]);
                Engine.Chain.Hfx.SetMode(HfxProcessor.Mode.NetModel);
            }
        }
        catch (Exception ex) { Files.Log("hfx model: " + ex.Message); }

        try
        {
            var rxt = Assets.ReadAll("data/rxt_rooms.bin");
            if (rxt is not null) Engine.Chain.Rxt.Load(rxt);
        }
        catch (Exception ex) { Files.Log("rxt: " + ex.Message); }

        try { HfxDescription = Engine.Chain.Hfx.Describe(); }
        catch (Exception) { HfxDescription = ""; }
    }

    private void RestoreFrom(SessionState session)
    {
        Volume = Math.Clamp(session.Volume, 0, 100);
        Muted = session.Muted;
        CassetteScreen = session.CassetteScreen;
        Repeat = Enum.TryParse<RepeatMode>(session.Repeat, true, out var repeat) ? repeat : RepeatMode.Off;
        Shuffle = session.Shuffle;
        Favorites.Clear();
        foreach (var uri in session.Favorites) Favorites.Add(uri);
        Streams = session.Streams ?? new List<RadioStation>();
        AlbumOrders = new Dictionary<string, List<string>>(session.AlbumOrders, StringComparer.Ordinal);
        LibraryTrees.Clear();
        foreach (var tree in session.LibraryFolders) LibraryTrees.Add(tree);
        ExcludedFolders.Clear();
        foreach (var folder in session.ExcludedFolders) ExcludedFolders.Add(folder);
        HiddenFolders.Clear();
        foreach (var folder in session.HiddenFolders ?? new List<string>()) HiddenFolders.Add(folder);

        Engine.Settings = Sound;
        Engine.Volume = Muted ? 0 : Math.Pow(Volume / 100.0, 2);
    }

    /// <summary>Восстановление библиотеки и очереди после запуска (в фоне).</summary>
    public async Task RestoreAsync()
    {
        try { await RestoreCoreAsync(); }
        finally { _restored = true; }
    }

    /// <summary>Прошлая очередь прочитана: до этого сохранять сессию нельзя — затёрли бы её пустой.</summary>
    private volatile bool _restored;

    private async Task RestoreCoreAsync()
    {
        var session = SessionStore.Load();
        if (session is null) { SetStatus(Tr.S(Resource.String.status_add_music)); return; }

        // 1) библиотека: MediaStore + выбранные деревья SAF (теги и обложки — следом, в фоне)
        var library = RescanAsync(Tr.S(Resource.String.status_restoring), reuse: true);
        await Task.WhenAny(library, _listed.Task);

        // 2) очередь
        var queue = new List<LibraryTrack>();
        foreach (var uri in session.Queue)
        {
            var track = _byUri.TryGetValue(uri, out var known) ? known : MakeTrackFromUri(uri);
            if (track is not null) queue.Add(track);
        }
        if (queue.Count == 0 && session.Track is { } single)
        {
            var track = _byUri.TryGetValue(single, out var known) ? known : MakeTrackFromUri(single);
            if (track is not null) queue.Add(track);
        }
        Queue = queue;
        QueueChanged?.Invoke(this, EventArgs.Empty);

        if (Queue.Count == 0) { SetStatus(Tr.S(Resource.String.status_queue_empty)); return; }

        bool resume = Settings.ResumePosition;
        int index = resume && session.Track is not null
            ? Queue.FindIndex(t => string.Equals(t.Uri, session.Track, StringComparison.Ordinal))
            : 0;
        if (index < 0) index = 0;

        if (!await LoadIndexAsync(index, play: false)) return;
        if (resume && session.Position > 1 && Engine.Duration > 0)
            Engine.SetPositionWhilePaused(session.Position);
        if (Settings.AutoPlay && !Engine.IsPlaying && (Current is not { IsStream: true } || Settings.Network)) TogglePlay(forcePlay: true);
    }

    // ─── потоки ──────────────────────────────────────────────────────────────
    public List<RadioStation> Streams { get; private set; } = new();
    private readonly Dictionary<string, LibraryTrack> _streamTracks = new(StringComparer.Ordinal);

    /// <summary>Поток просит сеть впервые: экран спрашивает и, если можно, зовёт переданное продолжение.</summary>
    public event Action<Action>? NetworkNeeded;
    /// <summary>Станция не ответила.</summary>
    public event Action<string>? StreamFailed;

    public List<LibraryTrack> StreamTracks() => Streams.Select(s => StreamTrack(s.Url)).ToList();

    private LibraryTrack StreamTrack(string url)
    {
        if (_streamTracks.TryGetValue(url, out var known)) return known;
        var track = new LibraryTrack { Uri = url, FileName = url, HasTags = true };
        _streamTracks[url] = track;
        Fill(track, Streams.Find(s => s.Url == url));
        return track;
    }

    private static void Fill(LibraryTrack track, RadioStation? station)
    {
        track.Title = station is { Name.Length: > 0 } ? station.Name : RadioLink.HostOf(track.Uri);
        track.Kind = station?.Line ?? "";
        track.BitRate = (station?.Kbps ?? 0) * 1000;
    }

    /// <summary>Добавить ссылку (уже проверенную <see cref="RadioLink.Clean"/>); к сети это не обращается.</summary>
    public void AddStream(string url, string name)
    {
        if (Streams.Find(s => s.Url == url) is not { } station) Streams.Add(station = new RadioStation { Url = url });
        RenameStream(station, name);
    }

    public void RenameStream(RadioStation station, string name)
    {
        name = name.Trim();
        station.Named = name.Length > 0;
        if (name.Length > 0) station.Name = name;
        Fill(StreamTrack(station.Url), station);
        SaveSession();
    }

    public void RemoveStream(string url)
    {
        Streams.RemoveAll(s => s.Url == url);
        SaveSession();
    }

    /// <summary>Можно ли играть этот трек прямо сейчас: поток без разрешения на сеть сначала спрашивает.</summary>
    private bool AskNetwork(LibraryTrack? track, Action then)
    {
        if (track is not { IsStream: true } || Settings.Network) return false;
        NetworkNeeded?.Invoke(() => { Settings.Network = true; SaveSession(); then(); });
        return true;
    }

    private void OnRadio()
    {
        if (Engine.Radio is not { } radio || _loading || Current is not { } track || track.Uri != radio.Url) return;
        if (Streams.Find(s => s.Url == radio.Url) is { } station
            && ((!station.Named && radio.Name.Length > 0 && radio.Name != station.Name) || (radio.Codec.Length > 0 && radio.Codec != station.Codec) || (radio.Kbps > 0 && radio.Kbps != station.Kbps)))
        {
            if (!station.Named && radio.Name.Length > 0) station.Name = radio.Name;
            if (radio.Codec.Length > 0) station.Codec = radio.Codec;
            if (radio.Kbps > 0) station.Kbps = radio.Kbps;
            Fill(track, station);
            SaveSessionDelayed();
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        ShowRadio(track, radio);
        TrackChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Песня и исполнитель, если станция их сообщает, иначе её имя; пока связи нет — об этом.</summary>
    private void ShowRadio(LibraryTrack track, LiveRadio radio)
    {
        var (artist, title) = RadioLink.Split(radio.Song);
        TagTitle = title.Length > 0 ? title : track.Title;
        TagArtist = title.Length == 0 ? "" : artist.Length > 0 ? artist : track.Title;
        TagAlbum = artist.Length > 0 ? track.Title : "";
        if (radio.State == LiveState.Connecting) TagArtist = Tr.S(Resource.String.stream_connecting);
        else if (radio.State == LiveState.Failed) TagArtist = Tr.S(Resource.String.stream_failed);
    }

    private LibraryTrack? MakeTrackFromUri(string uri)
    {
        if (RadioLink.Is(uri)) return StreamTrack(uri);
        try
        {
            var parsed = Android.Net.Uri.Parse(uri);
            if (parsed is null) return null;
            var track = new LibraryTrack
            {
                Uri = uri,
                FileName = Path.GetFileName(parsed.Path ?? uri),
                Folder = parsed.Path is null ? "" : (Path.GetDirectoryName(parsed.Path) ?? ""),
                Kind = ""
            };
            TagCache.Apply(track);
            _byUri[uri] = track;
            return track;
        }
        catch (Exception) { return null; }
    }

    // ─── сканирование библиотеки ─────────────────────────────────────────────
    private List<LibraryTrack> ScanAll()
    {
        var tracks = new List<LibraryTrack>();
        // MediaStore — вся музыка телефона
        try { tracks.AddRange(LibraryScanner.ScanMediaStore()); }
        catch (Exception ex) { Files.Log("scan mediastore: " + ex.Message); }

        // выбранные деревья SAF
        foreach (var tree in LibraryTrees.ToList())
        {
            try
            {
                var uri = Android.Net.Uri.Parse(tree);
                if (uri is null) continue;
                tracks.AddRange(LibraryScanner.ScanTree(uri, ExcludedFolders));
            }
            catch (Exception ex) { Files.Log("scan tree: " + ex.Message); }
        }

        // убираем дубли (один файл мог прийти и из MediaStore, и из папки)
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<LibraryTrack>();
        foreach (var track in tracks)
        {
            if (!seen.Add(track.Uri)) continue;
            TagCache.Apply(track);
            unique.Add(track);
            if (unique.Count >= 20000) break;
        }
        return unique;
    }

    /// <summary>Обновить библиотеку (после сканирования) и пересобрать группы.</summary>
    public void SetLibrary(List<LibraryTrack> tracks)
    {
        var list = new List<LibraryTrack>();
        var known = new Dictionary<string, LibraryTrack>(_byUri, StringComparer.Ordinal);
        _byUri.Clear();
        foreach (var track in tracks)
        {
            // объект трека новый, а найденная раньше обложка — та же
            if (track.Cover is null && known.TryGetValue(track.Uri, out var old)) track.Cover = old.Cover;
            _byUri[track.Uri] = track;
            list.Add(track);
        }
        Library = list;
        // пересканирование создаёт новые объекты треков: очередь переводим на них (по адресу файла),
        // иначе «играет сейчас» в списках и свежие теги/обложки не совпадали бы с очередью
        if (Queue.Count > 0)
        {
            Queue = Queue.Select(t => _byUri.TryGetValue(t.Uri, out var fresh) ? fresh : t).ToList();
            if (Current is { } current)
            {
                foreach (var t in Queue) t.IsCurrent = false;
                current.IsCurrent = true;
            }
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }
        RebuildGroups();
    }

    /// <summary>Тот же трек (один файл), даже если объект пересоздан сканированием.</summary>
    public static bool SameTrack(LibraryTrack? a, LibraryTrack? b)
        => a is not null && b is not null && string.Equals(a.Uri, b.Uri, StringComparison.Ordinal);

    /// <summary>Трек виден в библиотеке: его папка не скрыта и не лежит внутри скрытой.</summary>
    public bool IsVisible(LibraryTrack track) => !IsFolderHidden(track.Folder);

    public bool IsFolderHidden(string folder)
    {
        if (HiddenFolders.Count == 0 || string.IsNullOrEmpty(folder)) return false;
        foreach (var hidden in HiddenFolders)
        {
            if (folder.Equals(hidden, StringComparison.OrdinalIgnoreCase)) return true;
            if (folder.Length > hidden.Length && folder[hidden.Length] == '/'
                && folder.StartsWith(hidden, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Показать / скрыть папку (со всем, что внутри) и пересобрать вкладки.</summary>
    public void SetFolderHidden(string folder, bool hidden)
    {
        bool changed = hidden ? HiddenFolders.Add(folder) : HiddenFolders.Remove(folder);
        if (!hidden)
        {
            // включили папку — включаются и вложенные, скрытые раньше по отдельности
            changed |= HiddenFolders.RemoveWhere(h => h.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)) > 0;
        }
        if (!changed) return;
        RebuildGroups();
        SaveSession();
    }

    public void ShowAllFolders()
    {
        if (HiddenFolders.Count == 0) return;
        HiddenFolders.Clear();
        RebuildGroups();
        SaveSession();
    }

    /// <summary>Язык сменился: названия групп («Без альбома», «Неизвестный исполнитель») пересобираются.</summary>
    public void Relocalize() => RebuildGroups();

    private void RebuildGroups()
    {
        var visible = Library.Where(IsVisible).ToList();
        SortedTracks = visible.OrderBy(t => string.IsNullOrEmpty(t.Title) ? t.FileName : t.Title,
            StringComparer.CurrentCultureIgnoreCase).ToList();
        Albums = LibraryGrouping.Albums(visible, AlbumOrders);
        Artists = LibraryGrouping.Artists(visible);
        Folders = LibraryGrouping.Folders(visible);
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Сканирование медиатеки по запросу (кнопка «Библиотека»).</summary>
    public Task RescanAsync() => RescanAsync(Tr.S(Resource.String.status_scanning), reuse: false);

    /// <summary>Список треков готов хотя бы раз (теги и обложки могут ещё догружаться).</summary>
    private readonly TaskCompletionSource _listed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _scan;

    /// <summary>
    /// Одно сканирование за раз. При запуске его просят сразу двое (окно и восстановление сессии);
    /// раньше они шли параллельно, и второй список треков вставал на место первого уже без
    /// обложек — они появлялись, только когда трек включали.
    /// </summary>
    private Task RescanAsync(string status, bool reuse)
    {
        // приходит только из главного потока: проверка и запуск не перебиваются
        if (_scan is { IsCompleted: false } running) return running;
        if (reuse && _scan is not null && Library.Count > 0) return Task.CompletedTask;
        return _scan = ScanCoreAsync(status);
    }

    private async Task ScanCoreAsync(string status)
    {
        IsScanning = true;
        LibraryScanStatus = status;
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            var tracks = await Task.Run(() => ScanAll());
            SetLibrary(tracks);
            _listed.TrySetResult();
            await StartTagScanAsync();
            await StartCoverScanAsync();
            SetStatus(Tr.F(Resource.String.status_library_count, Tr.Tracks(Library.Count)));
        }
        catch (Exception ex) { SetStatus(Tr.F(Resource.String.status_scan_error, ex.Message)); }
        finally
        {
            _listed.TrySetResult();
            IsScanning = false;
            LibraryScanStatus = "";
            LibraryChanged?.Invoke(this, EventArgs.Empty);
            SaveSession();
        }
    }

    /// <summary>Добавить дерево SAF в библиотеку и просканировать его.</summary>
    public async Task AddTreeAsync(Android.Net.Uri treeUri)
    {
        string key = treeUri.ToString()!;
        if (!LibraryTrees.Contains(key)) LibraryTrees.Add(key);
        ExcludedFolders.Clear();
        if (_scan is { IsCompleted: false } running) await running;   // идущий скан новой папки не знает
        await RescanAsync();
    }

    public void RemoveFolder(string folder)
    {
        var scope = new[] { folder };
        Library = Library.Where(t => !IsUnder(t.Folder, scope)).ToList();
        LibraryTrees.RemoveAll(tree => string.Equals(tree, folder, StringComparison.Ordinal));
        if (!ExcludedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) ExcludedFolders.Add(folder);
        SetLibrary(Library);
        SaveSession();
    }

    public void ClearLibrary()
    {
        LibraryTrees.Clear();
        ExcludedFolders.Clear();
        SetLibrary(new List<LibraryTrack>());
        SaveSession();
    }

    private static bool IsUnder(string path, IEnumerable<string> roots)
    {
        foreach (var root in roots)
        {
            string trimmed = root.TrimEnd('/', '\\');
            if (path.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(trimmed + "/", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Теги в фоне: у SAF-треков их нет, читаем MediaMetadataRetriever по очереди.</summary>
    private async Task StartTagScanAsync()
    {
        if (!Settings.ScanTags) return;
        var todo = Library.Where(t => !t.HasTags).ToList();
        if (todo.Count == 0) return;
        await Task.Run(() =>
        {
            int done = 0;
            foreach (var track in todo)
            {
                CoverLoader.ReadTags(track);
                TagCache.Store(track);
                done++;
                if (done % 50 == 0) LibraryChanged?.Invoke(this, EventArgs.Empty);
            }
            TagCache.Save();
        });
        RebuildGroups();
    }

    /// <summary>Обложки: сначала у текущего трека, потом у альбомов.</summary>
    private async Task StartCoverScanAsync()
    {
        var albums = Albums.ToList();
        await Task.Run(() =>
        {
            int done = 0;
            foreach (var album in albums)
            {
                // показываем по мере загрузки, а не всё разом в конце
                if (++done % 12 == 0) LibraryChanged?.Invoke(this, EventArgs.Empty);
                var withCover = album.Tracks.FirstOrDefault(t => t.Cover is not null);
                string? cover = withCover?.Cover ?? (album.Tracks.Count > 0 ? CoverLoader.For(album.Tracks[0]) : null);
                album.Cover = cover;
                foreach (var track in album.Tracks) track.Cover ??= cover;
            }
        });
        for (int i = 0; i < Artists.Count; i++)
            Artists[i].Cover ??= Artists[i].Tracks.FirstOrDefault(t => t.Cover is not null)?.Cover;
        for (int i = 0; i < Folders.Count; i++)
            Folders[i].Cover ??= Folders[i].Tracks.FirstOrDefault(t => t.Cover is not null)?.Cover;
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<string?> CoverForCurrentAsync()
    {
        var track = Current;
        if (track is null) return null;
        if (CoverPath is not null) return CoverPath;
        CoverPath = await Task.Run(() => CoverLoader.For(track));
        return CoverPath;
    }

    // ─── воспроизведение ─────────────────────────────────────────────────────
    public async Task<bool> PlayFromListAsync(IList<LibraryTrack> tracks, int index)
    {
        if (index < 0 || index >= tracks.Count) return false;
        Queue = tracks.ToList();
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return await LoadIndexAsync(index, play: true);
    }

    /// <summary>
    /// Формат для экрана: пока трек грузится — то, что известно из библиотеки (кодек, частота,
    /// разрядность), чтобы при перелистывании сразу стояла строка нового трека, а не старого.
    /// </summary>
    public TrackFormat Format => _preview ?? (Engine.Radio is { } radio ? new TrackFormat { CodecName = radio.Codec, BitRate = radio.Kbps * 1000 } : Engine.Format);
    private TrackFormat? _preview;

    /// <summary>Сразу показать известное о треке: название, исполнитель, альбом, обложка, формат.</summary>
    private void Preview(LibraryTrack track)
    {
        TagTitle = track.FileTitle;
        TagArtist = track.Artist;
        TagAlbum = track.Album;
        CoverPath = track.Cover;
        _preview = new TrackFormat
        {
            CodecName = track.Kind,
            SampleRate = track.SampleRate,
            BitDepth = track.BitDepth,
            BitRate = track.BitRate
        };
        TrackChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Файл разобран: что отдать движку и что показать на экране.</summary>
    private sealed record Opened(LibraryTrack Track, AudioSource Source, TrackFormat Format, string WearKey, Hoditman.Core.Cassette.CassetteKind Cassette,
                                 string? Cover, string Title, string Artist, string Album);

    /// <summary>Параметры, теги и обложка (в фоне).</summary>
    private static Opened Open(LibraryTrack track)
    {
        if (track.IsStream) return new Opened(track, AudioSource.FromStream(track.Uri), new TrackFormat { CodecName = track.Kind }, "", track.Cassette, null, track.Title, "", "");
        var source = AudioSource.FromUri(Android.Net.Uri.Parse(track.Uri)!);
        var probe = AudioProbe.Inspect(source, Files.CoverDir);
        var info = new Hoditman.Core.Library.TrackInfo { Path = track.FilePath ?? track.FileName };
        if (probe.Format.SampleRate > 0) info.SampleRate = probe.Format.SampleRate;
        if (probe.Format.BitDepth > 0) info.BitDepth = probe.Format.BitDepth;
        if (probe.Format.BitRate > 0) info.Bitrate = probe.Format.BitRate;
        Hoditman.Core.Cassette.CassetteKind cassette;
        try { cassette = info.Decision.Kind; }
        catch (Exception) { cassette = track.Cassette; }
        string key = TrackWear.KeyOf(probe.Tags.Artist.Length > 0 ? probe.Tags.Artist : track.Artist,
                                     probe.Tags.Title.Length > 0 ? probe.Tags.Title : track.Title, track.FileName);
        string? cover = probe.CoverPath ?? CoverLoader.For(track);
        string title = !string.IsNullOrWhiteSpace(probe.Tags.Title) ? probe.Tags.Title
                     : (!string.IsNullOrWhiteSpace(track.Title) ? track.Title : Path.GetFileNameWithoutExtension(track.FileName));
        string artist = LibraryTrack.CleanTag(!string.IsNullOrWhiteSpace(probe.Tags.Artist) ? probe.Tags.Artist : track.Artist);
        string album = LibraryTrack.CleanTag(!string.IsNullOrWhiteSpace(probe.Tags.Album) ? probe.Tags.Album : track.Album);
        if (track.Cover is null) track.Cover = cover;
        if (!track.HasTags)
        {
            track.Title = title;
            track.Artist = artist;
            track.Album = album;
            track.SampleRate = probe.Format.SampleRate;
            track.BitDepth = probe.Format.BitDepth;
            track.BitRate = probe.Format.BitRate;
            track.HasTags = true;
            TagCache.Store(track);
        }
        return new Opened(track, source, probe.Format, key, cassette, cover, title, artist, album);
    }

    /// <summary>Трек зазвучал (или готов играть) — точные сведения на экран.</summary>
    private void Show(Opened opened)
    {
        var track = opened.Track;
        CoverPath = opened.Cover;
        TagTitle = opened.Title;
        TagArtist = opened.Artist;
        TagAlbum = opened.Album;
        _preview = null;
        foreach (var item in Queue) item.IsCurrent = false;
        track.IsCurrent = true;
        if (track.IsStream) return;
        track.SampleRate = opened.Format.SampleRate;
        track.BitDepth = opened.Format.BitDepth;
        track.BitRate = opened.Format.BitRate;
        if (track.Kind.Length == 0) track.Kind = opened.Format.CodecName.ToUpperInvariant();
    }

    // ─── следующий трек ──────────────────────────────────────────────────────
    private long _planned;
    private LibraryTrack? _preparing;         // открыт или открывается следующим
    private LibraryTrack? _shuffled;          // случайный следующий выбран заранее: его нужно успеть открыть
    private LibraryTrack? _unopened;          // не открылся заранее — обычным путём сообщит об ошибке

    /// <summary>Настройка «между треками» изменилась.</summary>
    public void ApplyJoin()
    {
        Forget();
        Engine.SetJoin(Settings.Join, Settings.CrossfadeSeconds);
        SaveSession();
    }

    private void Forget()
    {
        if (_preparing is null) return;
        _preparing = null;
        Engine.CancelNext();
    }

    private int RandomExcept(int index)
    {
        int other = _random.Next(Queue.Count - 1);
        return other >= index && index >= 0 ? other + 1 : other;
    }

    private int ShuffledNext()
    {
        int at = _shuffled is null ? -1 : Queue.FindIndex(t => SameTrack(t, _shuffled));
        if (at < 0 || at == CurrentIndex) at = RandomExcept(CurrentIndex);
        _shuffled = Queue[at];
        return at;
    }

    /// <summary>Что заиграет само после текущего трека (−1 — ничего). Те же правила, что в OnTrackEnded.</summary>
    private int ComingIndex()
    {
        if (Current is null) return -1;
        if (Repeat == RepeatMode.One) return CurrentIndex;
        if (Shuffle && Queue.Count > 1) return ShuffledNext();
        if (CurrentIndex + 1 < Queue.Count) return CurrentIndex + 1;
        return Repeat == RepeatMode.All ? 0 : -1;
    }

    /// <summary>Под конец трека — открыть следующий; передумали (очередь, повтор, перемешивание) — открыть другой.</summary>
    private void PlanNext()
    {
        if (Settings.Join == JoinMode.Off || _loading || !Engine.IsPlaying || Engine.Radio is not null) return;
        if (Engine.Duration - Engine.PositionSeconds > 20 + Settings.CrossfadeSeconds) { Forget(); return; }      // в том числе отмотали назад
        int index = ComingIndex();
        if (index < 0) { Forget(); return; }
        var next = Queue[index];
        if (next.IsStream) { Forget(); return; }            // к станции подключаемся, только когда до неё дойдёт
        if (SameTrack(next, _preparing) || SameTrack(next, _unopened)) return;
        Forget();
        _preparing = next;
        var now = Current!;
        bool sameAlbum = !SameTrack(now, next) && now.Album.Length > 0 && now.Album == next.Album && now.Folder == next.Folder;
        bool gapless = Settings.AlbumsGapless && sameAlbum;
        _ = Task.Run(() =>
        {
            try
            {
                var o = Open(next);
                if (Engine.Wear.IsApart(o.WearKey)) { _unopened = next; return; }        // разобранная не заиграет
                Engine.PrepareNext(o.Source, o.Format, o.WearKey, o.Cassette, gapless, o);
            }
            catch (Exception ex)
            {
                Files.Log("next track: " + ex.Message);
                _unopened = next;
            }
        });
    }

    /// <summary>Следующий трек уже звучит — перевести на него экран, не трогая звук.</summary>
    private void OnAdvanced(TrackFeed feed)
    {
        _preparing = null;
        if (_loading || feed.Info is not Opened opened || !ReferenceEquals(Engine.Source, opened.Source)) return;     // уже выбрали другой руками
        int index = ComingIndex();
        if (index < 0 || !SameTrack(Queue[index], opened.Track)) index = Queue.FindIndex(t => SameTrack(t, opened.Track));
        if (index < 0) return;
        _shuffled = null;
        CurrentIndex = index;
        Show(opened with { Track = Queue[index] });
        TrackChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        Seeked?.Invoke(this, EventArgs.Empty);              // шторка отсчитывает время сама — сбросить на начало
        UpdateStatusLine();
        SaveSession();
    }

    public async Task<bool> LoadIndexAsync(int index, bool play, int direction = 0)
    {
        if (index < 0 || index >= Queue.Count) return false;
        if (play && AskNetwork(Queue[index], () => TogglePlay(forcePlay: true))) play = false;
        // экран переключается сразу — до того, как файл открылся
        CurrentIndex = index;
        var track = Queue[index];
        _preparing = null;                     // открытый заранее закроет сама загрузка
        Preview(track);
        if (_loading)
        {
            // предыдущий ещё грузится: запоминаем последнее нажатие и грузим его следом
            _pendingLoad = (index, play);
            return false;
        }
        _loading = true;
        SetStatus(Tr.F(Resource.String.status_loading, track.FileTitle));

        Opened? opened = null;
        try
        {
            opened = await Task.Run(() =>
            {
                var o = Open(track);
                return Engine.Load(o.Source, o.Format, o.WearKey, o.Cassette) ? o : null;
            });
        }
        finally
        {
            _loading = false;
        }

        // пока грузился этот трек, пользователь уже перелистнул дальше — грузим последний выбранный
        if (_pendingLoad is { } next)
        {
            _pendingLoad = null;
            if (next.Index >= 0 && next.Index < Queue.Count) return await LoadIndexAsync(next.Index, next.Play, direction);
        }

        if (opened is null)
        {
            _preview = null;
            SetStatus(Tr.F(Resource.String.status_open_failed, Engine.LastError ?? Tr.S(Resource.String.unknown_error)));
            TrackChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }

        Show(opened);

        if (play && !Engine.Wear.Apart) Engine.Play();
        TrackChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        UpdateStatusLine();
        SaveSession();
        return true;
    }

    public void TogglePlay(bool forcePlay = false)
    {
        if (Queue.Count == 0) return;
        if (!Engine.HasTrack || CurrentIndex < 0)
        {
            _ = LoadIndexAsync(Math.Max(0, CurrentIndex), play: true);
            return;
        }
        if (Engine.IsPlaying && !forcePlay)
        {
            Engine.Pause();
        }
        else
        {
            if (AskNetwork(Current, () => TogglePlay(forcePlay: true)) || Engine.Wear.Apart) return;
            Engine.Play();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Play() => TogglePlay(forcePlay: true);

    public void Pause()
    {
        if (!Engine.IsPlaying) return;
        Engine.Pause();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void StopPlayback()
    {
        Engine.Stop();
        StateChanged?.Invoke(this, EventArgs.Empty);
        SaveSession();
    }

    /// <summary>«Очистить» в очереди: звук останавливается, очередь пуста.</summary>
    public void ClearQueue()
    {
        Engine.Stop();
        foreach (var item in Queue) item.IsCurrent = false;
        Queue = new List<LibraryTrack>();
        CurrentIndex = -1;
        CoverPath = null;
        TagTitle = TagArtist = TagAlbum = "";
        QueueChanged?.Invoke(this, EventArgs.Empty);
        TrackChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        SaveSession();
    }

    /// <summary>Есть ли куда листать в эту сторону (+1 — следующий, −1 — предыдущий).</summary>
    public bool CanStep(int direction)
    {
        if (Queue.Count < 2) return false;
        if (Shuffle) return true;
        int to = (_pendingLoad?.Index ?? CurrentIndex) + direction;
        return to >= 0 && to < Queue.Count;
    }

    public void Next() => StepTrack(1);

    public void Previous() => StepTrack(-1);

    private void StepTrack(int direction)
    {
        if (Queue.Count == 0) return;
        int from = _pendingLoad?.Index ?? CurrentIndex;
        int index;
        if (Shuffle && Queue.Count > 1)
        {
            index = direction > 0 && from == CurrentIndex ? ShuffledNext() : RandomExcept(from);
            _shuffled = null;
        }
        else
        {
            index = Math.Clamp(from + direction, 0, Queue.Count - 1);
        }
        _ = LoadIndexAsync(index, play: true, direction);
    }

    public void Seek(double seconds)
    {
        if (Engine.Radio is not null) return;
        Engine.Seek(seconds);
        PositionChanged?.Invoke(this, EventArgs.Empty);
        Seeked?.Invoke(this, EventArgs.Empty);
    }

    public void SeekRelative(double seconds)
    {
        if (Engine.Radio is not null) return;
        Engine.SeekRelative(seconds);
        PositionChanged?.Invoke(this, EventArgs.Empty);
        Seeked?.Invoke(this, EventArgs.Empty);
    }

    private void OnTrackEnded()
    {
        if (Engine.Radio is { State: LiveState.Failed } dead)
        {
            // станция молчит: остаёмся на ней, Play попробует ещё раз
            Files.Log("stream: " + dead.Error);
            Engine.Stop();
            StateChanged?.Invoke(this, EventArgs.Empty);
            StreamFailed?.Invoke(Current?.Title ?? "");
            return;
        }
        if (Repeat == RepeatMode.One && CurrentIndex >= 0)
        {
            _ = LoadIndexAsync(CurrentIndex, play: true);
            return;
        }
        if (Shuffle && Queue.Count > 1) { StepTrack(1); return; }

        bool hasNext = CurrentIndex + 1 < Queue.Count;
        if (hasNext || Repeat == RepeatMode.All)
        {
            _ = LoadIndexAsync(hasNext ? CurrentIndex + 1 : 0, play: true, 1);
            return;
        }
        // очередь кончилась: стоп и возврат в начало трека (полоса — в ноль, Play играет заново)
        Engine.Stop();
        StateChanged?.Invoke(this, EventArgs.Empty);
        PositionChanged?.Invoke(this, EventArgs.Empty);
        SaveSession();
    }

    public void CycleRepeat()
    {
        Repeat = Repeat switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        };
        UpdateStatusLine();
        SaveSession();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleShuffle()
    {
        Shuffle = !Shuffle;
        UpdateStatusLine();
        SaveSession();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetCassetteScreen(bool on)
    {
        CassetteScreen = on;
        SaveSession();
    }

    /// <summary>Сменить серию кассет: и вид, и звук плёнки.</summary>
    /// <param name="pinned">Одна кассета для всех файлов; null — какая из серии, решает качество файла.</param>
    public void SetCassette(Hoditman.Core.Cassette.CassetteMaker maker, Hoditman.Core.Cassette.CassetteKind? pinned)
    {
        Settings.PinnedCassette = pinned is { } one ? Hoditman.Core.Cassette.CassetteChoice.FileName(one) : "";
        Hoditman.Core.Cassette.CassetteChoice.Pinned = pinned;
        Settings.CassetteMaker = maker;
        Hoditman.Core.Cassette.CassetteChoice.Maker = maker;
        ApplySound();
        SaveSession();
    }

    // ─── эксперименты ────────────────────────────────────────────────────────
    /// <summary>Тряхнули: плёнку зажевало (0…1).</summary>
    public event Action<float>? Chewed;

    public void SetShake(bool on)
    {
        Settings.ShakeChews = on;
        Engine.Wear.ScarsEnabled = on || Settings.ReelTouch;
        SaveSession();
    }

    public void SetReelTouch(bool on)
    {
        Settings.ReelTouch = on;
        Engine.Wear.ScarsEnabled = on || Settings.ShakeChews;
        if (!on) Engine.Chain.Chew.Hold(0);
        SaveSession();
    }

    /// <summary>Палец на катушке: 0 — отпустили, 1 — держат изо всех сил.</summary>
    public void HoldReel(float force)
        => Engine.Chain.Chew.Hold(Settings.ReelTouch && Engine.IsPlaying && !Sound.DirectSource ? force : 0);

    /// <summary>Плёнка этого трека порвана, и обрыв уже позади: звука нет.</summary>
    public bool TapeTorn => Engine.HasTrack && Engine.Wear.SilentAt(Position);

    /// <summary>Склеить порванную плёнку текущего трека.</summary>
    public bool SpliceTape() => Engine.Wear.Splice();

    /// <summary>Выкрутили все винты: кассета развалилась, трек замолкает.</summary>
    public bool TakeApart()
    {
        if (!Engine.HasTrack || Engine.Radio is not null || _loading || Engine.Wear.Apart) return false;
        Engine.Wear.SetApart(true);
        if (Engine.IsPlaying) Engine.Pause();
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Assemble()
    {
        Engine.Wear.SetApart(false);
        ApplySound();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Shock(float power)
    {
        if (!Settings.ShakeChews || !Engine.IsPlaying || Sound.DirectSource || Engine.Chain.Chew.Active) return;
        Engine.Chain.Chew.Shake(power);           // слабо — притормозило, сильно — зажевало
        Chewed?.Invoke(power);
    }

    // ─── громкость ───────────────────────────────────────────────────────────
    public void SetVolume(double value)
    {
        Volume = Math.Clamp(Math.Round(value), 0, 100);
        if (Muted && Volume > 0) Muted = false;
        Engine.Volume = Muted ? 0 : Math.Pow(Volume / 100.0, 2);
        SaveSessionDelayed();
    }

    public void ToggleMute()
    {
        Muted = !Muted;
        if (!Muted && Volume <= 0) Volume = 30;
        Engine.Volume = Muted ? 0 : Math.Pow(Volume / 100.0, 2);
        SaveSession();
    }

    // ─── избранное ───────────────────────────────────────────────────────────
    public bool IsFavorite(LibraryTrack? track) => track is not null && Favorites.Contains(track.Uri);

    public void ToggleFavorite()
    {
        var track = Current;
        if (track is null) return;
        if (!Favorites.Remove(track.Uri)) Favorites.Add(track.Uri);
        SaveSession();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public List<LibraryTrack> FavoriteTracks()
        => Favorites.Select(uri => _byUri.TryGetValue(uri, out var t) ? t : MakeTrackFromUri(uri))
            .Where(t => t is not null)
            .Select(t => t!)
            .OrderBy(t => string.IsNullOrEmpty(t.Title) ? t.FileName : t.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    // ─── звук ────────────────────────────────────────────────────────────────
    public void ApplySound()
    {
        Engine.Settings = Sound;
        Engine.ApplySettings();
        EffectsChanged?.Invoke(this, EventArgs.Empty);
        UpdateStatusLine();
        SaveSessionDelayed();
    }

    public void UpdateStatusLine()
    {
        var parts = new List<string> { Sound.HfxEnabled ? "HFX AI" : "HFX off" };
        if (Sound.VinylEnabled) parts.Add("Vinyl " + Sound.VinylType);
        if (Sound.EqualizerEnabled) parts.Add("EQ");
        if (Sound.DeepBassLevel != 0) parts.Add($"CB {Sound.DeepBassLevel:+#;-#;0}");
        if (Sound.BassPhaseEnabled) parts.Add("DC");
        if (Sound.RxtMode != RxtMode.Off) parts.Add("RXT " + Sound.RxtMode);
        if (Sound.HeadphoneEqActive) parts.Add(Sound.HeadphoneProfile!.Headphones);
        if (Sound.NormalizerEnabled) parts.Add("DN");
        if (Sound.DirectSource) parts.Add("Direct");
        parts.Add(Repeat == RepeatMode.Off ? "repeat off" : "repeat " + Repeat.ToString().ToLowerInvariant());
        if (Shuffle) parts.Add("shuffle");
        StatusLine = string.Join(" · ", parts);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetStatus(string text)
    {
        StatusLine = text;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Открыть файлы извне (ACTION_VIEW / ACTION_SEND / выбор файла).</summary>
    public async Task OpenUrisAsync(IEnumerable<Android.Net.Uri> uris)
    {
        var tracks = new List<LibraryTrack>();
        foreach (var uri in uris)
        {
            string key = uri.ToString()!;
            if (_byUri.TryGetValue(key, out var known)) { tracks.Add(known); continue; }
            var track = MakeTrackFromUri(key);
            if (track is not null) tracks.Add(track);
        }
        if (tracks.Count == 0) return;
        int start = Queue.Count;
        Queue.AddRange(tracks);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        await LoadIndexAsync(start, play: true);
    }

    // ─── сессия ──────────────────────────────────────────────────────────────
    public void SaveSession()
    {
        if (!_restored) return;           // прошлая очередь ещё не прочитана — не затираем её пустой
        _saveCts?.Cancel();
        var state = new SessionState
        {
            LibraryFolders = LibraryTrees.ToList(),
            ExcludedFolders = ExcludedFolders.ToList(),
            HiddenFolders = HiddenFolders.ToList(),
            Queue = Queue.Select(t => t.Uri).ToList(),
            Track = Current?.Uri,
            Position = Engine.Duration > 0 ? Engine.PositionSeconds : 0,
            Repeat = Repeat.ToString(),
            Shuffle = Shuffle,
            Favorites = Favorites.ToList(),
            Streams = Streams.ToList(),
            AlbumOrders = AlbumOrders.ToDictionary(p => p.Key, p => p.Value.ToList()),
            Volume = Volume,
            Muted = Muted,
            CassetteScreen = CassetteScreen,
            Settings = Settings,
            Sound = Sound
        };
        SessionStore.Save(state);
    }

    /// <summary>Сохранение через полсекунды после последней правки (ползунок не пишет файл на каждый шаг).</summary>
    public void SaveSessionDelayed()
    {
        _saveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _saveCts = cts;
        _ = Task.Delay(500, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) SaveSession();
        }, TaskScheduler.Default);
    }
}
