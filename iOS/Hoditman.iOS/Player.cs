using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AVFoundation;
using CoreFoundation;
using CoreMotion;
using Foundation;
using Hoditman.Core.Cassette;
using Hoditman.Core.Library;
using Hoditman.Core.Sound;
using Hoditman.Droid;
using Hoditman.Droid.Core;
using MediaPlayer;
using UIKit;

namespace Hoditman.Touch;

public enum RepeatMode { Off, All, One }

public sealed class PlayerSettings
{
    public JoinMode Join { get; set; } = JoinMode.Gapless;
    public int CrossfadeSeconds { get; set; } = 5;
    public bool AlbumsGapless { get; set; } = true;
    public bool StartOnCassette { get; set; }
    public bool ShakeChews { get; set; }
    public bool ReelTouch { get; set; }
    public CassetteMaker CassetteMaker { get; set; }
    /// <summary>Одна кассета для всех файлов: имя картинки; пусто — по качеству файла.</summary>
    public string PinnedCassette { get; set; } = "";
    public bool ResumePosition { get; set; } = true;
    public bool AutoPlay { get; set; }
    /// <summary>Свои пресеты эквалайзера.</summary>
    public int[] EqCustom1 { get; set; } = new int[10];
    public int[] EqCustom2 { get; set; } = new int[10];
    public string Accent { get; set; } = "gold";
    public string Language { get; set; } = "";
}

/// <summary>Плеер целиком: библиотека, очередь, движок, экран блокировки. Все методы — из главного потока.</summary>
public sealed class Player
{
    public static Player I { get; } = new();
    public static readonly string[] Extensions =
        { ".mp3", ".flac", ".wav", ".aif", ".aiff", ".m4a", ".aac", ".alac", ".caf", ".dsf", ".dff", ".opus" };

    private sealed class Session
    {
        public PlayerSettings Settings { get; set; } = new();
        public string Sound { get; set; } = "";
        public List<string> Favorites { get; set; } = new();
        public List<string> Queue { get; set; } = new();
        public int Index { get; set; } = -1;
        public double Position { get; set; }
        public bool Shuffle { get; set; }
        public RepeatMode Repeat { get; set; }
        public bool Cassette { get; set; }
        public double Volume { get; set; } = 95;
        public bool Muted { get; set; }
    }

    private readonly string _sessionFile = Path.Combine(Files.Data, "session.json"), _libraryFile = Path.Combine(Files.Data, "library.json");
    private readonly Random _random = new();
    private readonly HashSet<string> _favorites = new(StringComparer.Ordinal);
    private int _loadRun;
    private LibraryTrack? _planned, _shuffled;
    private NSTimer? _timer;
    private CMMotionManager? _motion;
    private readonly ShakeDetector _shake = new();
    private bool _active = true, _resumeAfterCall;

    public AudioEngine Engine { get; } = new();
    public PlayerSettings Settings { get; private set; } = new();
    public SoundSettings Sound => Engine.Settings;
    public List<LibraryTrack> Library { get; private set; } = new();
    public List<LibraryTrack> Queue { get; private set; } = new();
    public int Index { get; private set; } = -1;
    public LibraryTrack? Current => Index >= 0 && Index < Queue.Count ? Queue[Index] : null;
    public bool Shuffle { get; private set; }
    public RepeatMode Repeat { get; private set; }
    public bool CassetteScreen { get; set; }
    public bool IsPlaying => Engine.IsPlaying;
    public double Position => Engine.Position;
    public double Duration => Engine.Duration;
    public string FormatLabel => Engine.Track?.Format.Label ?? "";
    public bool HiRes => Engine.Track?.Format.IsHiRes ?? false;
    public bool Scanning { get; private set; }
    public double Volume { get; private set; } = 95;
    public bool Muted { get; private set; }

    /// <summary>Сменился трек или список; играет/пауза; библиотека; такт раз в четверть секунды.</summary>
    public event Action? TrackChanged, StateChanged, LibraryChanged, Tick, SettingsChanged;
    public event Action<float>? Shaken;
    public event Action<string>? Failed;

    public void Start()
    {
        var session = Load<Session>(_sessionFile) ?? new Session();
        Settings = session.Settings;
        Tr.Set(Settings.Language);
        try { if (session.Sound.Length > 0) Engine.Settings = SoundSettings.FromJson(session.Sound); } catch (Exception) { }
        CassetteChoice.Maker = Settings.CassetteMaker;
        CassetteChoice.Pinned = CassetteChoice.ByName(Settings.PinnedCassette);
        (Volume, Muted) = (session.Volume, session.Muted);
        CassetteScreen = Settings.StartOnCassette || session.Cassette;
        (Shuffle, Repeat) = (session.Shuffle, session.Repeat);
        _favorites.UnionWith(session.Favorites);
        Engine.Wear.Load(Path.Combine(Files.Data, "wear.json"));
        Engine.Wear.ScarsEnabled = Settings.ShakeChews || Settings.ReelTouch;
        LoadEffects();
        Engine.SetJoin(Settings.Join, Settings.CrossfadeSeconds);
        Engine.Advanced += feed => UI(() => OnAdvanced(((LibraryTrackInfo)feed.Info!).Track));
        Engine.Ended += () => UI(OnEnded);

        Library = Load<List<LibraryTrack>>(_libraryFile) ?? new();
        Library.RemoveAll(t => !File.Exists(PathOf(t)));
        foreach (var t in Library) if (t.Cover is not null) t.Cover = Path.Combine(Files.Covers, Path.GetFileName(t.Cover));   // папка приложения меняется при обновлении
        var byUri = Library.ToDictionary(t => t.Uri);
        Queue = session.Queue.Where(byUri.ContainsKey).Select(u => byUri[u]).ToList();
        if (Queue.Count > 0 && session.Queue.Count == Queue.Count && session.Index >= 0 && session.Index < Queue.Count)
            _ = LoadAsync(session.Index, Settings.AutoPlay, Settings.ResumePosition ? session.Position : 0);

        var audio = AVAudioSession.SharedInstance();
        audio.SetCategory(AVAudioSessionCategory.Playback);
        Loudness();
        AVAudioSession.Notifications.ObserveInterruption((_, e) => UI(() =>
        {
            if (e.InterruptionType == AVAudioSessionInterruptionType.Began) { _resumeAfterCall = IsPlaying; Pause(); }
            else if (_resumeAfterCall && e.Option == AVAudioSessionInterruptionOptions.ShouldResume) Play();
        }));
        AVAudioSession.Notifications.ObserveRouteChange((_, e) => { if (e.Reason == AVAudioSessionRouteChangeReason.OldDeviceUnavailable) UI(Pause); });
        Remote();
        _timer = NSTimer.CreateRepeatingScheduledTimer(0.25, _ => { if (IsPlaying) { Tick?.Invoke(); Plan(); } });
        _ = ScanAsync();
    }

    private static void UI(Action action) => DispatchQueue.MainQueue.DispatchAsync(action);

    private void LoadEffects()
    {
        void Try(string what, Action load) { try { load(); } catch (Exception ex) { Files.Log(what + ": " + ex.Message); } }
        Try("vinyl", () => { using var reader = new StreamReader(Files.Asset("data/vinyl_types.csv")); Engine.Chain.Vinyl.LoadCsv(reader); });
        Try("hfx", () =>
        {
            Engine.Chain.Hfx.LoadModel(File.ReadAllBytes(Files.Asset("data/hfx_net.bin")), File.ReadAllBytes(Files.Asset("data/hfx_net.cfg")));
            Engine.Chain.Hfx.SetMode(HfxProcessor.Mode.NetModel);
        });
        Try("rxt", () => Engine.Chain.Rxt.Load(File.ReadAllBytes(Files.Asset("data/rxt_rooms.bin"))));
    }

    // ─── библиотека: всё, что лежит в папке HODITMAN приложения «Файлы» ──────
    public static string PathOf(LibraryTrack t) => Path.Combine(Files.Music, t.Uri);

    public async Task ScanAsync()
    {
        if (Scanning) return;
        Scanning = true;
        LibraryChanged?.Invoke();
        var known = Library.ToDictionary(t => t.Uri);
        try
        {
            var found = await Task.Run(() =>
            {
                var list = new List<LibraryTrack>();
                foreach (string file in Directory.EnumerateFiles(Files.Music, "*", SearchOption.AllDirectories))
                {
                    if (!Extensions.Contains(Path.GetExtension(file).ToLowerInvariant())) continue;
                    string uri = Path.GetRelativePath(Files.Music, file);
                    list.Add(known.TryGetValue(uri, out var old) ? old : Describe(file, uri));
                }
                return list;
            });
            Library = found.OrderBy(t => t.FileTitle, StringComparer.CurrentCultureIgnoreCase).ToList();
            Save(_libraryFile, Library);
        }
        catch (Exception ex) { Files.Log("scan: " + ex); }
        Scanning = false;
        LibraryChanged?.Invoke();
    }

    private static LibraryTrack Describe(string file, string uri)
    {
        var (tags, cover) = TagReader.Read(file);
        var track = new LibraryTrack
        {
            Uri = uri, FilePath = file, FileName = Path.GetFileName(file), Folder = Path.GetDirectoryName(uri) is { Length: > 0 } folder ? folder : "HODITMAN",
            Kind = Path.GetExtension(file).TrimStart('.').ToUpperInvariant(),
            Title = tags.Title, Artist = tags.Artist, Album = tags.Album, AlbumArtist = tags.AlbumArtist, Number = tags.Number, HasTags = tags.Title.Length > 0
        };
        try
        {
            using var decoder = AudioEngine.Open(file);
            track.SampleRate = decoder.SampleRate;
            track.BitDepth = decoder.BitDepth;
            track.DurationMs = (long)(decoder.DurationSeconds * 1000);
            if (decoder.BitDepth == 0 && decoder.DurationSeconds > 0) track.BitRate = (int)(new FileInfo(file).Length * 8 / decoder.DurationSeconds);
        }
        catch (Exception ex) { Files.Log("probe: " + ex.Message); }
        if (cover is { Length: > 100 })
        {
            string name = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(cover)) + ".img", path = Path.Combine(Files.Covers, name);
            if (!File.Exists(path)) File.WriteAllBytes(path, cover);
            track.Cover = path;
        }
        return track;
    }

    /// <summary>Скопировать выбранное в «Файлах» к себе (папку — вместе с вложенными).</summary>
    public async Task ImportAsync(NSUrl[] urls)
    {
        await Task.Run(() =>
        {
            foreach (var url in urls)
            {
                bool scoped = url.StartAccessingSecurityScopedResource();
                try
                {
                    string from = url.Path!;
                    if (!Directory.Exists(from)) { Copy(from, Files.Music); continue; }
                    string root = Path.Combine(Files.Music, Path.GetFileName(from.TrimEnd('/')));
                    foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
                        if (Extensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                            Copy(file, Path.Combine(root, Path.GetDirectoryName(Path.GetRelativePath(from, file)) ?? ""));
                }
                catch (Exception ex) { Files.Log("import: " + ex.Message); }
                finally { if (scoped) url.StopAccessingSecurityScopedResource(); }
            }
        });
        await ScanAsync();
    }

    private static void Copy(string file, string folder)
    {
        Directory.CreateDirectory(folder);
        string to = Path.Combine(folder, Path.GetFileName(file));
        if (!File.Exists(to)) File.Copy(file, to);
    }

    public bool IsFavorite(LibraryTrack t) => _favorites.Contains(t.Uri);
    public void ToggleFavorite(LibraryTrack t)
    {
        if (!_favorites.Remove(t.Uri)) _favorites.Add(t.Uri);
        SaveSession();
        StateChanged?.Invoke();
        LibraryChanged?.Invoke();
    }

    private static string KeyOf(LibraryTrack t) => TrackWear.KeyOf(t.Artist, t.Title, t.FileName);

    public List<(LibraryTrack Track, TrackWear.Entry Entry)> Archive()
    {
        var byKey = new Dictionary<string, LibraryTrack>(StringComparer.Ordinal);
        foreach (var t in Library) byKey.TryAdd(KeyOf(t), t);
        return Engine.Wear.Archive().Where(e => byKey.ContainsKey(e.Key)).Select(e => (byKey[e.Key], e)).ToList();
    }

    // ─── очередь ─────────────────────────────────────────────────────────────
    public void PlayList(IReadOnlyList<LibraryTrack> tracks, int index)
    {
        Queue = tracks.ToList();
        _ = LoadAsync(index, true);
    }

    private static LibraryTrackInfo InfoOf(LibraryTrack t) => new(t, KeyOf(t), t.Cassette);

    private async Task LoadAsync(int index, bool play, double position = 0)
    {
        if (index < 0 || index >= Queue.Count) return;
        int run = ++_loadRun;
        _planned = null;
        Index = index;
        var track = Queue[index];
        TrackChanged?.Invoke();
        try
        {
            await Task.Run(() =>
            {
                var feed = AudioEngine.OpenFeed(PathOf(track), InfoOf(track));
                if (run != _loadRun) { feed.Dispose(); return; }        // пока открывали, выбрали другой
                Engine.Load(feed);
                Engine.SetJoin(Settings.Join, Settings.CrossfadeSeconds);
                if (position > 1) Engine.Seek(position);
                if (play && run == _loadRun && !Engine.Wear.Apart) Engine.Play();
            });
        }
        catch (Exception ex) { Failed?.Invoke(track.FileTitle + ": " + ex.Message); }
        if (run != _loadRun) return;
        if (Engine.LastError is { } error) Failed?.Invoke(error);
        Changed();
        TrackChanged?.Invoke();
    }

    private void Changed()
    {
        SaveSession();
        NowPlaying();
        Listen();
        StateChanged?.Invoke();
        Tick?.Invoke();
    }

    public void Play() { if (!Engine.Wear.Apart) Engine.Play(); Changed(); }
    public void Pause() { Engine.Pause(); Changed(); }
    public void Toggle() { if (IsPlaying) Pause(); else Play(); }
    public void Seek(double seconds) { Engine.Seek(seconds); NowPlaying(); Tick?.Invoke(); }
    public bool CanStep(int direction) => Queue.Count > 1 && (Shuffle || (Index + direction >= 0 && Index + direction < Queue.Count));

    public void Step(int direction)
    {
        if (Queue.Count == 0) return;
        int index = Shuffle && Queue.Count > 1 ? (direction > 0 ? ShuffledNext() : RandomExcept(Index)) : Math.Clamp(Index + direction, 0, Queue.Count - 1);
        _shuffled = null;
        _ = LoadAsync(index, true);
    }

    private int RandomExcept(int index)
    {
        int other = _random.Next(Queue.Count - 1);
        return other >= index && index >= 0 ? other + 1 : other;
    }

    private int ShuffledNext()
    {
        int at = _shuffled is null ? -1 : Queue.IndexOf(_shuffled);
        if (at < 0 || at == Index) at = RandomExcept(Index);
        _shuffled = Queue[at];
        return at;
    }

    public void ToggleShuffle() { Shuffle = !Shuffle; Forget(); Changed(); }
    public void CycleRepeat() { Repeat = (RepeatMode)(((int)Repeat + 1) % 3); Forget(); Changed(); }

    private int Coming()
    {
        if (Repeat == RepeatMode.One) return Index;
        if (Shuffle && Queue.Count > 1) return ShuffledNext();
        if (Index + 1 < Queue.Count) return Index + 1;
        return Repeat == RepeatMode.All ? 0 : -1;
    }

    private void Forget() { _planned = null; Engine.PrepareNext(null, false); }

    /// <summary>Под конец трека заранее открыть следующий: для стыка без пауз и сведения.</summary>
    private void Plan()
    {
        if (Settings.Join == JoinMode.Off || Current is null || Engine.Track is null) return;
        if (Duration - Position > 20 + Settings.CrossfadeSeconds) { if (_planned is not null) Forget(); return; }
        if (_planned is not null) return;
        int index = Coming();
        if (index < 0) return;
        var next = _planned = Queue[index];
        if (Engine.Wear.IsApart(KeyOf(next))) return;             // разобранная сама не заиграет
        bool sameAlbum = Settings.AlbumsGapless && next.Album.Length > 0 && next.Album == Current.Album;
        int rate = Engine.SampleRate, run = _loadRun;
        bool fade = Settings.Join == JoinMode.Crossfade && !sameAlbum;
        Task.Run(() =>
        {
            try
            {
                var feed = AudioEngine.OpenFeed(PathOf(next), InfoOf(next), fade ? rate : 0);
                // другая частота без сведения: движок откроется заново, когда этот трек доиграет
                if (feed.SampleRate != rate || run != _loadRun || !ReferenceEquals(_planned, next)) { feed.Dispose(); return; }
                Engine.PrepareNext(feed, sameAlbum);
            }
            catch (Exception ex) { Files.Log("next: " + ex.Message); }
        });
    }

    private void OnAdvanced(LibraryTrack track)
    {
        int at = Index + 1 < Queue.Count && ReferenceEquals(Queue[Index + 1], track) ? Index + 1 : Queue.IndexOf(track);
        if (at >= 0) Index = at;
        _planned = _shuffled = null;
        Changed();
        TrackChanged?.Invoke();
    }

    private void OnEnded()
    {
        int next = Coming();
        if (next >= 0) { _shuffled = null; _ = LoadAsync(next, true); }
        else { Engine.Seek(0); Changed(); }
    }

    // ─── настройки ───────────────────────────────────────────────────────────
    /// <summary>Что-то поменяли в настройках: применить и запомнить.</summary>
    public void Apply()
    {
        CassetteChoice.Maker = Settings.CassetteMaker;
        CassetteChoice.Pinned = CassetteChoice.ByName(Settings.PinnedCassette);
        Engine.Wear.ScarsEnabled = Settings.ShakeChews || Settings.ReelTouch;
        if (!Settings.ReelTouch) Engine.Chain.Chew.Hold(0);
        Engine.SetJoin(Settings.Join, Settings.CrossfadeSeconds);
        Engine.ApplySettings();
        SaveSession();
        Listen();
        SettingsChanged?.Invoke();
    }

    public void SetActive(bool active) { _active = active; Listen(); if (!active) SaveSession(); }

    public void HoldReel(float force) => Engine.Chain.Chew.Hold(Settings.ReelTouch && IsPlaying && !Sound.DirectSource ? force : 0);
    /// <summary>Выкрутили все винты: кассета развалилась, трек замолкает.</summary>
    public bool TakeApart()
    {
        if (Engine.Track is null || Engine.Wear.Apart) return false;
        Engine.Wear.SetApart(true);
        Engine.Pause();
        Changed();
        return true;
    }

    public void Assemble() { Engine.Wear.SetApart(false); Apply(); Changed(); }

    private void Loudness() => Engine.Volume = Muted ? 0 : Math.Pow(Volume / 100, 2);
    public void SetVolume(double value) { Volume = Math.Clamp(Math.Round(value), 0, 100); if (Volume > 0) Muted = false; Loudness(); }
    public void ToggleMute() { Muted = !Muted; if (!Muted && Volume <= 0) Volume = 30; Loudness(); SaveSession(); }

    public void ClearQueue()
    {
        _loadRun++;
        Engine.Pause();
        Forget();
        (Queue, Index) = (new(), -1);
        Changed();
        TrackChanged?.Invoke();
    }

    public bool TapeTorn => Engine.Track is not null && Engine.Wear.SilentAt(Position);

    /// <summary>Датчик нужен, только когда эксперимент включён, плеер на экране и играет.</summary>
    private void Listen()
    {
        bool on = _active && Settings.ShakeChews && IsPlaying && !Sound.DirectSource;
        if (!on) { _motion?.StopDeviceMotionUpdates(); return; }
        _motion ??= new CMMotionManager { DeviceMotionUpdateInterval = 0.02 };
        if (_motion.DeviceMotionActive || !_motion.DeviceMotionAvailable) return;
        _motion.StartDeviceMotionUpdates(NSOperationQueue.MainQueue, (motion, _) =>
        {
            if (motion is null) return;
            const double g = 9.81;                                     // датчик отдаёт доли g
            var a = motion.UserAcceleration;
            float power = _shake.Feed(a.X * g, a.Y * g, a.Z * g, motion.Timestamp);
            if (power <= 0 || Engine.Chain.Chew.Active) return;
            Engine.Chain.Chew.Shake(power);
            Shaken?.Invoke(power);
        });
    }

    private static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };

    private static T? Load<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) : null; }
        catch (Exception ex) { Files.Log("load: " + ex.Message); return null; }
    }

    private static void Save<T>(string file, T value)
    {
        try { File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(value, Json)); File.Move(file + ".tmp", file, true); }
        catch (Exception ex) { Files.Log("save: " + ex.Message); }
    }

    public void SaveSession() => Save(_sessionFile, new Session
    {
        Settings = Settings, Sound = Sound.ToJson(), Favorites = _favorites.ToList(), Queue = Queue.Select(t => t.Uri).ToList(), Index = Index,
        Position = Position, Shuffle = Shuffle, Repeat = Repeat, Cassette = CassetteScreen,
        Volume = Volume, Muted = Muted
    });

    // ─── экран блокировки, пункт управления, наушники ────────────────────────
    private void Remote()
    {
        var center = MPRemoteCommandCenter.Shared;
        void On(MPRemoteCommand command, Action action) => command.AddTarget(_ => { UI(action); return MPRemoteCommandHandlerStatus.Success; });
        On(center.PlayCommand, Play);
        On(center.PauseCommand, Pause);
        On(center.TogglePlayPauseCommand, Toggle);
        On(center.NextTrackCommand, () => Step(1));
        On(center.PreviousTrackCommand, () => Step(-1));
        center.ChangePlaybackPositionCommand.AddTarget(e =>
        {
            if (e is MPChangePlaybackPositionCommandEvent move) UI(() => Seek(move.PositionTime));
            return MPRemoteCommandHandlerStatus.Success;
        });
    }

    private void NowPlaying()
    {
        if (Current is not { } track) return;
        var info = new MPNowPlayingInfo
        {
            Title = track.FileTitle, Artist = track.Artist, AlbumTitle = track.Album, PlaybackDuration = Duration,
            ElapsedPlaybackTime = Position, PlaybackRate = IsPlaying ? 1 : 0
        };
        if (track.Cover is { } cover && UIImage.FromFile(cover) is { } image) info.Artwork = new MPMediaItemArtwork(image.Size, _ => image);
        MPNowPlayingInfoCenter.DefaultCenter.NowPlaying = info;
    }
}
