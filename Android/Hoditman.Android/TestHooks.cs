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
        if (run == "dump")
        {
            // декодер телефона → сырой float, чтобы сравнить с эталоном на ПК
            string want = intent!.GetStringExtra("title") ?? "";
            var track = hub.SortedTracks.FirstOrDefault(t => t.FileTitle.Contains(want, StringComparison.OrdinalIgnoreCase));
            if (track is null) Files.Log("dump: not found " + want);
            else await Task.Run(() =>
            {
                using var d = new MediaCodecDecoder(AudioSource.FromUri(Android.Net.Uri.Parse(track.Uri)!));
                var buffer = new float[8192];
                using var file = File.Create(Path.Combine(Files.BaseDir, "dump.f32"));
                long frames = 0; double peak = 0;
                while (true)
                {
                    int got = d.Read(buffer, 4096);
                    if (got <= 0) break;
                    for (int i = 0; i < got * 2; i++) peak = Math.Max(peak, Math.Abs(buffer[i]));
                    var bytes = new byte[got * 8];
                    Buffer.BlockCopy(buffer, 0, bytes, 0, bytes.Length);
                    file.Write(bytes);
                    frames += got;
                }
                Files.Log(FormattableString.Invariant($"dump: {track.FileTitle}, {d.CodecName} {d.SampleRate} Hz, {frames} frames, peak {peak:F3}"));
            });
        }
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
        if (run == "tail") await Task.Run(Tails);
        if (run == "flac") await Task.Run(() => Flacs(hub));
        if (run == "shake")
        {
            hub.SetShake(true);
            hub.SetCassetteScreen(true);
            await hub.PlayFromListAsync(hub.SortedTracks, 1);
            openPlayer();
            MainActivity.PlayerForTest!.ShowCassette(true, animate: false);
            await Task.Delay(2500);
            var sensor = MainActivity.Current!.ShakeForTest;
            Files.Log(FormattableString.Invariant($"shake: listening {sensor?.Listening}, {sensor?.Samples} samples, peak {sensor?.Peak:F2} m/s2, chewed {hub.Engine.Chain.Chew.Count}"));
            int before = hub.Engine.Chain.Chew.Count;
            hub.Shock(0.9f);
            await Task.Delay(250);
            Files.Log($"shake: chewing {hub.Engine.Chain.Chew.Active}, count +{hub.Engine.Chain.Chew.Count - before}");
            await Task.Delay(2000);
            Files.Log($"shake: released {!hub.Engine.Chain.Chew.Active}, playing {hub.IsPlaying}");
            int had = hub.Engine.Chain.Chew.Count;
            hub.Seek(Math.Max(0, hub.Position - 5));
            await Task.Delay(5000);
            Files.Log($"shake: scars {hub.Engine.Wear.ScarCount}, chewed again +{hub.Engine.Chain.Chew.Count - had}");
            hub.Engine.Wear.Renew();
            Files.Log($"shake: new tape, scars {hub.Engine.Wear.ScarCount}");
            before += hub.Engine.Chain.Chew.Count - had;
            hub.Pause();
            await Task.Delay(600);
            Files.Log($"shake: paused, listening {sensor?.Listening}");
            hub.Play();
            hub.Sound.DirectSource = true;
            hub.ApplySound();
            await Task.Delay(600);
            hub.Shock(1);
            await Task.Delay(300);
            Files.Log($"shake: direct, listening {sensor?.Listening}, count +{hub.Engine.Chain.Chew.Count - before}");
            hub.Sound.DirectSource = false;
            hub.ApplySound();
            hub.StopPlayback();
        }
        if (run == "reel")
        {
            hub.SetReelTouch(true);
            hub.SetCassetteScreen(true);
            await hub.PlayFromListAsync(hub.SortedTracks, 2);
            openPlayer();
            MainActivity.PlayerForTest!.ShowCassette(true, animate: false);
            await Task.Delay(2500);
            hub.Engine.Wear.Renew();
            var chew = hub.Engine.Chain.Chew;
            var cassette = MainActivity.PlayerForTest!.CassetteForTest;
            var (x, y) = cassette.ReelOnScreen();
            // настоящее касание: палец лёг на катушку и держит; результат смотрит сам тест по логу
            Files.Log(FormattableString.Invariant($"reel: at {x} {y}, touchable {cassette.ReelsTouchable}"));
            double slowest = 1, slack = 0;
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 9000 && !hub.TapeTorn)
            {
                slowest = Math.Min(slowest, chew.Speed);
                slack = Math.Max(slack, chew.SlackSeconds);
                await Task.Delay(40);
            }
            Files.Log(FormattableString.Invariant($"reel: slowest {slowest:F2}, slack {slack:F2} s, torn {hub.TapeTorn} at {hub.Engine.Wear.TornAt:F1}, drawn torn {cassette.Torn}, after {clock.ElapsedMilliseconds} ms"));
            await Task.Delay(1500);
            Files.Log(FormattableString.Invariant($"reel: still torn {hub.TapeTorn}, playing {hub.IsPlaying}, position {hub.Position:F1}"));
            hub.SpliceTape();
            await Task.Delay(400);
            Files.Log($"reel: spliced, torn {hub.TapeTorn}, splices {hub.Engine.Wear.SpliceCount}, drawn torn {cassette.Torn}");
            hub.Seek(Math.Max(0, (hub.Engine.Wear.TornAt ?? hub.Position) - 3));
            hub.Engine.Wear.Renew();
            Files.Log($"reel: new tape, splices {hub.Engine.Wear.SpliceCount}");
            hub.StopPlayback();
            hub.SetReelTouch(false);
        }
        if (run == "pages")
        {
            Files.Log("pages: ready");             // листает сам тест настоящими свайпами, вкладки видно в логе
            await Task.Delay(12000);
        }
        if (run == "join") await Join(hub);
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

    /// <summary>
    /// Стык настоящих треков: звук движка (до эффектов) сверяется отсчёт в отсчёт с концом одного
    /// файла и началом другого. Потом сведение и треки с разной частотой.
    /// </summary>
    private static async Task Join(PlayerHub hub)
    {
        const int Seconds = 2;
        void Check(bool ok, string what) => Files.Log("join " + (ok ? "ok: " : "BAD: ") + what);
        async Task<bool> Until(Func<bool> done, int ms)
        {
            for (int i = 0; i < ms / 20 && !done(); i++) await Task.Delay(20);
            return done();
        }
        static IAudioDecoder Decoder(LibraryTrack t) => AudioEngine.CreateDecoder(AudioSource.FromUri(Android.Net.Uri.Parse(t.Uri)!));

        // последние секунды первого файла и первые — второго
        static (float[] Tail, float[] Head, long Frames, double Claimed, int Rate) Reference(LibraryTrack a, LibraryTrack b)
        {
            using var da = Decoder(a);
            int keep = da.SampleRate * Seconds;
            var ring = new float[keep * 2];
            var part = new float[4096 * 2];
            long n = 0;
            for (int got; (got = da.Read(part, 4096)) > 0;)
                for (int i = 0; i < got; i++, n++) { ring[n % keep * 2] = part[i * 2]; ring[n % keep * 2 + 1] = part[i * 2 + 1]; }
            var tail = new float[keep * 2];
            for (int i = 0; i < keep; i++) { long at = (n + i) % keep; tail[i * 2] = ring[at * 2]; tail[i * 2 + 1] = ring[at * 2 + 1]; }
            using var db = Decoder(b);
            var head = new float[keep * 2];
            for (int have = 0, got; have < keep && (got = db.Read(part, Math.Min(4096, keep - have))) > 0; have += got) Array.Copy(part, 0, head, have * 2, got * 2);
            return (tail, head, n, da.DurationSeconds * da.SampleRate, da.SampleRate);
        }

        async Task<(float[] Sound, bool Moved, int Stops)> Cross(LibraryTrack a, LibraryTrack b, double before, double after)
        {
            var sound = new System.Collections.Generic.List<float>();
            bool moved = false;
            int stops = 0;
            void Heard(float[] block, int frames) { lock (sound) for (int i = 0; i < frames * 2; i++) sound.Add(block[i]); }
            void Advanced(TrackFeed f) => moved = true;
            void Ended(object? s, EventArgs e) => stops++;
            await hub.PlayFromListAsync(new[] { a, b }, 0);
            hub.Seek(hub.Duration - before);
            await Task.Delay(300);
            hub.Engine.Tap = Heard;
            hub.Engine.Advanced += Advanced;
            hub.Engine.Ended += Ended;
            await Until(() => moved && hub.CurrentIndex == 1 && hub.Position > after, (int)(before + after) * 1000 + 5000);
            hub.Engine.Tap = null;
            hub.Engine.Advanced -= Advanced;
            hub.Engine.Ended -= Ended;
            lock (sound) return (sound.ToArray(), moved, stops);
        }

        hub.Engine.Settings = new SoundSettings();
        hub.Engine.ApplySettings();
        hub.Settings.Join = JoinMode.Gapless;
        hub.ApplyJoin();
        var rise = hub.Albums.FirstOrDefault(a => a.Title.StartsWith("Rise", StringComparison.OrdinalIgnoreCase)) ?? hub.Albums.OrderByDescending(a => a.Tracks.Count).First();
        Files.Log("join: " + rise.Title);
        foreach (int i in new[] { 2, 0 })
        {
            if (i + 1 >= rise.Tracks.Count) continue;
            var (a, b) = (rise.Tracks[i], rise.Tracks[i + 1]);
            var want = await Task.Run(() => Reference(a, b));
            Check(Math.Abs(want.Frames - want.Claimed) < 0.5, FormattableString.Invariant($"{a.FileTitle}: decoded {want.Frames} frames of {want.Claimed:F0}, {want.Rate} Hz"));
            var (sound, moved, stops) = await Cross(a, b, 8, Seconds + 0.6);
            // найти в услышанном кусок конца первого файла и сверить всё, что вокруг стыка
            int at = -1, probe = want.Rate / 2;
            for (int s = 0; s + want.Rate * Seconds * 2 < sound.Length / 2 && at < 0; s++)
            {
                int k = 0;
                while (k < 400 && sound[(s + k) * 2] == want.Tail[(probe + k) * 2] && sound[(s + k) * 2 + 1] == want.Tail[(probe + k) * 2 + 1]) k++;
                if (k == 400) at = s - probe;
            }
            int wrong = 0, total = want.Rate * Seconds * 2;
            for (int n = probe; n < total && at + n < sound.Length / 2; n++)
            {
                bool tail = n < total / 2;
                float l = tail ? want.Tail[n * 2] : want.Head[(n - total / 2) * 2];
                if (sound[(at + n) * 2] != l) wrong++;
            }
            Check(moved && stops == 0 && at >= 0 && sound.Length / 2 >= at + total && wrong == 0, $"{a.FileTitle} -> {b.FileTitle}: {(at < 0 ? "tail not found" : wrong + " samples differ")}, stops {stops}");
            Check(hub.Current == b && hub.TagTitle == b.FileTitle && hub.IsPlaying, $"screen shows {hub.TagTitle}");
        }

        // другая частота: найти такой трек в библиотеке
        var first = rise.Tracks[0];
        int rate = AudioProbe.ProbeFormat(AudioSource.FromUri(Android.Net.Uri.Parse(first.Uri)!)).SampleRate;
        var other = await Task.Run(() => hub.SortedTracks.FirstOrDefault(t => AudioProbe.ProbeFormat(AudioSource.FromUri(Android.Net.Uri.Parse(t.Uri)!)).SampleRate != rate));
        if (other is null) Files.Log($"join: every track is {rate} Hz");
        else
        {
            var (_, moved, stops) = await Cross(first, other, 6, 1.5);
            Check(moved && stops == 0 && hub.Current == other && hub.IsPlaying, $"gapless, {rate} -> {hub.Engine.SampleRate} Hz");
        }
        hub.Settings.Join = JoinMode.Crossfade;
        hub.Settings.CrossfadeSeconds = 3;
        hub.Settings.AlbumsGapless = false;
        hub.ApplyJoin();
        foreach (var next in new[] { rise.Tracks[1], other })
        {
            if (next is null) continue;
            var (sound, moved, stops) = await Cross(first, next, 7, 4.5);
            Check(moved && stops == 0 && hub.Current == next && hub.IsPlaying && hub.Engine.SampleRate == rate, $"crossfade to {next.FileTitle}, {hub.Engine.SampleRate} Hz");
        }
        hub.Settings.AlbumsGapless = true;
        hub.Settings.CrossfadeSeconds = 5;
        hub.Settings.Join = JoinMode.Gapless;
        hub.ApplyJoin();
        hub.StopPlayback();
        await Task.Delay(500);
    }

    /// <summary>Вся библиотека: каждый FLAC целиком, со сверкой контрольной суммы из файла.</summary>
    private static void Flacs(PlayerHub hub)
    {
        int good = 0, unsigned = 0, bad = 0, other = 0;
        double seconds = 0;
        var clock = Stopwatch.StartNew();
        Parallel.ForEach(hub.SortedTracks, new ParallelOptions { MaxDegreeOfParallelism = 3 }, track =>
        {
            try
            {
                using var stream = AudioSource.FromUri(Android.Net.Uri.Parse(track.Uri)!).OpenStream();
                var head = new byte[4];
                stream.ReadExactly(head, 0, 4);
                if (System.Text.Encoding.ASCII.GetString(head) != "fLaC") { System.Threading.Interlocked.Increment(ref other); return; }
                using var d = new Hoditman.Core.Audio.FlacDecoder(stream);
                var own = Stopwatch.StartNew();
                var verdict = d.Verify();
                double length = d.TotalFrames / (double)d.SampleRate;
                Files.Log(FormattableString.Invariant($"flac {(verdict == false ? "BAD" : "ok")}: {track.FileTitle}, {d.BitDepth} bit {d.SampleRate} Hz, {length / own.Elapsed.TotalSeconds:F0}x"));
                lock (hub) seconds += d.TotalFrames / (double)d.SampleRate;
                if (verdict == true) System.Threading.Interlocked.Increment(ref good);
                else if (verdict is null) System.Threading.Interlocked.Increment(ref unsigned);
                else { System.Threading.Interlocked.Increment(ref bad); Files.Log("flac BAD: " + track.FileTitle); }
            }
            catch (Exception ex) { System.Threading.Interlocked.Increment(ref bad); Files.Log("flac BAD: " + track.FileTitle + ": " + ex.Message); }
        });
        Files.Log(FormattableString.Invariant($"flac: {good} match their checksum, {unsigned} without one, {bad} bad, {other} other formats; {seconds / 60:F0} min in {clock.ElapsedMilliseconds / 1000.0:F0} s"));
    }

    /// <summary>Файлы из папки приложения: сколько отсчётов отдаёт декодер (сверяется с ffmpeg на компьютере).</summary>
    private static void Tails()
    {
        foreach (var file in System.IO.Directory.GetFiles(Boot.Ctx.GetExternalFilesDir(null)!.AbsolutePath).OrderBy(f => f))
        {
            try
            {
                using var d = AudioEngine.CreateDecoder(AudioSource.FromFile(file));
                var part = new float[4096 * 2];
                long n = 0;
                for (int got; (got = d.Read(part, 4096)) > 0; n += got) { }
                Files.Log($"tail|{System.IO.Path.GetFileName(file)}|{n}|{d.SampleRate}");
            }
            catch (Exception ex) { Files.Log($"tail|{System.IO.Path.GetFileName(file)}|{ex.Message}|0"); }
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
