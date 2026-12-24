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

        // палец на катушке, обрыв, склейка, слабая встряска
        {
            const int rate = 48_000;
            float Tone(long i) => (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / rate));
            long clock = 0;
            float[] Run(TapeChew c, double seconds, Action<double>? at = null)
            {
                var y = new float[(int)(seconds * rate)];
                for (int i = 0; i < y.Length; i++, clock++)
                {
                    at?.Invoke(i / (double)rate);
                    float l = Tone(clock), r = l;
                    c.Process(ref l, ref r);
                    y[i] = l;
                }
                return y;
            }
            double PitchOf(float[] y, double from, double to)
            {
                int first = -1, last = -1, count = -1;
                for (int i = (int)(from * rate) + 1; i < (int)(to * rate); i++)
                    if (y[i - 1] < 0 && y[i] >= 0) { if (first < 0) first = i; last = i; count++; }
                return count < 1 ? 0 : count * (double)rate / (last - first) / 440;
            }
            double Loud(float[] y, double from, double to) => Math.Sqrt(Enumerable.Range((int)(from * rate), (int)((to - from) * rate)).Average(i => (double)y[i] * y[i]));
            var c = new TapeChew();
            c.Configure(rate);
            Run(c, 0.5);
            c.Hold(0.5f);
            var held = Run(c, 0.8);
            double slack = c.SlackSeconds, slow = PitchOf(held, 0.4, 0.8);
            c.Hold(0);
            var free = Run(c, 12);
            double chase = PitchOf(free, 0.4, 1.0);
            bool back = c.SlackSeconds == 0 && c.Speed == 1;
            var after = Run(c, 0.2);
            bool clean = Enumerable.Range(0, after.Length).All(i => after[i] == Tone(clock - after.Length + i));
            check("катушка: придержали — тон ниже, отпустили — мотор подтянул", slow is > 0.8 and < 0.9 && slack > 0.04 && chase is > 1.005 and < 1.06 && back && clean,
                $"{slow:F2}, потом {chase:F3}, отстало {slack:F2} с");
            double step = Enumerable.Range(1, held.Length - 1).Max(i => Math.Abs(held[i] - held[i - 1]));
            check("катушка: без щелчков", step < 2 * Math.PI * 440 / rate * 0.5 * 1.3 && free.All(float.IsFinite), "");

            c.Hold(1);
            var hard = Run(c, 1.6);
            bool snapped = c.TakeSnapped() && c.Cut;
            c.Hold(0);
            var torn = Run(c, 1);
            double crack = hard.Skip((int)(1.16 * rate)).Take(rate / 7).Max(Math.Abs);       // музыка уже стихла, слышно хлопки плёнки
            check("катушка: держали сильно — плёнка лопнула с треском, потом звука нет", snapped && Loud(hard, 0.2, 0.6) > 0.2 && crack > 0.05 && Loud(torn, 0.1, 1) < 1e-4, $"треск {crack:F2}");
            c.Cut = false;
            var mended = Run(c, 0.5);
            c.Splice();
            var dip = Run(c, 0.3);
            double before = Loud(mended, 0.2, 0.5), hole = dip.Take(rate / 10).Select(Math.Abs).Skip(rate / 25).Take(rate / 50).Max();
            check("склейка: звук вернулся, на месте склейки ямка", before > 0.3 && hole < 0.35 && Loud(dip, 0.15, 0.3) > 0.3, $"ямка до {hole:F2}");

            var weak = new TapeChew();
            weak.Configure(rate);
            Run(weak, 0.2);
            bool chewed = weak.Shake(0.5f);
            var sag = Run(weak, 4);
            double low = PitchOf(sag, 0.1, 0.35);
            check("слабая встряска: только притормозило, не зажевало", !chewed && weak.Count == 0 && weak.Sags == 1 && low is > 0.85 and < 0.97 && weak.SlackSeconds == 0,
                $"тон {low:F2}");
            check("сильная встряска: зажевало", weak.Shake(0.9f) && Run(weak, 0.1).Length > 0 && weak.Count == 1, "");
        }

        // обрыв запоминается за треком, склейка остаётся
        {
            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hoditman-torn-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(folder);
            string file = System.IO.Path.Combine(folder, "wear.json");
            var wear = new TrackWear { ScarsEnabled = true };
            wear.Load(file);
            wear.Begin("a|song", 100);
            wear.Tear(42);
            wear.Flush();
            var again = new TrackWear { ScarsEnabled = true };
            again.Load(file);
            again.Begin("a|song", 100);
            var chew = new TapeChew();
            again.Approach(chew, 10, 10.05);
            bool plays = !chew.Cut;
            again.Approach(chew, 42, 42.05);
            bool silent = chew.Cut;
            bool spliced = again.Splice();
            again.Approach(chew, 41.98, 42.03);
            bool back = !chew.Cut && again.SpliceCount == 1 && again.TornAt is null;
            again.Flush();
            var third = new TrackWear { ScarsEnabled = true };
            third.Load(file);
            third.Begin("a|song", 100);
            check("обрыв: до него играет, после — тишина, и так после перезапуска", plays && silent, "");
            check("обрыв: склеили — играет, склейка запомнилась", spliced && back && third.SpliceCount == 1 && third.TornAt is null, "");
            third.Renew();
            check("обрыв: новая кассета — ни обрыва, ни склеек", third.SpliceCount == 0 && third.ScarCount == 0, "");
            third.Flush();
            System.IO.Directory.Delete(folder, true);
        }

        // архив: снятые кассеты, вернуть старую, удалить трек
        {
            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hoditman-tapes-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(folder);
            string file = System.IO.Path.Combine(folder, "wear.json");
            var wear = new TrackWear { Enabled = true, ScarsEnabled = true };
            wear.Load(file);
            wear.Begin("a|song", 10);
            wear.Advance(6);                                      // одно прослушивание
            wear.Tear(3);
            wear.Splice();
            wear.Tear(7);
            wear.Renew();                                          // кассета со счётом 1, двумя обрывами, склейкой и обрывом → в архив
            wear.Begin("a|song", 10);
            wear.Advance(6);
            wear.Advance(6);
            wear.Begin("a|song", 10);
            wear.Advance(6);                                       // новая кассета: прослушано 2
            wear.Begin("b|other", 10);
            wear.Renew();                                          // пустую кассету меняют впустую — не считается
            wear.Flush();
            var again = new TrackWear { ScarsEnabled = true };
            again.Load(file);
            var list = again.Archive();
            var a = list.FirstOrDefault(e => e.Key == "a|song");
            check("архив: трек, его счёт, обрывы и снятая кассета", list.Count == 1 && a is { Plays: 2, Tears: 0, AllTears: 2, Changes: 1, Old.Count: 1 }
                && a.Old[0] is { Plays: 1, Tears: 2 } && a.Old[0].Scars.Count == 2, $"{list.Count} треков, {a}");
            again.Begin("a|song", 10);
            bool back = again.Restore("a|song", 0);
            var b = again.Archive().First(e => e.Key == "a|song");
            check("архив: вернули старую кассету — её счёт и дефекты в треке, нынешняя ушла в архив",
                back && b.Plays == 1 && b.Torn && b.Splices == 1 && again.TornAt == 7 && again.Plays == 1 && b.Old.Count == 1 && b.Old[0].Plays == 2, $"{b}");
            again.Forget("a|song");
            again.Flush();
            var third = new TrackWear();
            third.Load(file);
            third.Begin("a|song", 10);
            check("архив: удалили трек — ничего не осталось и после перезапуска", again.Archive().Count == 0 && third.Archive().Count == 0 && third.Plays == 0 && third.TornAt is null, "");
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
        float Strength(double amplitude)
        {
            var d = new ShakeDetector();
            float most = 0;
            for (int i = 0; i < 150; i++) most = Math.Max(most, d.Feed(i is > 50 and < 75 ? amplitude * Math.Sin(2 * Math.PI * 4 * i / 50.0) : 0, 0, 0, i / 50.0));
            return most;
        }
        check("встряска: слабая и сильная различаются, лёгкое покачивание не считается", Strength(21) is > 0 and < TapeChew.StrongShake
            && Strength(36) >= TapeChew.StrongShake && Strength(15) == 0, $"{Strength(21):F2} и {Strength(36):F2}");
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
