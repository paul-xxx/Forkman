using System;
using System.Linq;
using Hoditman.Core.Sound;

/// <summary>«Тряхнул — плёнку зажевало»: звук рывка и распознавание встряски.</summary>
internal static class ShakeChecks
{
    public static void Run(Action<string, bool, string> check)
    {
        foreach (int rate in new[] { 44_100, 96_000, 192_000 })
        {
            float Wave(int i) => (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / rate));
            var chew = new TapeChew();
            chew.Configure(rate);
            int start = rate / 2, n = rate * 4;
            var x = new float[n];
            int busy = 0, ended = 0;
            for (int i = 0; i < n; i++)
            {
                if (i == start) chew.Shock(1);
                if (i == start + rate / 4) chew.Shock(1);            // во время рывка второй не начинается
                float l = Wave(i), r = l;
                chew.Process(ref l, ref r);
                x[i] = l;
                if (chew.Active) { busy++; ended = i + 1; }
            }
            bool clean = Enumerable.Range(0, start).All(i => x[i] == Wave(i)) && Enumerable.Range(ended + 1, n - ended - 1).All(i => x[i] == Wave(i));
            double step = Enumerable.Range(1, n - 1).Max(i => Math.Abs(x[i] - x[i - 1])), natural = 2 * Math.PI * 440 / rate * 0.5;
            check($"зажевало, {rate} Гц: до и после звук нетронут, музыка не отстала", clean && chew.Count == 1 && busy > rate && busy < rate * 1.7, $"рывок {busy / (double)rate:F2} с");
            check($"зажевало, {rate} Гц: без щелчков", x.All(float.IsFinite) && step < natural * 1.6, $"шаг {step / natural:F2} от обычного");

            // высота тона: сначала провал, потом плёнка догоняет
            double Pitch(double from, double to)
            {
                int a = start + (int)(from * busy), b = start + (int)(to * busy), first = -1, last = -1, count = -1;
                for (int i = a + 1; i < b; i++)
                    if (x[i - 1] < 0 && x[i] >= 0) { if (first < 0) first = i; last = i; count++; }
                return count < 1 ? 0 : count * (double)rate / (last - first) / 440;
            }
            double sag = Pitch(0.08, 0.24), chase = Pitch(0.5, 0.85);
            check($"зажевало, {rate} Гц: тон просел и догнал", sag is > 0.5 and < 0.85 && chase is > 1.03 and < 1.4, $"{sag:F2}, потом {chase:F2}");
        }
        {
            var chain = new DspChain();
            chain.Configure(48_000);
            new SoundSettings { DirectSource = true }.ApplyTo(chain);
            chain.Chew.Shock(1);
            var block = new float[4096];
            chain.ProcessInterleaved(block);
            bool off = chain.Chew.Count == 0;
            new SoundSettings().ApplyTo(chain);
            chain.Chew.Shock(1);
            chain.ProcessInterleaved(block);
            check("зажевало: в Direct не работает, в остальном — да", off && chain.Chew.Count == 1, "");
        }

        // зажёванное место остаётся дефектом, пока не поставят новую кассету
        {
            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hoditman-scars-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(folder);
            string file = System.IO.Path.Combine(folder, "wear.json");
            const int rate = 48_000, block = 2048;
            // проиграть кусок трека как движок; вернуть секунды, на которых цеплялась плёнка
            double[] Play(TrackWear wear, TapeChew chew, double from, double to, double shakeAt = -1)
            {
                var hits = new System.Collections.Generic.List<double>();
                for (long i = (long)(from * rate); i < to * rate; i += block)
                {
                    double a = i / (double)rate, b = (i + block) / (double)rate;
                    if (shakeAt >= a && shakeAt < b) chew.Shock(0.9f);
                    int before = chew.Count;
                    wear.Approach(chew, a, b);
                    for (int k = 0; k < block; k++) { float l = 0.1f, r = 0.1f; chew.Process(ref l, ref r); }
                    wear.Remember(chew, a);
                    if (chew.Count > before) hits.Add(a);
                }
                return hits.ToArray();
            }
            TapeChew Chew() { var c = new TapeChew(); c.Configure(rate); return c; }
            var first = new TrackWear { ScarsEnabled = true };
            first.Load(file);
            first.Begin("a|song", 60);
            var chew = Chew();
            var shaken = Play(first, chew, 0, 20, shakeAt: 10);
            var again = Play(first, chew, 0, 20);
            first.Flush();
            check("дефект: тряхнули на 10-й секунде — цепляет там же", shaken.Length == 1 && again.Length == 1 && Math.Abs(again[0] - 10) < 0.06 && first.ScarCount == 1, string.Join(" ", again));
            Play(first, chew, 0, 20, shakeAt: 15);
            var wear = new TrackWear { ScarsEnabled = true };
            first.Flush();
            wear.Load(file);
            wear.Begin("a|song", 60);
            check("дефект: запомнился после перезапуска, второе место добавилось", Play(wear, Chew(), 0, 20).Length == 2 && wear.ScarCount == 2, "");
            Play(wear, Chew(), 9, 12, shakeAt: 9.2);
            check("дефект: то же место ещё раз — не новое, а глубже", wear.ScarCount == 2, "");
            wear.Begin("b|other", 60);
            check("дефект: у другой песни своя плёнка", Play(wear, Chew(), 0, 20).Length == 0 && wear.ScarCount == 0, "");
            wear.Begin("a|song", 60);
            wear.ScarsEnabled = false;
            bool silent = Play(wear, Chew(), 0, 20).Length == 0;
            wear.ScarsEnabled = true;
            wear.Renew();
            wear.Flush();
            var fresh = new TrackWear { ScarsEnabled = true };
            fresh.Load(file);
            fresh.Begin("a|song", 60);
            check("дефект: выключили — не жуёт; новая кассета — чистая", silent && Play(wear, Chew(), 0, 20).Length == 0 && fresh.ScarCount == 0, "");
            System.IO.Directory.Delete(folder, true);
        }

        // датчик: 50 отсчётов в секунду
        int Shakes(Func<double, double> a, double seconds, bool gravity = false)
        {
            var d = new ShakeDetector(gravity);
            int hits = 0;
            for (int i = 0; i < seconds * 50; i++) if (d.Feed(a(i / 50.0), gravity ? 9.81 : 0, 0, i / 50.0) > 0) hits++;
            return hits;
        }
        double Burst(double t) => t is > 1 and < 1.5 ? 28 * Math.Sin(2 * Math.PI * 4 * t) : 0.3;
        check("встряска: тряхнули — сработало один раз", Shakes(Burst, 3) == 1 && Shakes(Burst, 3, gravity: true) == 1, "");
        check("встряска: ходьба и наклон не считаются", Shakes(t => 8 * Math.Abs(Math.Sin(2 * Math.PI * 2 * t)), 60) == 0 && Shakes(t => 9.81 * Math.Sin(t), 60) == 0, "");
        check("встряска: удар по корпусу не считается", Shakes(t => t is > 0.99 and < 1.03 ? 45 : 0, 3) == 0, "");
        int long10 = Shakes(t => 30 * Math.Sin(2 * Math.PI * 4 * t), 10);
        check("встряска: трясут без остановки — не пулемёт", long10 is >= 5 and <= 7, $"{long10} раз за 10 с");

        int Mouse(Func<double, double> x, double seconds)
        {
            var m = new MouseShake();
            m.Begin(x(0));
            int hits = 0;
            for (int i = 0; i < seconds * 120; i++) if (m.Feed(x(i / 120.0), i / 120.0)) hits++;
            return hits;
        }
        check("мышь: потрясли — сработало, обычный свайп — нет", Mouse(t => 60 * Math.Sin(2 * Math.PI * 4 * t), 1) == 1 && Mouse(t => 400 * t, 1) == 0
            && Mouse(t => 150 * Math.Sin(2 * Math.PI * 0.8 * t), 3) == 0 && Mouse(t => 8 * Math.Sin(2 * Math.PI * 9 * t), 3) == 0, "");
    }
}
