using System;
using System.Collections.Generic;
using System.Linq;
using Hoditman.Core.Audio;
using Hoditman.Core.Sound;

/// <summary>Стык треков без пауз, сведение и пересчёт частоты.</summary>
internal static class JoinChecks
{
    private sealed class Feed : ITrackFeed
    {
        private readonly Func<int, float> _wave;
        private readonly int _length;
        private int _at, _calls;
        public Feed(string name, int length, Func<int, float> wave, long? claimed = null, bool slow = false)
        {
            Name = name; _length = length; _wave = wave; TotalFrames = claimed ?? length; Slow = slow;
        }
        public string Name { get; }
        private bool Slow { get; }
        public long TotalFrames { get; }
        public int Read(float[] b, int offset, int frames)
        {
            if (Slow && ++_calls % 3 == 0) return -1;                       // декодер иногда не успевает
            int n = Math.Min(Math.Min(frames, 700), _length - _at);         // и отдаёт не всё сразу
            for (int i = 0; i < n; i++) b[(offset + i) * 2] = b[(offset + i) * 2 + 1] = _wave(_at + i);
            _at += n;
            return n;
        }
    }

    private static (float[] Sound, List<(string Name, int At)> Starts, List<string> Done) Play(TrackJoiner<Feed> j)
    {
        var sound = new List<float>();
        var starts = new List<(string, int)>();
        var done = new List<string>();
        var block = new float[2048 * 2];
        for (int guard = 0; guard < 20_000; guard++)
        {
            int n = j.Read(block, 2048, out var started, out var finished);
            if (n == 0) break;
            if (n < 0) continue;
            if (started is not null) starts.Add((started.Name, sound.Count + n - (int)j.Position));
            if (finished is not null) done.Add(finished.Name);
            for (int i = 0; i < n; i++) sound.Add(block[i * 2]);
        }
        return (sound.ToArray(), starts, done);
    }

    public static void Run(Action<string, bool, string?> report)
    {
        void check(string what, bool ok, string? info = null) => report(what, ok, info);
        const int rate = 44_100;
        float Sine(int i) => (float)(0.5 * Math.Sin(2 * Math.PI * 441.3 * i / rate));
        const int cut = 50_123, total = 120_001;

        // без пауз: синус, разрезанный на два «трека», должен склеиться отсчёт в отсчёт
        var j = new TrackJoiner<Feed> { Mode = JoinMode.Gapless };
        j.Open(new Feed("A", cut, Sine, slow: true));
        j.Prepare(new Feed("B", total - cut, i => Sine(i + cut), slow: true));
        var (sound, starts, done) = Play(j);
        check("без пауз: стык точен до отсчёта", sound.Length == total && Enumerable.Range(0, total).All(i => sound[i] == Sine(i))
            && starts.SequenceEqual(new[] { ("B", cut) }) && done.SequenceEqual(new[] { "A" }) && j.Position == total - cut, $"{sound.Length} кадров, B с {(starts.Count > 0 ? starts[0].At : -1)}");

        // сведение: два разных шума, громкость ровная, длина = сумма минус наложение
        float[] Noise(int seed, int n) { var r = new Random(seed); return Enumerable.Range(0, n).Select(_ => (float)(r.NextDouble() - 0.5)).ToArray(); }
        var a = Noise(1, 200_000); var b = Noise(2, 180_000);
        const int overlap = 60_000;
        j = new TrackJoiner<Feed> { Mode = JoinMode.Crossfade, Overlap = overlap };
        j.Open(new Feed("A", a.Length, i => a[i], slow: true));
        j.Prepare(new Feed("B", b.Length, i => b[i], slow: true));
        (sound, starts, done) = Play(j);
        double Rms(int from, int n) => Math.Sqrt(sound.Skip(from).Take(n).Average(v => (double)v * v));
        int begin = a.Length - overlap;
        var levels = Enumerable.Range(0, 12).Select(i => 20 * Math.Log10(Rms(begin + i * 5000, 5000) / Rms(1000, 100_000))).ToArray();
        check("сведение: длина и место", sound.Length == a.Length + b.Length - overlap && starts.SequenceEqual(new[] { ("B", begin) }) && done.SequenceEqual(new[] { "A" }), $"B с {(starts.Count > 0 ? starts[0].At : -1)}");
        check("сведение: до и после — звук нетронут", Enumerable.Range(0, begin).All(i => sound[i] == a[i]) && Enumerable.Range(overlap, b.Length - overlap).All(i => sound[begin + i] == b[i]));
        check("сведение: громкость ровная", levels.All(v => Math.Abs(v) < 0.3), $"{levels.Min():F2}…{levels.Max():F2} дБ");
        check("сведение: плавные края", Math.Abs(sound[begin] - a[begin]) < 0.001 && Math.Abs(sound[a.Length - 1] - b[overlap - 1]) < 0.001);

        // длина в тегах врёт в обе стороны; альбом в режиме сведения; коротышки
        foreach (long claimed in new long[] { 190_000, 215_000 })
        {
            j = new TrackJoiner<Feed> { Mode = JoinMode.Crossfade, Overlap = overlap };
            j.Open(new Feed("A", a.Length, i => a[i], claimed));
            j.Prepare(new Feed("B", b.Length, i => b[i]));
            (sound, starts, _) = Play(j);
            int tail = b.Length - overlap;
            check($"сведение: длина трека неточна ({claimed} вместо {a.Length})", starts.Count == 1 && starts[0].At == claimed - overlap
                && Enumerable.Range(0, tail).All(i => sound[sound.Length - tail + i] == b[overlap + i]));
        }
        j = new TrackJoiner<Feed> { Mode = JoinMode.Crossfade, Overlap = overlap };
        j.Open(new Feed("A", a.Length, i => a[i]));
        j.Prepare(new Feed("B", b.Length, i => b[i]), gapless: true);
        check("сведение: внутри альбома — стык без пауз", Play(j).Sound.Length == a.Length + b.Length);
        j.Open(new Feed("A", 30_000, i => a[i]));
        j.Prepare(new Feed("B", 10_000, i => b[i]));
        check("сведение: не длиннее половины короткого трека", Play(j).Sound.Length == 35_000);

        // передумали, перемотали, опоздали
        var first = new Feed("B", 100, i => 1); var second = new Feed("C", 100, i => 2);
        j = new TrackJoiner<Feed> { Mode = JoinMode.Gapless };
        j.Open(new Feed("A", 100, i => 0));
        j.Prepare(first);
        var replaced = j.Prepare(second);
        (sound, starts, _) = Play(j);
        bool late = j.Prepare(first) is { Length: 1 } back && back[0] == first;
        check("стык: сменили следующий; опоздавший возвращается", replaced.Length == 1 && replaced[0] == first && starts[0].Name == "C" && sound[150] == 2 && late);
        j = new TrackJoiner<Feed> { Mode = JoinMode.Crossfade, Overlap = 5000 };
        j.Open(new Feed("A", 20_000, i => 1));
        j.Prepare(new Feed("B", 20_000, i => 0));
        var block = new float[4096];
        while (!j.Fading) j.Read(block, 2048, out _, out _);
        var dropped = j.Moved(1000);
        j.Read(block, 2048, out _, out _);
        check("сведение: перемотка обрывает хвост прошлого", dropped.Length == 1 && dropped[0].Name == "A" && !j.Fading && block.All(v => v == 0) && j.Position == 3048);

        // пересчёт частоты: синусы против идеала, длина, задержка, подавление зеркал
        foreach (var (from, to) in new[] { (44_100, 48_000), (48_000, 44_100), (96_000, 44_100), (192_000, 48_000), (44_100, 96_000), (22_050, 48_000) })
        {
            (float[] Out, int Frames) Convert(double f, int frames)
            {
                int at = 0;
                var r = new Resampler(from, to, (buf, n) =>
                {
                    n = Math.Min(Math.Min(n, 1111), frames - at);
                    for (int i = 0; i < n; i++) { buf[i * 2] = (float)(0.5 * Math.Sin(2 * Math.PI * f * (at + i) / from)); buf[i * 2 + 1] = -buf[i * 2]; }
                    at += n;
                    return n;
                });
                var all = new List<float>(); var part = new float[1000 * 2];
                for (int n; (n = r.Read(part, 1000)) > 0;) all.AddRange(part.Take(n * 2));
                return (all.ToArray(), all.Count / 2);
            }
            double worst = -200; int length = 0;
            double top = Math.Min(from, to) * 0.45;
            foreach (double f in new[] { 50.0, 997, 7000, top })
            {
                var (o, n) = Convert(f, from);
                length = n;
                double err = 0;
                for (int i = 2000; i < n - 2000; i++)
                {
                    double want = 0.5 * Math.Sin(2 * Math.PI * f * i / to);
                    err = Math.Max(err, Math.Max(Math.Abs(o[i * 2] - want), Math.Abs(o[i * 2 + 1] + want)));
                }
                worst = Math.Max(worst, 20 * Math.Log10(err / 0.5 + 1e-12));
            }
            double mirror = -200;
            if (to < from)
            {
                var (o, n) = Convert(to * 0.5 + 2000, from);
                mirror = 20 * Math.Log10(o.Skip(4000).Take(n * 2 - 8000).Max(Math.Abs) / 0.5 + 1e-12);
            }
            check($"частота {from} → {to}: точно, без задержки и зеркал", worst < -80 && mirror < -80 && Math.Abs(length - to) <= 1, $"ошибка {worst:F0} дБ, зеркала {mirror:F0} дБ, {length} кадров");
        }
    }
}
