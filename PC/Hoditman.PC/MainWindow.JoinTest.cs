using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Hoditman.Core.Sound;

namespace Hoditman.PC;

public partial class MainWindow
{
    /// <summary>
    /// Автотест стыков. Файлы — один непрерывный сигнал (сумма трёх синусов), разрезанный на «треки»:
    /// «имя a.flac», «имя b.flac». После склейки он снова должен быть непрерывным.
    /// </summary>
    internal async Task<int> JoinTestAsync(string folder)
    {
#if DEBUG
        Directory.CreateDirectory(folder);
        var log = new StringBuilder();
        bool failed = false;
        void Check(bool ok, string what) { failed |= !ok; log.AppendLine((ok ? "[ok] " : "[ОШИБКА] ") + what); File.WriteAllText(Path.Combine(folder, "join.txt"), log.ToString()); }
        Check(await Until(() => _items.Count >= 4 && !_loading && _engine.Duration > 0, 20000), $"очередь: {_items.Count} треков");
        var all = _items.ToList();
        var pairs = all.GroupBy(t => Path.GetFileNameWithoutExtension(t.Path)[..^2]).Where(g => g.Count() == 2).ToList();

        // играет конец первого и начало второго; возвращает звук до эффектов и место, где сменился трек
        async Task<(float[] Sound, int Switch, bool Ended)> Cross(LibraryTrack a, LibraryTrack b, double from, double after = 1.2)
        {
            _engine.Stop();
            _items = new List<LibraryTrack> { a, b };
            RefreshLibrary();
            Library.SelectedIndex = 0;
            await LoadSelectedAsync(play: false);
            await Until(() => _engine.DecodeFinished, 15000);
            var sound = new List<float>();
            int at = -1;
            bool ended = false;
            void Heard(float[] block, int frames) { lock (sound) for (int i = 0; i < frames * 2; i++) sound.Add(block[i]); }
            void Moved(TrackDeck d) { lock (sound) at = sound.Count / 2 - 1024; }            // стык — внутри только что отданного куска
            void End(object? s, EventArgs e) => ended = true;
            _engine.SetPositionWhilePaused(_engine.Duration - from);
            _engine.Tap = Heard;
            _engine.Advanced += Moved;
            _engine.Ended += End;
            _engine.Play();
            SetPlayGlyphs(true);
            await Until(() => ended || _currentIndex == 1 && _engine.PositionSeconds > after && !_loading, (int)(from * 1000) + 9000);
            _engine.Tap = null;
            _engine.Advanced -= Moved;
            _engine.Ended -= End;
            if (at < 0) log.AppendLine($"    стыка не было: {Path.GetFileName(a.Path)} → {Path.GetFileName(b.Path)}, конец {ended}, след. {Path.GetFileName(_engine.NextPath)}, {_engine.JoinState}, позиция {_engine.PositionSeconds:F2} из {_engine.Duration:F2}, {_repeat}, {_shuffle}, звука {sound.Count / 2}");
            lock (sound) return (sound.ToArray(), at, ended);
        }

        // насколько звук вокруг стыка отличается от непрерывной суммы синусов (подбираются фазы и громкости)
        double Error(float[] x, int from, int count)
        {
            from = Math.Clamp(from, 0, Math.Max(0, x.Length / 2 - count));
            double[] f = { 331.7, 1204.3, 4810.9 };
            int m = f.Length * 2;
            var a = new double[m, m + 1];
            double Basis(int k, int i) { double w = 2 * Math.PI * f[k / 2] * i / _engine.SampleRate; return k % 2 == 0 ? Math.Sin(w) : Math.Cos(w); }
            for (int i = 0; i < count; i++)
                for (int r = 0; r < m; r++)
                {
                    double b = Basis(r, i);
                    for (int c = 0; c < m; c++) a[r, c] += b * Basis(c, i);
                    a[r, m] += b * x[(from + i) * 2];
                }
            for (int p = 0; p < m; p++)
                for (int r = 0; r < m; r++)
                {
                    if (r == p) continue;
                    double k = a[r, p] / a[p, p];
                    for (int c = p; c <= m; c++) a[r, c] -= k * a[p, c];
                }
            double worst = 0;
            for (int i = 0; i < count; i++)
            {
                double y = 0;
                for (int k = 0; k < m; k++) y += a[k, m] / a[k, k] * Basis(k, i);
                worst = Math.Max(worst, Math.Abs(y - x[(from + i) * 2]));
            }
            return 20 * Math.Log10(worst / 0.45 + 1e-9);
        }

        Settings.Join = JoinMode.Gapless;
        SaveSettings();
        foreach (var pair in pairs)
        {
            var (a, b) = (pair.OrderBy(t => t.Path).First(), pair.OrderBy(t => t.Path).Last());
            var (sound, at, ended) = await Cross(a, b, 1.5);
            bool exact = Path.GetExtension(a.Path) == ".flac";
            double error = at < 0 ? 0 : Error(sound, at - 9000, 18000);
            Check(!ended && at > 9000 && sound.Length / 2 > at + 9000 && error < (exact ? -70 : -20), $"без пауз, {pair.Key}: расхождение с непрерывным звуком {error:F0} дБ");
            if (pair == pairs[0])
            {
                Check(_currentIndex == 1 && _engine.CurrentPath == b.Path && TrackTitle.Text == b.Title && Library.SelectedIndex == 1, "экран перешёл на следующий трек");
                Check(_engine.PositionSeconds is > 1 and < 4, $"позиция считается от начала нового трека: {_engine.PositionSeconds:F2} с");
            }
        }

        // разная частота: поток не прерывается
        if (pairs.Count >= 2)
        {
            var first = pairs[0].OrderBy(t => t.Path).First();
            var other = pairs.Last(p => Path.GetExtension(p.First().Path) == ".flac").OrderBy(t => t.Path).Last();
            var (sound, at, ended) = await Cross(first, other, 5);
            double quiet = 0;
            for (int i = Math.Max(0, at - 4000), run = 0; i < Math.Min(sound.Length / 2, at + 6000); i++)
            {
                run = Math.Abs(sound[i * 2]) < 0.002 ? run + 1 : 0;
                quiet = Math.Max(quiet, run * 1000.0 / _engine.SampleRate);
            }
            Check(!ended && at > 0 && sound.Length / 2 > at + 6000 && quiet < 1.5, $"у следующего другая частота: тишина на стыке {quiet:F2} мс");
        }

        // сведение
        Settings.Join = JoinMode.Crossfade;
        Settings.CrossfadeSeconds = 2;
        SaveSettings();
        {
            var (a, b) = (pairs[0].First(), pairs[1].First());
            var (sound, at, ended) = await Cross(a, b, 3.5, after: 2.4);
            int rate = _engine.SampleRate;
            double Level(int from, int n) { if (from + n > sound.Length / 2) return -120; double s = 0; for (int i = from; i < from + n; i++) s += sound[i * 2] * (double)sound[i * 2]; return 10 * Math.Log10(s / n + 1e-12); }
            double before = Level(rate / 2, rate / 2);
            var levels = at < 0 ? new double[] { -99 } : Enumerable.Range(0, 8).Select(i => Level(at + i * rate / 4, rate / 4) - before).ToArray();
            Check(!ended && Math.Abs(at / (double)rate - 1.5) < 0.1, $"сведение началось за 2 с до конца: через {at / (double)rate:F2} с");
            Check(levels.Min() > -5 && levels.Max() < 4, $"сведение: провала нет, громкость {levels.Min():F1}…{levels.Max():F1} дБ");
        }

        // очередь изменилась, когда следующий уже открыт; повтор одного; конец очереди
        Settings.Join = JoinMode.Gapless;
        SaveSettings();
        _engine.Stop();
        _items = all.Take(3).ToList();
        RefreshLibrary();
        Library.SelectedIndex = 0;
        await LoadSelectedAsync(play: false);
        await Until(() => _engine.DecodeFinished, 15000);
        _engine.SetPositionWhilePaused(_engine.Duration - 4);
        _engine.Play();
        Check(await Until(() => _engine.NextPath == all[1].Path), "следующий открывается заранее");
        MoveInQueue(2, 1);
        Check(await Until(() => _engine.NextPath == all[2].Path), "переставили очередь — готовится другой трек");
        Check(await Until(() => _currentIndex == 1 && _engine.CurrentPath == all[2].Path, 9000), "заиграл тот, что стоит следующим сейчас");
        ApplyRepeatState(RepeatMode.One);
        _engine.Seek(_engine.Duration - 2);
        Check(await Until(() => _engine.PositionSeconds < 1.5 && _engine.CurrentPath == all[2].Path && _currentIndex == 1, 6000) && _engine.IsPlaying, "повтор одного: снова с начала, без остановки");
        ApplyRepeatState(RepeatMode.Off);
        await Until(() => false, 400);
        Library.SelectedIndex = 2;
        await LoadSelectedAsync(play: true);
        await Until(() => _engine.DecodeFinished, 15000);
        _engine.Seek(_engine.Duration - 1);
        Check(await Until(() => !_engine.IsPlaying, 6000) && _currentIndex == 2, "конец очереди — остановка");
        // эксперимент: потрясли — зажевало, а трек играет дальше
        Settings.Join = JoinMode.Off;
        SaveSettings();
        Library.SelectedIndex = 0;
        await LoadSelectedAsync(play: true);
        await Until(() => _engine.PositionSeconds > 0.3);
        Check(!Chew(1) && _engine.Chain.Chew.Count == 0, "встряска выключена — ничего не происходит");
        Settings.ShakeChews = true;
        SaveSettings();
        Check(Chew(1) && await Until(() => _engine.Chain.Chew.Active, 2000), "потрясли — плёнку зажевало");
        Check(!Chew(1), "пока жуёт, второй раз не цепляет");
        Check(await Until(() => !_engine.Chain.Chew.Active, 4000) && _engine.IsPlaying && _currentIndex == 0 && _engine.Chain.Faults == 0, "отпустило, трек играет дальше");
        Check(_engine.Wear.ScarCount == 1, "зажёванное место запомнилось за треком");
        int count = _engine.Chain.Chew.Count;
        _engine.Seek(0);
        Check(await Until(() => _engine.Chain.Chew.Count == count + 1, 3000), "перемотали назад — зажевало на том же месте");
        await Until(() => !_engine.Chain.Chew.Active, 4000);
        _engine.Wear.Renew();
        _engine.Seek(0);
        await Until(() => _engine.PositionSeconds > 2, 4000);
        Check(_engine.Chain.Chew.Count == count + 1 && _engine.Wear.ScarCount == 0, "новая кассета — место чистое, не зажевало");
        // катушку придержали мышью: тормозит; держали сильно — плёнка порвалась, склеили — играет
        Settings.ReelTouch = true;
        SaveSettings();
        HoldReel(0.5f);
        await Task.Delay(700);
        double slow = _engine.Chain.Chew.Speed;
        HoldReel(0);
        Check(slow is > 0.8 and < 0.92 && await Until(() => _engine.Chain.Chew.SlackSeconds == 0, 8000), $"придержали катушку — притормозило ({slow:F2}), отпустили — догнало");
        _engine.Seek(0);                       // тестовый трек короткий: 8 с
        await Until(() => _engine.PositionSeconds > 0.3, 3000);
        HoldReel(1);
        bool torn = await Until(() => TapeTorn, 4000);
        HoldReel(0);
        await Task.Delay(300);
        Check(torn && Cassette.Torn && _engine.Chain.Chew.Cut && _engine.Wear.TornAt is not null && _engine.IsPlaying, $"держали сильно — плёнка порвалась, звука нет, одна катушка крутится ({torn} {Cassette.Torn} {_engine.Chain.Chew.Cut} {_engine.Wear.TornAt} {_engine.PositionSeconds:F1} {_engine.IsPlaying} {_engine.Wear.ScarsEnabled} {_engine.Chain.Chew.Speed:F2} {_engine.Chain.Chew.Allowed})");
        _engine.Wear.Splice();
        Check(await Until(() => !_engine.Chain.Chew.Cut, 2000) && _engine.Wear.SpliceCount == 1, "склеили — звук вернулся");
        UpdateTransport();
        Check(!Cassette.Torn, "склеили — катушки снова крутятся вместе");
        _engine.Wear.Renew();
        // архив: снятая кассета видна во вкладке, её можно вернуть, трек можно удалить
        TabArchive.IsChecked = true;
        await Task.Delay(300);
        var shown = LibraryList.ItemsSource as IList<LibraryTrack>;
        var entry = _engine.Wear.Archive().FirstOrDefault(x => x.Key == _engine.Wear.CurrentKey);
        string places = string.Join(" | ", shown?.Select(s => s.Title + ": " + s.Place) ?? Array.Empty<string>());
        Check(shown is { Count: 2 } && shown.All(s => s.Place.Length > 0) && entry is { Old.Count: >= 1 } && entry.Old[0].Tears == 1, $"архив: треки с историей плёнки во вкладке ({places}; в библиотеке {_sortedTracks.Count}: {string.Join(", ", _sortedTracks.Take(3).Select(s => Hoditman.Core.Sound.TrackWear.KeyOf(s.Artist, s.Title, s.Path)))}; source {LibraryList.ItemsSource?.GetType().Name}, tab {_tab})");
        Check(_engine.Wear.Restore(entry!.Key, 0) && _engine.Wear.TornAt is null && _engine.Wear.SpliceCount == 1, "архив: старая кассета вернулась вместе со склейкой");
        _engine.Wear.Forget(entry.Key);
        RefreshLibraryView();
        Check((LibraryList.ItemsSource as IList<LibraryTrack>)?.Count == 1 && _engine.Wear.Archive().All(x => x.Key != entry.Key), "архив: трек удалён из архива");
        TabTracks.IsChecked = true;
        Settings.ReelTouch = false;
        SaveSettings();
        _engine.Settings.DirectSource = true;
        _engine.ApplySettings();
        Check(!Chew(1), "в Direct встряска не действует");
        _engine.Settings.DirectSource = false;
        _engine.ApplySettings();
        _engine.Stop();
        Settings.ShakeChews = false;
        SaveSettings();
        File.WriteAllText(Path.Combine(folder, "join.txt"), log.ToString());
        return failed ? 1 : 0;
#else
        await Task.CompletedTask;
        return 1;
#endif
    }
}
