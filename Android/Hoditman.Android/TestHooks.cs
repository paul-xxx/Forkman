#if TESTBUILD
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Android.Content;
using Hoditman.Core.Sound;
using Hoditman.Droid.Audio;
using Hoditman.Droid.Core;

namespace Hoditman.Droid;

/// <summary>
/// Только для тестовой сборки (-p:TestBuild=true), в обычную не попадает. Проверка на телефоне без звука:
/// <c>adb shell am start -S -n …/….MainActivity --ez silent true --es run decode|stress|show</c>.
/// Итоги — в logcat с меткой HODITMAN.
/// </summary>
public static class TestHooks
{
    /// <summary>Настоящий декодер и AudioTrack, но громкость дорожки 0 и без захвата аудиофокуса.</summary>
    public static bool Silent { get; private set; }

    public static void Read(Intent? intent) => Silent = intent?.GetBooleanExtra("silent", false) == true;

    public static async Task RunAsync(Intent? intent, Action openPlayer)
    {
        string? run = intent?.GetStringExtra("run");
        if (run is null || !Silent) return;
        var hub = PlayerHub.Instance;
        for (int i = 0; i < 300 && (hub.IsScanning || hub.SortedTracks.Count == 0); i++) await Task.Delay(100);
        Files.Log($"test {run}: {hub.SortedTracks.Count} tracks, {hub.SortedTracks.Count(t => t.Cover is null)} without cover");
        if (run == "decode") await Task.Run(Decode);
        if (run == "lyrics")
        {
            var clock = Stopwatch.StartNew();
            var found = await Task.Run(() => hub.SortedTracks.Select(t => (Track: t, Text: Ui.PlayerScreen.ReadLyrics(t))).ToArray());
            Files.Log($"lyrics: {found.Length} tracks in {clock.ElapsedMilliseconds} ms: karaoke {found.Count(f => f.Text is { Synced: true })}, words {found.Count(f => f.Text?.Lines.Any(l => l.Words.Count > 1) == true)}, plain {found.Count(f => f.Text is { Synced: false })}");
            var karaoke = found.FirstOrDefault(f => f.Text is { Synced: true, Lines.Count: > 8 });
            if (karaoke.Track is not null) await LyricsScreen(hub, karaoke.Track, karaoke.Text!, found.FirstOrDefault(f => f.Text is null).Track, openPlayer);
        }
        if (run == "album")
        {
            var album = hub.Albums.FirstOrDefault(a => a.Title == intent!.GetStringExtra("title")) ?? hub.Albums.OrderByDescending(a => a.Tracks.Count).First();
            MainActivity.LibraryForTest!.OpenAlbumForTest(album.Title);
            Files.Log($"album {album.Title}: " + string.Join(", ", album.Tracks.Select(t => t.Number)));
            int sorted = hub.Albums.Count(a => a.Tracks.Select(t => t.Number).SequenceEqual(a.Tracks.Select(t => t.Number).OrderBy(n => n)));
            Files.Log($"albums in tag order: {sorted} of {hub.Albums.Count}");
        }
        if (run == "headphones")
        {
            var clock = Stopwatch.StartNew();
            var db = await Ui.HeadphoneCatalog.LoadAsync();
            Files.Log($"headphones: {db?.Models.Count} models in {clock.ElapsedMilliseconds} ms, licence {(Assets.Exists("opra/LICENSE.txt") ? "ok" : "MISSING")}");
        }
        if (run == "stress")
        {
            WearFile();
            await Stress(hub);
        }
        if (run == "show")
        {
            hub.SetCassetteScreen(intent!.GetBooleanExtra("cassette", false));
            await hub.PlayFromListAsync(hub.SortedTracks, intent.GetIntExtra("index", 1));
            openPlayer();
        }
        Files.Log($"test {run}: done");
    }

    /// <summary>Экран текста на настоящем треке: нажатие на строку, подсветка, середина, трек без текста.</summary>
    private static async Task LyricsScreen(PlayerHub hub, LibraryTrack track, Hoditman.Core.Library.Lyrics text, LibraryTrack? silent, Action openPlayer)
    {
        async Task<bool> Until(Func<bool> done, int ms = 5000)
        {
            for (int i = 0; i < ms / 25 && !done(); i++) await Task.Delay(25);
            return done();
        }
        void Check(bool ok, string what) => Files.Log("lyrics " + (ok ? "ok: " : "BAD: ") + what);
        var player = MainActivity.PlayerForTest!;
        player.ShowLyrics(false);
        await hub.PlayFromListAsync(hub.SortedTracks, hub.SortedTracks.IndexOf(track));
        openPlayer();
        Check(await Until(() => player.HasLyricsForTest), "icon appears");
        player.ShowLyrics(true);
        Check(await Until(() => player.LyricsShown && player.LyricsForTest.Alpha > 0.99f), "screen opens");
        int line = text.Lines.Count / 2;
        while (line + 1 < text.Lines.Count && text.Lines[line + 1].Start - text.Lines[line].Start < 1.5) line++;
        player.LyricsForTest.ClickLine(line);
        int below = Math.Min(line + 3, text.Lines.Count - 1);
        bool pulled = await Until(() => player.LyricsForTest.Lag(below) > player.LyricsForTest.Lag(line) + 15, 600);
        Check(pulled, FormattableString.Invariant($"lower lines are pulled up: +3 lags by {player.LyricsForTest.Lag(below) - player.LyricsForTest.Lag(line):F0} dp"));
        var labels = hub.SortedTracks.Count(t => PlayerLabels(Ui.PlayerScreen.ReadLyrics(t)));
        Check(labels == 0, $"tracks with leftover voice labels: {labels}");
        Check(Math.Abs(hub.Position - text.Lines[line].Start) < 0.6, FormattableString.Invariant($"tap line {line}: position {hub.Position:F2}, line at {text.Lines[line].Start:F2}"));
        Check(await Until(() => player.LyricsForTest.ActiveLine >= line && player.LyricsForTest.OffCenter < 3), FormattableString.Invariant($"line {player.LyricsForTest.ActiveLine} is centred ({player.LyricsForTest.OffCenter:F1} dp)"));
        player.LyricsForTest.DragForTest(0);
        await Task.Delay(700);
        Check(player.LyricsForTest.ScrollOffset == 0, "does not fight the finger");
        Check(await Until(() => player.LyricsForTest.OffCenter < 3, 8000), "comes back to the line");
        if (silent is not null)
        {
            await hub.PlayFromListAsync(hub.SortedTracks, hub.SortedTracks.IndexOf(silent));
            Check(await Until(() => !player.LyricsShown && !player.HasLyricsForTest), "track without lyrics shows the cover");
            await hub.PlayFromListAsync(hub.SortedTracks, hub.SortedTracks.IndexOf(track));
            Check(await Until(() => player.LyricsShown), "next track with lyrics shows them again");
            player.LyricsForTest.ClickLine(line);
            await Until(() => player.LyricsForTest.ActiveLine >= line && player.LyricsForTest.OffCenter < 3);
        }
    }

    private static bool PlayerLabels(Hoditman.Core.Library.Lyrics? text)
        => text?.Lines.Any(l => System.Text.RegularExpressions.Regex.IsMatch(l.Text, @"(^|\n)\s*(v\d+|bg)\s*:|\[bg:|<\d+:\d")) == true;

    private static void WearFile()
    {
        string file = System.IO.Path.Combine(Files.BaseDir, "wear-test.json");
        var book = new TrackWear { Enabled = true };
        book.Load(file);
        book.Begin("test|track", 10);
        book.Advance(6);
        book.Flush();
        var again = new TrackWear();
        again.Load(file);
        again.Begin("test|track", 10);
        Files.Log($"wear file: {(again.Plays == 1 ? "ok" : "BAD")} ({again.Plays})");
        System.IO.File.Delete(file);
    }

    private static void Decode()
    {
        int bad = 0, n = 0;
        var buffer = new float[4096];
        foreach (var track in PlayerHub.Instance.SortedTracks)
        {
            try
            {
                using var d = new MediaCodecDecoder(AudioSource.FromUri(Android.Net.Uri.Parse(track.Uri)!));
                double sum = 0, peak = 0; long samples = 0, faults = 0;
                while (samples < d.SampleRate * 12L)
                {
                    int got = d.Read(buffer, 2048);
                    if (got <= 0) break;
                    for (int i = 0; i < got * 2; i++)
                    {
                        float v = buffer[i];
                        if (!float.IsFinite(v) || Math.Abs(v) > 1.5f) { faults++; continue; }
                        sum += v;
                        peak = Math.Max(peak, Math.Abs(v));
                    }
                    samples += got * 2;
                }
                double dc = samples > 0 ? sum / samples : 0;
                bool ok = faults == 0 && samples > 0 && Math.Abs(dc) < 0.01;
                if (!ok) bad++;
                n++;
                if (!ok || n <= 3) Files.Log(FormattableString.Invariant($"decode {(ok ? "ok" : "BAD")}: {track.FileTitle}: faults {faults}, peak {peak:F3}, dc {dc:F5}"));
            }
            catch (Exception ex) { bad++; Files.Log("decode BAD: " + track.FileTitle + ": " + ex.Message); }
        }
        Files.Log($"decode total: {n} tracks, {bad} bad");
    }

    private static async Task Stress(PlayerHub hub)
    {
        var setups = new (string, Action<SoundSettings>)[]
        {
            ("no effects", _ => { }),
            ("all effects", s =>
            {
                s.EqualizerEnabled = true; s.EqPreset = EqPreset.Bright; s.DeepBassLevel = 3; s.BassPhaseEnabled = true;
                s.RxtMode = RxtMode.Hall; s.VinylEnabled = true; s.HfxEnabled = true; s.TapeEnabled = true; s.TapeRomantik = true; s.TrackWear = true; s.TubeEnabled = true;
                s.HeadphoneProfile = Ui.HeadphoneCatalog.LoadAsync().Result!.Find("Sony IER-NW510N")!.Profiles[0];
                s.HeadphoneEqEnabled = true;
            })
        };
        var rnd = new Random(1);
        foreach (var (name, set) in setups)
        {
            hub.Engine.Settings = new SoundSettings();
            set(hub.Engine.Settings);
            hub.Engine.ApplySettings();
            Files.Log("stress: " + name);
            var time = Stopwatch.StartNew();
            await hub.PlayFromListAsync(hub.SortedTracks, 0);
            for (int i = 0; i < 40; i++)
            {
                hub.Next();                                   // жмём, не дожидаясь загрузки
                await Task.Delay(rnd.Next(20, 450));
                if (i % 7 == 3) hub.Seek(rnd.Next(5, 60));
            }
            await Task.Delay(8000);
            hub.Pause();
            await Task.Delay(300);
            Files.Log($"stress: {name}: position {hub.Position:F1}, faults {hub.Engine.Chain.Faults}, {time.Elapsed.TotalSeconds:F0} s, {hub.Engine.LastError ?? "no error"}");
            hub.Engine.Stop();
        }
    }
}
#endif
