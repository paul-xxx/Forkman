using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Hoditman.Core.Audio;

/// <summary>
/// Свой декодер FLAC. Файлы в папке flac сделаны ffmpeg с разными настройками сжатия; правильность
/// проверяет контрольная сумма исходного звука, которую кодировщик записал в заголовок.
/// </summary>
internal static class FlacChecks
{
    private sealed class Dribble : MemoryStream
    {
        private readonly int _portion;
        public Dribble(byte[] bytes, int portion) : base(bytes) => _portion = portion;
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, _portion));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, _portion)]);
    }

    public static void Run(Action<string, bool, string> check)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "flac");
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.flac").OrderBy(f => f).ToArray() : Array.Empty<string>();
        check("FLAC: образцы на месте", files.Length >= 8, $"{files.Length} файлов");
        foreach (var file in files)
        {
            using var d = new FlacDecoder(File.OpenRead(file));
            check($"FLAC {Path.GetFileNameWithoutExtension(file)}: все отсчёты верны", d.Verify() == true, $"{d.BitDepth} бит, {d.SampleRate} Гц, каналов {d.Channels}, {d.TotalFrames} отсчётов");

            // чтение кусками и перемотка дают тот же звук, что чтение подряд
            var all = new float[(d.TotalFrames + 5000) * 2];
            var part = new float[1777 * 2];
            int n = 0;
            for (int got; (got = d.Read(part, 1777)) > 0; n += got) Array.Copy(part, 0, all, n * 2, got * 2);
            bool ok = n == d.TotalFrames;
            var rnd = new Random(7);
            for (int i = 0; i < 40 && ok; i++)
            {
                int at = i switch { 0 => 0, 1 => n - 1, 2 => n, _ => rnd.Next(n) };
                d.Seek(at);
                int got = d.Read(part, 1000);
                ok = got == Math.Min(1000, n - at) && part.AsSpan(0, got * 2).SequenceEqual(all.AsSpan(at * 2, got * 2));
            }
            // поток, который отдаёт по чуть-чуть: границы буфера попадают в любое место кадра
            bool drops = true;
            foreach (int portion in new[] { 1, 7, 333 })
            {
                using var slow = new FlacDecoder(new Dribble(File.ReadAllBytes(file), portion));
                drops &= slow.Verify() == true;
            }
            check($"FLAC {Path.GetFileNameWithoutExtension(file)}: чтение мелкими порциями", drops, "");
            check($"FLAC {Path.GetFileNameWithoutExtension(file)}: перемотка точна до отсчёта", ok, $"{n} отсчётов");
        }

        if (files.Length == 0) return;
        {
            // без контрольной суммы: целый файл — «нечем сверить», а с испорченным кадром — ошибка
            var bytes = File.ReadAllBytes(files[0]);
            Array.Clear(bytes, 8 + 18, 16);
            using (var d = new FlacDecoder(new MemoryStream(bytes))) check("FLAC без суммы: целый", d.Verify() is null, "");
            bytes[bytes.Length / 2] ^= 0x55;
            using (var d = new FlacDecoder(new MemoryStream(bytes))) check("FLAC без суммы: испорченный кадр замечен", d.Verify() == false, "");
        }
        // испорченный файл: не падать, не зависать, длину не терять
        var rnd2 = new Random(3);
        string crash = "";
        var clock = Stopwatch.StartNew();
        foreach (var file in files)
            for (int i = 0; i < 60 && crash.Length == 0; i++)
            {
                var bytes = File.ReadAllBytes(file);
                for (int k = 0; k < 12; k++) bytes[rnd2.Next(i % 4 == 0 ? 4 : 8300, bytes.Length)] = (byte)rnd2.Next(256);
                if (i % 5 == 0) Array.Resize(ref bytes, rnd2.Next(60, bytes.Length));
                try
                {
                    using var d = new FlacDecoder(new MemoryStream(bytes));
                    var part = new float[4096 * 2];
                    long n = 0;
                    for (int got; (got = d.Read(part, 4096)) > 0 && n < 50_000_000; n += got)
                        if (part.Take(got * 2).Any(v => !float.IsFinite(v) || Math.Abs(v) > 1)) crash = "мусор в звуке";
                    d.Seek(d.TotalFrames / 2);
                    d.Read(part, 4096);
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or EndOfStreamException) { }
                catch (Exception ex) { crash = Path.GetFileName(file) + ": " + ex.GetType().Name + " " + ex.Message + ex.StackTrace?.Split('\n').FirstOrDefault(); }
            }
        check("FLAC: испорченный файл не роняет плеер", crash.Length == 0 && clock.ElapsedMilliseconds < 60_000, crash + $" {clock.ElapsedMilliseconds} мс");
    }
}
