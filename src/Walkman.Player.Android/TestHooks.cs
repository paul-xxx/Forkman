#if TESTBUILD
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Android.Content;
using Walkman.Core.Sound;
using Walkman.Player.Droid.Audio;
using Walkman.Player.Droid.Core;

namespace Walkman.Player.Droid;

/// <summary>
/// Только для тестовой сборки (-p:TestBuild=true), в обычную не попадает. Проверка на телефоне без звука:
/// <c>adb shell am start -S -n …/….MainActivity --ez silent true --es run decode|stress|show</c>.
/// Итоги — в logcat с меткой WALKMAN.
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
                s.EqualizerEnabled = true; s.EqPreset = EqPreset.Bright; s.ClearBassLevel = 3; s.DcPhaseEnabled = true;
                s.VptMode = VptMode.Hall; s.VinylEnabled = true; s.DseeEnabled = true; s.TapeEnabled = true; s.TapeRomantik = true; s.TrackWear = true; s.TubeEnabled = true;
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
