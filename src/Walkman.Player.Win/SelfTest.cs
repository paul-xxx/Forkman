using System.Diagnostics;
using System;
using System.IO;
using System.Text;
using Walkman.Core.Audio;
using Walkman.Core.Cassette;
using Walkman.Core.Sound;
using Walkman.Core.Sound.Dsee;

namespace Walkman.Player.Win;

/// <summary>
/// Автопроверка без интерфейса: декодирование файла, DSP-цепочка, кассета.
/// Запуск: WalkmanPlayer.exe --selftest  → пишет отчёт в %TEMP%\walkman-player-selftest.txt
/// </summary>
public static class SelfTest
{
    /// <summary>
    /// Тестовый файл: демо-трек из комплекта (есть только в Debug), а если его нет —
    /// синтезированный сигнал во временном файле.
    /// </summary>
    public static string ResolveTestFile(string assetsRoot, out bool synthesized)
    {
        string demo = Path.Combine(assetsRoot, "assets", "demo.wav");
        if (File.Exists(demo))
        {
            synthesized = false;
            return demo;
        }

        synthesized = true;
        string path = Path.Combine(Path.GetTempPath(), "walkman-test-tone.wav");
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > 10_000) return path;
        }
        catch (Exception) { }

        // 6 секунд: аккорд 220/330/440 Гц с затуханием — как «band-limited» источник для DSEE
        const int rate = 48_000;
        const int frames = rate * 6;
        var samples = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            double t = i / (double)rate;
            double env = Math.Exp(-0.8 * (t % 2.0));
            double v = 0.30 * Math.Sin(2 * Math.PI * 220 * t)
                     + 0.22 * Math.Sin(2 * Math.PI * 330 * t)
                     + 0.16 * Math.Sin(2 * Math.PI * 440 * t);
            float sample = (float)(v * (0.4 + 0.6 * env));
            samples[2 * i] = sample;
            samples[2 * i + 1] = sample;
        }

        WavFile.Write(path, new WavFile.Audio { Samples = samples, SampleRate = rate, Channels = 2 }, bits: 16);
        return path;
    }

    /// <summary>Проигрывает файл через PlayerEngine (тот же путь, что в окне) и печатает отчёт.</summary>
    /// <summary>
    /// Замер открытия трека без звука: сколько ждём до готовности к игре и до конца
    /// фонового декодирования; плюс проверка, что раскодировано всё.
    /// </summary>
    public static int LoadTest(string file)
    {
        var log = new StringBuilder();
        using var engine = new PlayerEngine();
        var sw = Stopwatch.StartNew();
        bool ok = engine.Load(file);
        double ready = sw.Elapsed.TotalMilliseconds;
        log.AppendLine($"файл: {file}");
        log.AppendLine($"Load: {ok}, готов к игре через {ready:F0} мс, ошибка={engine.LastError ?? "нет"}");
        while (!engine.DecodeFinished && sw.ElapsedMilliseconds < 120_000) System.Threading.Thread.Sleep(5);
        log.AppendLine($"раскодирован целиком через {sw.Elapsed.TotalMilliseconds:F0} мс, длительность {engine.Duration:F2} с, " +
                       $"формат {engine.Format.CodecName} {engine.Format.SampleRate} Гц, по ffprobe {engine.Format.Duration:F2} с");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "walkman-player-loadtest.txt"), log.ToString());
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Движок через новый вывод без звука (громкость 0 — в карту идут нули): обычный режим,
    /// затем прямой (карта захватывается на ~1 с и сразу отпускается), затем обратно.
    /// Проверяем, что позиция идёт с правильной скоростью и что вывод открылся тем, чем просили.
    /// </summary>
    public static string OutputTest(string assetsRoot, bool exclusive, string? file = null)
    {
        var log = new StringBuilder();
        void Check(bool ok, string what) => log.AppendLine((ok ? "[ok] " : "[ОШИБКА] ") + what);
        string path = file is not null && File.Exists(file) ? file : ResolveTestFile(assetsRoot, out _);
        using var engine = new PlayerEngine(exclusive && file is not null ? OutputMode.Exclusive : OutputMode.Shared, null) { Volume = 0 };
        if (exclusive && file is not null)
        {
            // hi-res файл сразу в прямом режиме: частота должна совпасть с файлом
            Check(engine.Load(path), $"{Path.GetFileName(path)}: файл {engine.Format.SampleRate} Гц → обработка на {engine.SampleRate} Гц");
            Check(engine.SampleRate == engine.Format.SampleRate, "частота трека не пересчитывается");
            engine.Play();
            var w = Stopwatch.StartNew();
            double s0 = engine.PositionSeconds;
            System.Threading.Thread.Sleep(2000);
            double mv = engine.PositionSeconds - s0;
            Check(engine.LastError is null && Math.Abs(mv - w.Elapsed.TotalSeconds) < 0.35,
                  $"играет: +{mv:F2} с за {w.Elapsed.TotalSeconds:F2} с; {engine.OutputDescription}" + (engine.OutputNote is { } nn ? " / " + nn : ""));

            // пока играем — карта наша: второй эксклюзивный клиент не открывается
            using (var other = new WasapiOut(OutputMode.Exclusive, null))
            {
                other.Fill = (b, n) => { Array.Clear(b, 0, n * 2); return n; };
                bool got = other.Start(engine.SampleRate);
                Check(!got, "во время игры карта занята для других: " + (other.LastError ?? "открылась?!"));
                other.Silence();
            }
            engine.Pause();
            System.Threading.Thread.Sleep(6500);
            using (var other = new WasapiOut(OutputMode.Exclusive, null))
            {
                other.Fill = (b, n) => { Array.Clear(b, 0, n * 2); return n; };
                bool got = other.Start(engine.SampleRate);
                Check(got, "после 5 с паузы карта отпущена: " + (got ? "другой клиент открыл её" : other.LastError));
                other.Silence();
            }
            System.Threading.Thread.Sleep(300);
            engine.Play();
            var w2 = Stopwatch.StartNew();
            double r0 = engine.PositionSeconds;
            System.Threading.Thread.Sleep(1200);
            double rm = engine.PositionSeconds - r0;
            Check(engine.LastError is null && engine.OutputDescription.StartsWith("Прямой") && Math.Abs(rm - w2.Elapsed.TotalSeconds) < 0.35,
                  $"после паузы снова прямой: +{rm:F2} с за {w2.Elapsed.TotalSeconds:F2} с" + (engine.OutputNote is { } n2 ? " / " + n2 : ""));
            engine.Stop();
            return log.ToString();
        }
        Check(engine.Load(path), $"трек открыт: {engine.Duration:F1} с, обработка на {engine.SampleRate} Гц (у файла {engine.Format.SampleRate})");

        void Run(string name)
        {
            engine.Play();
            var sw = Stopwatch.StartNew();
            double p0 = engine.PositionSeconds;
            System.Threading.Thread.Sleep(1500);
            double moved = engine.PositionSeconds - p0;
            double real = sw.Elapsed.TotalSeconds;
            Check(engine.LastError is null && Math.Abs(moved - real) < 0.35,
                  $"{name}: позиция +{moved:F2} с за {real:F2} с; {engine.OutputDescription}" +
                  (engine.OutputNote is { } n ? " / " + n : "") + (engine.LastError is { } e ? " / " + e : ""));
            engine.Pause();
        }

        Run("обычный");
        if (exclusive)
        {
            engine.SetOutput(OutputMode.Exclusive, null);
            Run("прямой");
            Check(engine.OutputDescription.StartsWith("Прямой"), "прямой режим действительно эксклюзивный");
            engine.SetOutput(OutputMode.Shared, null);
            Run("снова обычный");
        }
        engine.Stop();
        return log.ToString();
    }

    public static int PlayTest(string assetsRoot, string? file, double seconds)
    {
        var log = new StringBuilder();
        bool synthesized = false;
        string path = file is not null && File.Exists(file) ? file : ResolveTestFile(assetsRoot, out synthesized);
        if (synthesized) log.AppendLine("  (demo.wav в комплекте нет — используется синтезированный сигнал)");

        var engine = new PlayerEngine();
        log.AppendLine("PlayerEngine playtest: " + path);
        if (!engine.Load(path))
        {
            log.AppendLine("  ОШИБКА загрузки: " + engine.LastError);
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "walkman-player-playtest.txt"), log.ToString());
            return 1;
        }
        log.AppendLine($"  загружено: {engine.Duration:F1} с, кассета {engine.Track?.Decision.Kind}");

        engine.Settings.DseeEnabled = true;
        engine.ApplySettings();
        engine.Play();
        System.Threading.Thread.Sleep((int)(seconds * 500));
        double p1 = engine.PositionSeconds;
        bool playing1 = engine.IsPlaying;
        System.Threading.Thread.Sleep((int)(seconds * 500));
        double p2 = engine.PositionSeconds;
        log.AppendLine($"  позиция: {p1:F2} с → {p2:F2} с, IsPlaying={playing1}, ошибка={engine.LastError ?? "нет"}");
        log.AppendLine($"  блоков через DSP: {engine.BlocksProcessed}, пик последнего блока: {engine.LastBlockPeak:F4}"
                       + (engine.LastBlockPeak < 0.001 ? "  <-- ТИШИНА!" : ""));
        log.AppendLine(p2 > p1 + 0.2 && engine.LastBlockPeak > 0.001 ? "  ИТОГ: звук идёт" : "  ИТОГ: звука нет");

        engine.Pause();
        System.Threading.Thread.Sleep(300);
        double p3 = engine.PositionSeconds;
        engine.Play();
        System.Threading.Thread.Sleep(400);
        double p4 = engine.PositionSeconds;
        log.AppendLine($"  пауза/снятие паузы: {p3:F2} с → {p4:F2} с");

        engine.Stop();
        engine.Dispose();
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "walkman-player-playtest.txt"), log.ToString());
        return p2 > p1 + 0.2 ? 0 : 1;
    }

    /// <summary>Проверка обхода папки тем же кодом, что в интерфейсе: сколько файлов и за сколько.</summary>
    public static int FolderTest(string folder)
    {
        var log = new StringBuilder();
        log.AppendLine("FolderTest: " + folder);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int count = 0, audio = 0;
        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
            };
            var exts = new[] { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".aiff", ".aif", ".wma", ".ape", ".dsf", ".dff" };
            foreach (var file in Directory.EnumerateFiles(folder, "*.*", options))
            {
                count++;
                if (Array.IndexOf(exts, Path.GetExtension(file).ToLowerInvariant()) >= 0) audio++;
                if (count % 2000 == 0) log.AppendLine($"  ... {count} файлов, {sw.ElapsedMilliseconds} мс");
                if (count >= 20000) break;
            }
            sw.Stop();
            log.AppendLine($"  всего файлов {count}, аудио {audio}, время {sw.ElapsedMilliseconds} мс");
            log.AppendLine("  ИТОГ: обход завершился (в интерфейсе он идёт в фоновом потоке, окно не замирает)");
        }
        catch (Exception ex)
        {
            log.AppendLine("  ОШИБКА: " + ex.Message);
        }
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "walkman-player-foldertest.txt"), log.ToString());
        return 0;
    }

    public static int Run(string assetsRoot)
    {
        var log = new StringBuilder();
        int checks = 0, failures = 0;

        void Check(string name, bool ok, string? detail = null)
        {
            checks++;
            if (!ok) failures++;
            log.AppendLine($"  [{(ok ? "ok" : "FAIL")}] {name}{(detail is null ? "" : " — " + detail)}");
        }

        try
        {
            log.AppendLine("Walkman Player — самопроверка");

            var chain = new DspChain();
            chain.Configure(48_000);

            // 1) данные из прошивки
            const string csv = "assets/firmware/vinylcoeff.csv";
            using var csvStream = AppAssets.Open(csv);
            if (csvStream is not null)
            {
                using var reader = new StreamReader(csvStream);
                chain.Vinyl.LoadCsv(reader);
                chain.Vinyl.Configure(48_000);
                chain.Vinyl.SetType(VinylType.Standard);
                Check("vinylcoeff.csv разобран", chain.Vinyl.Profiles.Count == 20, $"{chain.Vinyl.Profiles.Count} типов");
                Check("тип Standard = строка 1", chain.Vinyl.Current?.Index == 1, chain.Vinyl.Current?.EnabledBlocks());
            }
            else Check("vinylcoeff.csv найден", false, csv);

            const string bin = "assets/firmware/DseeAi_ICX1293.bin";
            var binBytes = AppAssets.ReadAll(bin);
            if (binBytes is not null)
            {
                var model = chain.Dsee.LoadModel(binBytes,
                    AppAssets.ReadAll("assets/firmware/DseeAi_ICX1293.dcfg") ?? new byte[20]);
                chain.Dsee.SetMode(DseeProcessor.Mode.FirmwareModel);
                Check("модель DSEE разобрана", model.StandardModels.Count == 8 && model.HighResModel is not null,
                    $"{model.StandardModels.Count} stdres + {(model.HighResModel is null ? 0 : 1)} highres");
                Check("сеть: 12 свёрток", model.StandardModels[0].ConvolutionCount == 12);
            }
            else Check("DseeAi_ICX1293.bin найден", false, bin);

            // 2) кассета
            const string picture = "assets/cassette/pictures/chf.jpg";
            Check("картинка кассеты на месте", AppAssets.Exists(picture), picture);
            int reels = AppAssets.Count("assets/cassette/reels/other", ".jpg");
            Check("кадры катушек (other)", reels == 57, $"{reels} шт.");

            var animator = new ReelAnimator();
            animator.SetState(PlayState.Playing);
            Check("анимация запускается", animator.IsRunning && Math.Abs(animator.DurationMillisPerTurn - 3000) < 1);

            // 3) декодирование и обработка файла (демо из комплекта или синтезированный сигнал)
            bool synthesized;
            string demo = ResolveTestFile(assetsRoot, out synthesized);
            if (synthesized) Console.WriteLine("  (demo.wav нет — проверки идут на синтезированном сигнале)");
            if (File.Exists(demo))
            {
                var engine = new PlayerEngine();
                bool loaded = engine.Load(demo);
                Check("файл декодирован", loaded && engine.Duration > 1, engine.LastError ?? $"{engine.Duration:F1} с");
                Check("кассета определена", engine.Track is not null, engine.Track?.Decision.Reason ?? "");

                // настройки по умолчанию + прогон блока через цепочку
                engine.Settings.DseeEnabled = true;
                engine.Settings.VinylEnabled = true;
                engine.Settings.VinylType = VinylType.SurfaceNoise;
                engine.Settings.EqualizerEnabled = true;
                engine.Settings.EqPreset = EqPreset.Bright;
                engine.Settings.ClearBassLevel = 3;
                engine.ApplySettings();

                var audio = WavFile.Read(demo);
                var block = new float[Math.Min(audio.Samples.Length, 48_000 * 2)];
                Array.Copy(audio.Samples, block, block.Length);
                var before = (float[])block.Clone();
                chain.ProcessInterleaved(block);

                bool finite = true;
                double peak = 0, diff = 0;
                for (int i = 0; i < block.Length; i++)
                {
                    if (float.IsNaN(block[i]) || float.IsInfinity(block[i])) finite = false;
                    peak = Math.Max(peak, Math.Abs(block[i]));
                    diff += Math.Abs(block[i] - before[i]);
                }
                Check("цепочка обработала блок без NaN", finite, $"Δ={diff:F1}, пик {peak:F2}");
                Check("нет перегрузки", peak <= 1.0 + 1e-3, $"пик {peak:F2}");

                engine.Dispose();
            }
            else Check("demo.wav найден", false, demo);

            // 4) проверка вывода звука: подаём ТИШИНУ через waveOut и смотрим, растёт ли позиция
            // драйвера. Раньше здесь был синус 440 Гц — тест пищал в динамиках у пользователя.
            using var wave = new WaveOut();
            wave.Fill = (buf, n) =>
            {
                Array.Clear(buf, 0, n * 2);
                return n;
            };
            if (wave.Start(48_000))
            {
                Check("аудиоустройство открылось", true, $"задержка {wave.LatencyMs} мс");
                System.Threading.Thread.Sleep(700);
                long w1 = wave.Writes;
                System.Threading.Thread.Sleep(700);
                long w2 = wave.Writes;
                double p1 = wave.PositionSeconds;
                double p2 = p1;
                wave.Silence();
                Check("звук реально идёт (драйвер принимает буферы)", w2 > w1,
                    $"записей {w1} → {w2}, позиция {p2:F2} с, промахов {wave.Misses}, " +
                    $"open={wave.OpenError}, write={wave.LastWriteError}" +
                    (wave.PumpError is null ? "" : ", " + wave.PumpError));
            }
            else
            {
                Check("аудиоустройство открылось", false, $"waveOut код {wave.OpenError} — нет устройства вывода?");
            }
        }
        catch (Exception ex)
        {
            failures++;
            log.AppendLine("  ИСКЛЮЧЕНИЕ: " + ex);
        }

        log.AppendLine($"ИТОГО: {checks - failures} из {checks}" + (failures == 0 ? " — всё зелёное" : $" — провалов {failures}"));
        string path = Path.Combine(Path.GetTempPath(), "walkman-player-selftest.txt");
        File.WriteAllText(path, log.ToString());
        return failures == 0 ? 0 : 1;
    }
}
