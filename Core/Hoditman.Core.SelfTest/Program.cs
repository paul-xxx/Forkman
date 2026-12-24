using Hoditman.Core.Audio;
using System.Text;
using Hoditman.Core.Cassette;
using Hoditman.Core.Library;
using Hoditman.Core.Sound;

Console.OutputEncoding = Encoding.UTF8;
int checks = 0, failures = 0;

void Check(string name, bool ok, string? detail = null)
{
    checks++;
    if (!ok) failures++;
    Console.WriteLine($"  [{(ok ? "ok" : "FAIL")}] {name}{(detail is null ? "" : " — " + detail)}");
}

// ── 1. Выбор кассеты (порт calculateCassetteTapeImage) ──────────────────────────
Console.WriteLine("\n1. Кассета по качеству файла");
var table = new (bool hires, Codec codec, Container container, int bitrate, CassetteKind want)[]
{
    (true,  Codec.Flac,       Container.Other, 0,        CassetteKind.Metal),
    (true,  Codec.Alac,       Container.Other, 0,        CassetteKind.Metal),
    (true,  Codec.Pcm,        Container.Other, 0,        CassetteKind.Metal),
    (true,  Codec.Ape,        Container.Other, 0,        CassetteKind.Metal),
    (true,  Codec.Dsd,        Container.Other, 0,        CassetteKind.MetalMaster),
    (true,  Codec.Mp3,        Container.Other, 320_000,  CassetteKind.Chf),
    (false, Codec.Flac,       Container.Other, 0,        CassetteKind.Ucx),
    (false, Codec.Ape,        Container.Other, 0,        CassetteKind.Ucx),
    (false, Codec.Pcm,        Container.Other, 0,        CassetteKind.Duad),
    (false, Codec.Pcm,        Container.Aiff,  0,        CassetteKind.UcxS),
    (false, Codec.Dsd,        Container.Other, 0,        CassetteKind.Chf),
    (false, Codec.Mp3,        Container.Other, 128_000,  CassetteKind.Chf),
    (false, Codec.Mp3,        Container.Other, 128_001,  CassetteKind.Bhf),
    (false, Codec.AacLc,      Container.Other, 160_000,  CassetteKind.Bhf),
    (false, Codec.AacLc,      Container.Other, 160_001,  CassetteKind.Ahf),
    (false, Codec.Wma,        Container.Other, 256_000,  CassetteKind.Ahf),
    (false, Codec.HeAac,      Container.Other, 256_001,  CassetteKind.Jhf),
    (false, Codec.Unknown,    Container.Other, 0,        CassetteKind.Chf),
};
foreach (var (hires, codec, container, bitrate, want) in table)
{
    var got = CassetteChoice.Choose(hires, codec, container, bitrate);
    Check($"{codec}{(hires ? " hi-res" : "")}{(container == Container.Aiff ? " AIFF" : "")} {bitrate / 1000}к",
        got.Kind == want, $"→ {got.Kind} ({got.Reason})");
}

Check("Metal Master — единственная без исполнителя", CassetteLayout.TextModelFor(CassetteKind.MetalMaster).ArtistBaseline is null);
foreach (var maker in Enum.GetValues<CassetteMaker>())
{
    var shown = CassetteChoice.Series(CassetteMaker.Sony).Select(k => CassetteChoice.Dress(k, maker)).ToArray();
    Check(CassetteChoice.Name(maker) + ": каждая кассета серии достаётся какому-то качеству, у каждой своё имя и звук",
        shown.Distinct().OrderBy(k => k).SequenceEqual(CassetteChoice.Series(maker).OrderBy(k => k)) && CassetteChoice.Series(maker).All(k => CassetteChoice.ByName(CassetteChoice.FileName(k)) == k));
}
CassetteChoice.Pinned = CassetteKind.BasfMaster;
Check("одна кассета для всех файлов", Enum.GetValues<CassetteKind>().All(k => CassetteChoice.Dress(k) == CassetteKind.BasfMaster));
CassetteChoice.Pinned = null;
{
    string pictures = AppContext.BaseDirectory;
    while (pictures.Length > 3 && !Directory.Exists(Path.Combine(pictures, "assets", "cassette"))) pictures = Path.GetDirectoryName(pictures.TrimEnd('\\', '/')) ?? "";
    string Asset(string p) => Path.Combine(pictures, "assets", p);
    var lost = Enum.GetValues<CassetteKind>().SelectMany(k => new[] { "cassette/pictures/" + CassetteChoice.FileName(k) + ".jpg" }.Concat(!OpenReels.Has(k) ? Array.Empty<string>()
        : new[] { OpenReels.Back(k), OpenReels.Front(k), OpenReels.Hub(k, false), OpenReels.Hub(k, true), OpenReels.Pack(k) }.SelectMany(p => new[] { p + ".jpg", p + "_a.png" }))).Where(p => !File.Exists(Asset(p))).ToArray();
    Check("картинки есть у всех кассет", lost.Length == 0, string.Join(", ", lost));
}
foreach (var basf in new[] { CassetteKind.BasfSuper, CassetteKind.BasfChrome, CassetteKind.BasfReference, CassetteKind.BasfMetal })
    Check("BASF: " + basf + " — своя картинка, тёмная наклейка со светлым текстом", CassetteChoice.FileName(basf).StartsWith("basf_") && CassetteLayout.TextModelFor(basf).Color != 0xFF141414);
{
    var (s0, take0) = OpenReels.Packs(CassetteKind.EcpGreen, 0); var (s1, take1) = OpenReels.Packs(CassetteKind.EcpGreen, 1); var (sHalf, takeHalf) = OpenReels.Packs(CassetteKind.EcpGreen, 0.5);
    Check("ECP: плёнка переходит с левой катушки на правую, её количество постоянно", s0 == 262 && Math.Abs(take0 - 122) < 1e-9 && Math.Abs(s1 - 122) < 1e-9 && take1 == 262
        && Math.Abs(sHalf - takeHalf) < 1e-9 && sHalf + takeHalf < OpenReels.SupplyY - OpenReels.TakeUpY && Math.Abs(s0 * s0 + take0 * take0 - sHalf * sHalf - takeHalf * takeHalf) < 1e-6);
    // лента: касается мотков, не вылезает из корпуса и не рвётся на глаз ни в каком состоянии
    bool inside = true, smooth = true; double calm = 0, tight = 0, loops = 0;
    double Way((double X, double Y)[] p) => Enumerable.Range(1, p.Length - 1).Sum(i => Math.Sqrt(Math.Pow(p[i].X - p[i - 1].X, 2) + Math.Pow(p[i].Y - p[i - 1].Y, 2)));
    foreach (var kind in Enum.GetValues<CassetteKind>().Where(OpenReels.Has))
        foreach (double at in new[] { 0, 0.3, 1.0 })
            foreach (var (speed, lag, side) in new[] { (1.0, 0.0, (bool?)null), (0.68, 0.6, true), (0.68, 0.6, false), (0.7, 1.4, null) })
            {
                var lively = new OpenReels(); var motor = new ReelAnimator(); motor.SetState(PlayState.Playing);
                for (int ms = 0; ms < 1500; ms += 16) { lively.Sense(speed, lag, false, side); lively.Advance(ms, motor, kind, at, false); }
                var path = lively.Strands(kind, at, false).Single(); var (full, rest) = OpenReels.Packs(kind, at);
                inside &= Math.Abs(Math.Sqrt(Math.Pow(path[0].X - 321, 2) + Math.Pow(path[0].Y - OpenReels.SupplyY, 2)) - full) < 1e-6
                    && Math.Abs(Math.Sqrt(Math.Pow(path[^1].X - 321, 2) + Math.Pow(path[^1].Y - OpenReels.TakeUpY, 2)) - rest) < 1e-6 && path.All(p => p.X is > 4 and < 716 && p.Y is > 104 and < 1252);
                int run = path.Length / 2;                                       // прямой пробег вдоль головок — единственный длинный отрезок
                smooth &= Enumerable.Range(1, path.Length - 1).Where(i => i != run).All(i => Math.Abs(path[i].X - path[i - 1].X) + Math.Abs(path[i].Y - path[i - 1].Y) < 60);
                if (kind == CassetteKind.EcpGreen && at == 0.3) { if (side is null && lag == 0) calm = Way(path[run..]); else if (side == true) (loops, tight) = (Way(path[run..]), lively.Slack); }
                inside &= lively.Strands(kind, at, true).SelectMany(p => p).All(p => p.X is > 4 and < 716 && p.Y is > 104 and < 1252);
            }
    Check("лента сходит с мотков, остаётся внутри корпуса и у порванной, и у придержанной", inside && smooth, $"{inside} {smooth}");
    Check("придержали катушку — лишняя лента собирается петлями", loops > calm * 1.08 && tight > 0.8, $"{calm:F0} → {loops:F0}");
    var scrub = new OpenReels(); double sideA = scrub.SupplyAngle, sideB = scrub.TakeUpAngle; var slider = new[] { 0.2, 0.65, 0.31, 0.9, 0.05, 0.2 };
    for (int i = 1; i < slider.Length; i++) scrub.Scrub(i * 30, CassetteKind.EcpGreen, slider[i - 1], slider[i]);
    double Off(double v) => Math.Abs(((v % 360) + 540) % 360 - 180);
    var frames = new ReelAnimator(); foreach (int step in new[] { 700, -1300, 95, 505 }) frames.Turn(step);
    Check("ползунок: подёргали туда-сюда и вернули — катушки там же, где были", Off(scrub.SupplyAngle - sideA) < 1e-6 && Off(scrub.TakeUpAngle - sideB) < 1e-6 && frames.Level == 0);
    var shelf = new Showcase(); bool three = true, whole = true, named = true;
    foreach (var maker in Enum.GetValues<CassetteMaker>())
    {
        var series = CassetteChoice.Series(maker);
        named &= series.Select(CassetteChoice.Title).All(n => n != "") && series.Select(CassetteChoice.Title).Distinct().Count() == series.Length;
        foreach (var (pull, fling) in new[] { (0.4, 0.0), (0.7, 0.0), (1.2, 9.0), (-3.0, -20.0), (20.0, 5.0) })
        {
            shelf.Reset(series.Length, 1); shelf.Grab(); for (int i = 0; i < 10; i++) shelf.Drag(pull / 10); shelf.Release(fling);
            int frame = 0; while (shelf.Step(0.016) && frame < 200) frame++;
            whole &= frame < 120 && shelf.At == shelf.Front && shelf.At >= 0 && shelf.At <= series.Length - 1;
            three &= shelf.Order().Count(i => shelf.Place(i, 100, 0).Opacity > 0) <= 3 && shelf.Order()[^1] == shelf.Front;
        }
        shelf.Reset(series.Length, 0); shelf.Grab(); shelf.Drag(0.4); shelf.Release(0); while (shelf.Step(0.016)) { } whole &= shelf.Front == 0;
        shelf.Go(2); while (shelf.Step(0.016)) { } whole &= shelf.Front == 2;
    }
    var face = shelf.Place(2, 100, 0).Corners.Select(p => Showcase.Project(p, 100)).ToArray();
    Check("витрина: всегда встаёт ровно на кассету, видно не больше трёх, передняя без искажений",
        whole && three && named && Math.Abs(face[1].X - face[0].X - 100) < 1e-6 && Math.Abs(face[0].Y - face[1].Y) < 1e-6, $"{whole} {three} {named}");
    var reel = new ReelAnimator(); reel.SetState(PlayState.Playing);
    var open = new OpenReels(); double a = open.SupplyAngle, b = open.TakeUpAngle;
    open.Advance(0, reel, CassetteKind.EcpGreen, 0, false); open.Advance(50, reel, CassetteKind.EcpGreen, 0, false);
    double da = open.SupplyAngle - a, db = open.TakeUpAngle - b;
    open.Advance(100, reel, CassetteKind.EcpGreen, 0, true);
    Check("ECP: полный моток крутится медленнее, порванный стоит", da > 0 && Math.Abs(db / da - 262.0 / 122) < 1e-6 && Math.Abs(open.SupplyAngle - a - da) < 1e-9 && open.TakeUpAngle - b > db, $"{db / da:F2}");
}
Check("катушки: chf → chf", CassetteChoice.ReelStyle(CassetteKind.Chf) == "chf");
Check("катушки: metal → other", CassetteChoice.ReelStyle(CassetteKind.Metal) == "other");
Check("катушки: metal_master → metal_master", CassetteChoice.ReelStyle(CassetteKind.MetalMaster) == "metal_master");


// ── 1b. Параметры потока из заголовка файла ───────────────────────────────────
Console.WriteLine("\n1b. Заголовки файлов: частота, биты, битрейт");
string probeDir = Path.Combine(Path.GetTempPath(), "hoditman-streaminfo-" + Environment.ProcessId);
Directory.CreateDirectory(probeDir);

string wav96 = Path.Combine(probeDir, "pcm_96k_24.wav");
File.WriteAllBytes(wav96, MakeWave(96_000, 24));
Check("WAV 96к/24: частота и биты из fmt",
    StreamInfo.TryRead(wav96, out int r1, out int b1, out _) && r1 == 96_000 && b1 == 24, $"{r1} Гц / {b1} бит");

string wav44 = Path.Combine(probeDir, "pcm_44k_16.wav");
File.WriteAllBytes(wav44, MakeWave(44_100, 16));
Check("WAV 44.1к/16 читается",
    StreamInfo.TryRead(wav44, out int r2, out int b2, out _) && r2 == 44_100 && b2 == 16, $"{r2} Гц / {b2} бит");

string flac192 = Path.Combine(probeDir, "flac_192k_24.flac");
File.WriteAllBytes(flac192, MakeFlac(192_000, 24));
Check("FLAC 192к/24 из STREAMINFO",
    StreamInfo.TryRead(flac192, out int r3, out int b3, out _) && r3 == 192_000 && b3 == 24, $"{r3} Гц / {b3} бит");

string flac44 = Path.Combine(probeDir, "flac_44k_16.flac");
File.WriteAllBytes(flac44, MakeFlac(44_100, 16));
Check("FLAC 44.1к/16 из STREAMINFO",
    StreamInfo.TryRead(flac44, out int r4, out int b4, out _) && r4 == 44_100 && b4 == 16, $"{r4} Гц / {b4} бит");

string aiff96 = Path.Combine(probeDir, "pcm_96k_24.aiff");
File.WriteAllBytes(aiff96, MakeAiff(96_000, 24));
Check("AIFF 96к/24 из COMM",
    StreamInfo.TryRead(aiff96, out int r5, out int b5, out _) && Math.Abs(r5 - 96_000) <= 2 && b5 == 24, $"{r5} Гц / {b5} бит");

string mp3hi = Path.Combine(probeDir, "mp3_320.mp3");
File.WriteAllBytes(mp3hi, MakeMp3Frame(320, 44_100));
Check("MP3 320 кбит/с из первого кадра",
    StreamInfo.TryRead(mp3hi, out int r6, out _, out int br6) && r6 == 44_100 && br6 == 320_000, $"{r6} Гц, {br6 / 1000} кбит/с");

string mp3lo = Path.Combine(probeDir, "mp3_128.mp3");
File.WriteAllBytes(mp3lo, MakeMp3Frame(128, 44_100));
Check("MP3 128 кбит/с из первого кадра",
    StreamInfo.TryRead(mp3lo, out _, out _, out int br7) && br7 == 128_000, $"{br7 / 1000} кбит/с");

Check("hi-res FLAC 192/24 → кассета Metal",
    new TrackInfo { Path = flac192 }.Decision.Kind == CassetteKind.Metal,
    new TrackInfo { Path = flac192 }.Decision.ToString());
Check("FLAC 44.1/16 → кассета UCX",
    new TrackInfo { Path = flac44 }.Decision.Kind == CassetteKind.Ucx,
    new TrackInfo { Path = flac44 }.Decision.ToString());
Check("WAV 96/24 → кассета Metal (hi-res PCM)",
    new TrackInfo { Path = wav96 }.Decision.Kind == CassetteKind.Metal,
    new TrackInfo { Path = wav96 }.Decision.ToString());
Check("WAV 44.1/16 → кассета DUAD",
    new TrackInfo { Path = wav44 }.Decision.Kind == CassetteKind.Duad,
    new TrackInfo { Path = wav44 }.Decision.ToString());
Check("MP3 320 → кассета JHF",
    new TrackInfo { Path = mp3hi }.Decision.Kind == CassetteKind.Jhf,
    new TrackInfo { Path = mp3hi }.Decision.ToString());
Check("MP3 128 → кассета CHF",
    new TrackInfo { Path = mp3lo }.Decision.Kind == CassetteKind.Chf,
    new TrackInfo { Path = mp3lo }.Decision.ToString());

// ── 2. Геометрия кассеты ──────────────────────────────────────────────────────
Console.WriteLine("\n2. Геометрия экрана кассеты (720×1280)");
Check("полотно 720×1280", CassetteLayout.CanvasWidth == 720 && CassetteLayout.CanvasHeight == 1280);
Check("катушки 175×792 в (240,286)",
    CassetteLayout.ReelFrame is { Left: 240, Top: 286, Right: 415, Bottom: 1078 });
Check("рамка other = (114,201,222,1161)", CassetteLayout.Other.Frame == new RectI(114, 201, 222, 1161));
Check("рамка ucx = (120,216,206,1148)", CassetteLayout.Ucx.Frame == new RectI(120, 216, 206, 1148));
Check("рамка metal = (66,211,174,1091)", CassetteLayout.Metal.Frame == new RectI(66, 211, 174, 1091));
Check("рамка metal_master = (108,558,159,1170)", CassetteLayout.MetalMaster.Frame == new RectI(108, 558, 159, 1170));
Check("кегль metal/other 40, ucx 31.5", Math.Abs(CassetteLayout.Metal.TextSize - 40) < 1e-6 && Math.Abs(CassetteLayout.Ucx.TextSize - 31.5) < 1e-6);

// ── 3. Анимация катушек ──────────────────────────────────────────────────────
Console.WriteLine("\n3. Анимация катушек");
Check("57 кадров, 6.3158° на кадр", ReelAnimator.FrameCount == 57 && Math.Abs(ReelAnimator.DegreesPerFrame - 360.0 / 57) < 1e-9);
Check("19 кадров = визуальный период (3 спицы)", ReelAnimator.FramesPerVisiblePeriod == 19);
var anim = new ReelAnimator();
anim.Start(3000, reversed: false);
Check("play: 3000 мс на оборот", Math.Abs(anim.DurationMillisPerTurn - 3000) < 1e-6);
anim.Start(1000, reversed: true);
Check("перемотка назад: 1000 мс и реверс", Math.Abs(anim.DurationMillisPerTurn - 1000) < 1e-6 && anim.IsReversed);
Check("сдвиг 3 кадра вперёд", ReelAnimator.FrameAfter(0, 3, false) == 3);
Check("реверс 2 кадра с нуля → 55", ReelAnimator.FrameAfter(0, 2, true) == 55);
Check("модуль 57: 56 + 2 → 1", ReelAnimator.FrameAfter(56, 2, false) == 1);
anim.Stop();
Check("пауза останавливает", !anim.IsRunning);

// ── 4. Эквалайзер ────────────────────────────────────────────────────────────
Console.WriteLine("\n4. Эквалайзер: 10 полос, ±20 дБ");
var eq = new Equalizer10();
eq.Configure(48_000);
Check("частоты 31…16к", Equalizer10.Frequencies[0] == 31 && Equalizer10.Frequencies[9] == 16_000);
eq.SetGain(0, 99);
Check("клип до +20", eq[0] == 20);
eq.SetGain(0, -99);
Check("клип до −20", eq[0] == -20);
eq.ApplyPreset(EqPreset.Bright);
Check("пресет Bright включает EQ", eq.Enabled && eq.Preset == EqPreset.Bright);
double low = eq.ResponseDb(31), mid = eq.ResponseDb(1000), high = eq.ResponseDb(16000);
Check("Bright: ВЧ подняты сильнее НЧ", high > low && high > mid, $"31Гц {low:F1} дБ, 1к {mid:F1} дБ, 16к {high:F1} дБ");
eq.SetGain(5, 12);
Check("правка полосы → Custom 1", eq.Preset == EqPreset.Custom1);
eq.SetEnabled(false);
Check("выключенный EQ прозрачен", Math.Abs(eq.ResponseDb(1000)) < 1e-9);

// ── 5. Deep Bass / Bass Phase / Normalizer ────────────────────────────────────
Console.WriteLine("\n5. Deep Bass, Bass Phase, Dynamic Normalizer");
var bass = new DeepBass();
bass.Configure(48_000);
bass.SetLevel(10);
Check("Deep Bass +10 поднимает низ (полка)", bass.ResponseDb(20) > 8 && bass.ResponseDb(62) > 3, $"20Гц {bass.ResponseDb(20):F1} дБ, 62Гц {bass.ResponseDb(62):F1} дБ");
Check("Deep Bass не трогает 4 кГц", Math.Abs(bass.ResponseDb(4000)) < 1.0);

var dc = new BassPhaseLinearizer();
dc.Configure(48_000);
dc.SetEnabled(true);
dc.SetType(BassPhaseType.TypeCStandard);
Check("Bass Phase C: ненулевая групповая задержка на 40 Гц", Math.Abs(dc.GroupDelayMs(40)) > 0.01, $"{dc.GroupDelayMs(40):F3} мс");

var norm = new DynamicNormalizer();
norm.Configure(48_000);
norm.SetEnabled(true);
float peak = 0;
for (int i = 0; i < 48_000 * 5; i++) { float nl = 0.05f, nr = 0.05f; norm.Process(ref nl, ref nr); peak = Math.Max(peak, Math.Abs(nl)); }
Check("Normalizer подтягивает тихий сигнал вверх", peak > 0.05f, $"0.05 → {peak:F3}");

// каналы не смешиваются: синус только слева → справа тишина (раньше у EQ / Deep Bass / Bass Phase
// был общий фильтр на L и R — частоты съезжали, разница каналов искажалась)
{
    var stereo = new DspChain();
    stereo.Configure(48_000);
    stereo.Equalizer.ApplyPreset(EqPreset.Bright);
    stereo.DeepBass.SetLevel(10);
    stereo.BassPhase.SetEnabled(true);
    stereo.BassPhase.SetType(BassPhaseType.TypeCHigh);
    var buf = new float[2 * 48_000];
    for (int i = 0; i < 48_000; i++) buf[2 * i] = 0.2f * MathF.Sin(2 * MathF.PI * 100f * i / 48_000f);
    stereo.ProcessInterleaved(buf);
    float leak = 0, left = 0;
    for (int i = 0; i < 48_000; i++) { leak = Math.Max(leak, Math.Abs(buf[2 * i + 1])); left = Math.Max(left, Math.Abs(buf[2 * i])); }
    Check("EQ + Deep Bass + Bass Phase: каналы не смешиваются", leak < 1e-6f && left > 0.05f, $"слева {left:F3}, справа {leak:E1}");

    // Deep Bass +10 точно на своей частоте (с общим фильтром полка съезжала вдвое ниже)
    var cb = new DspChain();
    cb.Configure(48_000);
    cb.DeepBass.SetLevel(10);
    cb.ProcessInterleaved(new float[2 * 4800]);      // запас по уровню устанавливается плавно — прогрев
    double Gain(double f)
    {
        var b = new float[2 * 48_000];
        for (int i = 0; i < 48_000; i++) b[2 * i] = b[2 * i + 1] = 0.01f * MathF.Sin((float)(2 * Math.PI * f * i / 48_000));
        cb.ProcessInterleaved(b);
        float m = 0;
        for (int i = 24_000; i < 48_000; i++) m = Math.Max(m, Math.Abs(b[2 * i]));
        return 20 * Math.Log10(m / 0.01);
    }
    double g40 = Gain(40), g1k = Gain(1000);
    Check("Deep Bass +10 в цепочке: 40 Гц поднят на ≈ ResponseDb", Math.Abs((g40 - g1k) - (cb.DeepBass.ResponseDb(40) - cb.DeepBass.ResponseDb(1000))) < 1.0,
        $"40 Гц {g40:+0.0;-0.0} дБ, 1 кГц {g1k:+0.0;-0.0} дБ, полка по расчёту {cb.DeepBass.ResponseDb(40) - cb.DeepBass.ResponseDb(1000):+0.0} дБ (запас {cb.HeadroomDb:F1} дБ)");

    // громкий трек + Deep Bass +10 + EQ: на выходе нет перегруза, ограничитель держит потолок
    var hot = new DspChain();
    hot.Configure(48_000);
    hot.DeepBass.SetLevel(10);
    hot.Equalizer.ApplyPreset(EqPreset.Excited);
    float outPeak = 0, clipped = 0;
    for (int blk = 0; blk < 20; blk++)
    {
        var b = new float[2 * 4800];
        for (int i = 0; i < 4800; i++)
        {
            int n = blk * 4800 + i;
            float x = 0.6f * MathF.Sin(2 * MathF.PI * 50f * n / 48_000f) + 0.38f * MathF.Sin(2 * MathF.PI * 3000f * n / 48_000f);
            b[2 * i] = x; b[2 * i + 1] = -x;
        }
        hot.ProcessInterleaved(b);
        foreach (var v in b) { outPeak = Math.Max(outPeak, Math.Abs(v)); if (Math.Abs(v) >= 0.999f) clipped++; }
    }
    Check("громкий трек + Deep Bass +10 + EQ: ниже 0 дБFS без среза", outPeak <= hot.Limiter.Ceiling + 1e-4f && clipped == 0,
        $"пик {20 * Math.Log10(outPeak):F2} дБFS, запас {hot.HeadroomDb:F1} дБ, ограничитель {hot.Limiter.LastReductionDb:F1} дБ");

    // без эффектов и на тихом сигнале цепочка прозрачна (ограничитель не трогает, только задержка)
    var clean = new DspChain();
    clean.Configure(48_000);
    var cbuf = new float[2 * 4800];
    for (int i = 0; i < 4800; i++) cbuf[2 * i] = cbuf[2 * i + 1] = 0.5f * MathF.Sin(2 * MathF.PI * 440f * i / 48_000f);
    var copy = (float[])cbuf.Clone();
    clean.ProcessInterleaved(cbuf);
    int lag = (int)Math.Round(48_000 * clean.Limiter.LookaheadMs / 1000);
    float err = 0;
    for (int i = lag; i < 4800; i++) err = Math.Max(err, Math.Abs(cbuf[2 * i] - copy[2 * (i - lag)]));
    Check("без эффектов цепочка прозрачна", err < 1e-6f, $"отличие {err:E1}");
}

// плавный эквалайзер: полоса 1 кГц 0 → +12 дБ не прыгает, а нарастает за десятки миллисекунд
{
    var eqs = new Equalizer10();
    eqs.Configure(48_000);
    eqs.SetEnabled(true);
    eqs.SnapToTarget();
    for (int i = 0; i < 4800; i++) { float a = 0.05f * MathF.Sin(2 * MathF.PI * 1000f * i / 48_000f), b = a; eqs.Process(ref a, ref b); }
    eqs.SetGain(5, 12);
    var after = new float[24_000];
    for (int i = 0; i < after.Length; i++)
    {
        float a = 0.05f * MathF.Sin(2 * MathF.PI * 1000f * (i + 4800) / 48_000f), b = a;
        eqs.Process(ref a, ref b);
        after[i] = a;
    }
    double Level(int from, int n) { double m = 0; for (int i = from; i < from + n; i++) m = Math.Max(m, Math.Abs(after[i])); return 20 * Math.Log10(m / 0.05); }
    double early = Level(0, 480), late = Level(19_200, 4800);
    Check("EQ меняется плавно (первые 10 мс — ещё не полный подъём)", early < 6 && late > 11, $"первые 10 мс {early:+0.0} дБ, через 400 мс {late:+0.0} дБ");
    Check("EQ доходит до цели", !eqs.IsMoving);
}

// ведение ползунков: настройки применяются каждые 10 мс (как SoundWindow → ApplySettings),
// сигнал не должен давать скачков (раньше — сброс фильтров и пропуски = хруст)
{
    var live = new DspChain();
    live.Configure(48_000);
    var st = new SoundSettings { EqualizerEnabled = true, EqPreset = EqPreset.Custom1, BassPhaseEnabled = true };
    st.ApplyTo(live);
    float prev = 0, maxJump = 0;
    int n = 0;
    for (int blk = 0; blk < 200; blk++)
    {
        st.EqGains[4] = (int)(12 * Math.Sin(blk / 15.0));      // 500 Гц туда-сюда
        st.DeepBassLevel = (int)(10 * Math.Sin(blk / 23.0));
        st.ApplyTo(live);
        var b = new float[2 * 480];
        for (int i = 0; i < 480; i++, n++) b[2 * i] = b[2 * i + 1] = 0.25f * MathF.Sin(2 * MathF.PI * 200f * n / 48_000f);
        live.ProcessInterleaved(b);
        for (int i = 0; i < 480; i++)
        {
            if (blk > 2) maxJump = Math.Max(maxJump, Math.Abs(b[2 * i] - prev));
            prev = b[2 * i];
        }
    }
    // синус 200 Гц с амплитудой до ~0.8 (подъёмы) меняется за отсчёт не больше 2π·200/48000·0.8 ≈ 0.021
    Check("ползунки во время игры: без скачков сигнала", maxJump < 0.03f, $"наибольший скачок за отсчёт {maxJump:F4}");
}

// ── 6. Vinyl Processor по настоящему vinyl_types.csv ─────────────────────────
Console.WriteLine("\n6. Vinyl Processor: коэффициенты из vendor/etc/vinyl_types.csv");
string csvPath = Path.Combine(AppContext.BaseDirectory, "vinyl_types.csv");
if (!File.Exists(csvPath)) csvPath = Path.Combine("..", "..", "..", "..", "..", "vendor", "etc", "vinyl_types.csv");
if (File.Exists(csvPath))
{
    using var reader = new StreamReader(csvPath);
    var vinyl = new VinylProcessor();
    vinyl.LoadCsv(reader);
    vinyl.Configure(48_000);
    Check("профили прочитаны (20 типов)", vinyl.Profiles.Count == 20, $"{vinyl.Profiles.Count} шт.");

    // соответствие «тип из приложения → строка CSV» и набор включённых блоков
    var expect = new (VinylType type, int row, string blocks)[]
    {
        (VinylType.Standard, 1, "vib+arm+stylus+surface_noise+cartridge"),
        (VinylType.ArmResonance, 2, "arm+cartridge"),
        (VinylType.Turntable, 3, "vib+cartridge"),
        (VinylType.SurfaceNoise, 4, "stylus+surface_noise+cartridge"),
    };
    foreach (var (type, row, blocks) in expect)
    {
        var profile = vinyl.Profiles.FirstOrDefault(p => p.Index == row);
        Check($"{type} → строка CSV {row}: блоки {blocks}",
            profile is not null && profile.EnabledBlocks() == blocks,
            profile is null ? "нет строки" : "фактически " + profile.EnabledBlocks());
    }

    vinyl.SetEnabled(true);
    foreach (var type in new[] { VinylType.Standard, VinylType.ArmResonance, VinylType.Turntable, VinylType.SurfaceNoise })
    {
        vinyl.SetType(type);
        double noise = 0, diff = 0, sig = 0;
        for (int i = 0; i < 48_000; i++) { float l0 = vinyl.Process(0, 0, out _); noise += l0 * l0; }
        for (int i = 0; i < 48_000; i++)
        {
            float x = 0.3f * MathF.Sin(2 * MathF.PI * 80f * i / 48_000f) + 0.1f * MathF.Sin(2 * MathF.PI * 2600f * i / 48_000f);
            float y = vinyl.Process(x, x, out _);
            diff += (y - x) * (y - x); sig += x * x;
        }
        double noiseDb = 10 * Math.Log10(noise / 48_000 + 1e-20), diffDb = 10 * Math.Log10(diff / sig + 1e-20);
        Console.WriteLine($"  {type,-13} шум в паузе {noiseDb:F0} дБFS, отличие от исходника {diffDb:F0} дБ");
    }
    vinyl.SetType(VinylType.Standard);
    {
        double noise = 0;
        for (int i = 0; i < 48_000; i++) { float l0 = vinyl.Process(0, 0, out _); noise += l0 * l0; }
        double noiseDb = 10 * Math.Log10(noise / 48_000 + 1e-20);
        Check("Vinyl Standard: шум поверхности слышен в паузе", noiseDb > -75 && noiseDb < -35, $"{noiseDb:F0} дБFS");
    }
    Check("тип Standard берёт строку 1", vinyl.Current?.Index == 1, "строка " + (vinyl.Current?.Index.ToString() ?? "?"));
    var standard = vinyl.ResponseDb(50);
    vinyl.SetType(VinylType.ArmResonance);
    Check("тип Arm resonance берёт строку 2", vinyl.Current?.Index == 2);
    var arm = vinyl.ResponseDb(50);
    Check("у типов разные АЧХ", Math.Abs(standard - arm) > 0.01,
        $"Standard {standard:F2} дБ, Arm {arm:F2} дБ (50 Гц)");

    // прогон сигнала: не должно быть NaN и разноса
    vinyl.SetType(VinylType.SurfaceNoise);
    float vinylPeak = 0;
    for (int i = 0; i < 48000; i++)
    {
        float x = 0.3f * MathF.Sin(2 * MathF.PI * 1000f * i / 48000f);
        float l = vinyl.Process(x, x, out float r);
        vinylPeak = Math.Max(vinylPeak, Math.Max(Math.Abs(l), Math.Abs(r)));
    }
    Check("обработка без NaN и без разноса", !float.IsNaN(vinylPeak) && vinylPeak < 8f, $"пик {vinylPeak:F2}");

    // громкий источник (синус 1 кГц, −1 дБFS — как мастеринг современной музыки) не должен
    // перегружать Vinyl: уровень почти не меняется, 3-я гармоника (признак клиппинга) ниже −60 дБ
    static double Tone(float[] y, double f, double fs)
    {
        double re = 0, im = 0;
        for (int i = 0; i < y.Length; i++) { re += y[i] * Math.Cos(2 * Math.PI * f * i / fs); im += y[i] * Math.Sin(2 * Math.PI * f * i / fs); }
        return 2 * Math.Sqrt(re * re + im * im) / y.Length;
    }
    foreach (var type in new[] { VinylType.Standard, VinylType.ArmResonance, VinylType.Turntable, VinylType.SurfaceNoise })
    {
        vinyl.SetAmount(0);      // выраженность 0 % — уровни строго из CSV
        // АЧХ всего Vinyl по синусам: окраска картриджа и вибрации, без сильных подъёмов
        // (раньше «резонанс тонарма» поднимал верха до +9 дБ и громкие треки хрипели)
        vinyl.SetType(type);
        var row = new System.Text.StringBuilder();
        double worst = 0;
        foreach (double f in new[] { 20.0, 60, 150, 500, 1000, 2000, 5000, 10000, 16000 })
        {
            for (int i = 0; i < 24000; i++) vinyl.Process(0, 0, out _);
            var yy = new float[48000];
            for (int i = 0; i < yy.Length; i++) { float x = 0.1f * MathF.Sin((float)(2 * Math.PI * f * i / 48000)); yy[i] = vinyl.Process(x, x, out _); }
            double db = 20 * Math.Log10(Tone(yy, f, 48000) / 0.1);
            worst = Math.Max(worst, Math.Abs(db));
            row.Append($" {f / 1000:0.##}k:{db:+0.0;-0.0}");
        }
        Check($"Vinyl {type} (0 %): окраска умеренная (±4 дБ)", worst < 4, row.ToString().Trim());
    }
    // выраженность по умолчанию (50 %): «виниловый» подъём верхов слышен, но без перебора
    vinyl.SetAmount(0.5);
    vinyl.SetType(VinylType.Standard);
    {
        double At(double f)
        {
            for (int i = 0; i < 24000; i++) vinyl.Process(0, 0, out _);
            var yy = new float[48000];
            for (int i = 0; i < yy.Length; i++) { float x = 0.1f * MathF.Sin((float)(2 * Math.PI * f * i / 48000)); yy[i] = vinyl.Process(x, x, out _); }
            return 20 * Math.Log10(Tone(yy, f, 48000) / 0.1);
        }
        double hi = At(10000), oneK = At(1000);
        Check("Vinyl Standard 50 %: верха подняты на 3…10 дБ", hi - oneK > 3 && hi - oneK < 10, $"10 кГц {hi:+0.0} дБ, 1 кГц {oneK:+0.0} дБ");
    }
    vinyl.SetAmount(0);
    foreach (var type in new[] { VinylType.Standard, VinylType.ArmResonance, VinylType.Turntable, VinylType.SurfaceNoise })
    {
        vinyl.SetType(type);
        for (int i = 0; i < 48000; i++) vinyl.Process(0, 0, out _);      // прогрев фильтров
        const float amp = 0.891f;
        var y = new float[48000];
        for (int i = 0; i < y.Length; i++)
        {
            float x = amp * MathF.Sin(2 * MathF.PI * 1000f * i / 48000f);
            y[i] = vinyl.Process(x, x, out _);
        }
        double fund = Tone(y, 1000, 48000), h3 = Tone(y, 3000, 48000);
        double gainDb = 20 * Math.Log10(fund / amp), h3Db = 20 * Math.Log10(Math.Max(h3, 1e-9) / fund);
        Check($"Vinyl {type}: громкий источник без перегруза", Math.Abs(gainDb) < 3 && h3Db < -50,
            $"усиление {gainDb:+0.0;-0.0} дБ, 3-я гармоника {h3Db:F0} дБ");
    }
}
else
{
    Console.WriteLine("  (vinyl_types.csv не найден — проверка Vinyl пропущена)");
}

OrderChecks.Run((what, ok) => Check(what, ok));
FlacChecks.Run((what, ok, info) => Check(what, ok, info));
ShakeChecks.Run((what, ok, info) => Check(what, ok, info));

// ── 6c. RXT: сверка с кодом Sony (эталон из эмулятора) ──────────────────────
Console.WriteLine("\n6c. RXT: _out/rxt/rxt_rooms.bin + эталон rxt_ref48.bin (код Sony в эмуляторе ARM64)");
{
    string? dir = null;
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && dir is null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "_out", "rxt", "rxt_rooms.bin"))) dir = Path.Combine(d.FullName, "_out", "rxt");
    if (dir is not null && File.Exists(Path.Combine(dir, "rxt_ref48.bin")))
    {
        var irBytes = File.ReadAllBytes(Path.Combine(dir, "rxt_rooms.bin"));
        var data = RxtData.Parse(irBytes);
        Check("RXT: 8 записей (Студия/Клуб/Зал/линеаризация × 44,1/48)", data.Count == 8, data.Count.ToString());
        var refb = File.ReadAllBytes(Path.Combine(dir, "rxt_ref48.bin"));
        int frames = BitConverter.ToInt32(refb, 4);
        float[] Read(int block) { var a = new float[frames * 2]; Buffer.BlockCopy(refb, 8 + block * frames * 8, a, 0, frames * 8); return a; }
        var input = Read(0);
        var modes = new[] { (RxtMode.Studio, 1, -40.0), (RxtMode.Club, 2, -40.0), (RxtMode.Hall, 3, -35.0) };
        foreach (var (mode, idx, limit) in modes)
        {
            var expect = Read(idx);
            var v = new RxtProcessor();
            v.Load(irBytes);
            v.Configure(48_000);
            v.SetMode(mode);
            var got = new float[frames * 2];
            for (int n = 0; n < frames; n++)
            {
                float l = input[2 * n], r = input[2 * n + 1];
                v.Process(ref l, ref r);
                got[2 * n] = l; got[2 * n + 1] = r;
            }
            double err = 0, sig = 0;
            int lat = RxtProcessor.Block;
            for (int n = 4 * lat; n < frames - lat; n++)
                for (int c = 0; c < 2; c++)
                {
                    double e = got[2 * (n + lat) + c] - expect[2 * n + c];
                    err += e * e; sig += expect[2 * n + c] * expect[2 * n + c];
                }
            double db = 10 * Math.Log10(err / sig + 1e-30);
            Check($"RXT {mode}: повторяет код Sony (ошибка < {limit} дБ)", db < limit, $"{db:F1} дБ");
        }
        // выключено — без изменений и без задержки
        var off = new RxtProcessor(); off.Load(irBytes); off.Configure(48_000);
        float ol = 0.3f, or = -0.2f; off.Process(ref ol, ref or);
        Check("RXT выключен — сигнал без изменений", ol == 0.3f && or == -0.2f && off.LatencySamples == 0);

        // 96 кГц: отклик пересчитан, АЧХ на 1/5 кГц как на 48 кГц
        double Resp(double fs, double f)
        {
            var v = new RxtProcessor(); v.Load(irBytes); v.Configure(fs); v.SetMode(RxtMode.Studio);
            int n = 16 * RxtProcessor.Block;
            double re = 0, im = 0;
            for (int i = 0; i < n; i++)
            {
                float l = i == 0 ? 1f : 0f, r = l;
                v.Process(ref l, ref r);
                double w = 2 * Math.PI * f / fs * (i - RxtProcessor.Block);
                re += l * Math.Cos(w); im -= l * Math.Sin(w);
            }
            return 10 * Math.Log10(re * re + im * im);
        }
        double d1 = Resp(96_000, 1000) - Resp(48_000, 1000), d5 = Resp(96_000, 5000) - Resp(48_000, 5000);
        Check("RXT 96 кГц: АЧХ как на 48 кГц (1 и 5 кГц, ±0,5 дБ)", Math.Abs(d1) < 0.5 && Math.Abs(d5) < 0.5, $"{d1:F2} / {d5:F2} дБ");

        var vChain = new DspChain();
        vChain.Configure(48_000);
        vChain.Rxt.Load(irBytes);
        new SoundSettings { RxtMode = RxtMode.Hall }.ApplyTo(vChain);
        Check("RXT в цепочке: режим из настроек", vChain.Rxt.Enabled && vChain.Rxt.Mode == RxtMode.Hall);
        new SoundSettings { RxtMode = RxtMode.Hall, DirectSource = true }.ApplyTo(vChain);
        Check("RXT: Direct Source выключает", !vChain.Rxt.Enabled);
        var js = SoundSettings.FromJson(new SoundSettings { RxtMode = RxtMode.Club }.ToJson());
        Check("RXT сохраняется в настройках", js.RxtMode == RxtMode.Club);
    }
    else Console.WriteLine("  (rxt_rooms.bin / rxt_ref48.bin не найдены — проверка RXT пропущена)");
}

// ── 7. HFX и цепочка ───────────────────────────────────────────────────────
Console.WriteLine("\n7. HFX (эмуляция) и цепочка эффектов");
var hfxEmu = new HfxProcessor();
hfxEmu.Configure(48_000);
hfxEmu.SetMode(HfxProcessor.Mode.Emulated);
Check("HFX ×2 апсемплинг", Math.Abs(hfxEmu.UpsampleFactor - 2) < 1e-9);
float energy = 0;
for (int i = 0; i < 4000; i++)
{
    float x = MathF.Sin(2 * MathF.PI * 1000f * i / 48_000f);
    energy += Math.Abs(hfxEmu.ProcessMono(x));
}
Check("HFX выдаёт сигнал (не тишину)", energy > 1, $"сумма |y| = {energy:F1}");

var chain = new DspChain();
chain.Configure(48_000);
var settings = new SoundSettings
{
    EqualizerEnabled = true, EqPreset = EqPreset.Vocal, HfxEnabled = true,
    BassPhaseEnabled = true, VinylEnabled = true, NormalizerEnabled = true, DeepBassLevel = 4
};
settings.ApplyTo(chain);
Check("настройки применились", chain.Equalizer.Enabled && chain.BassPhase.Enabled && chain.Normalizer.Enabled);
var block = new float[960];
for (int i = 0; i < block.Length; i += 2)
{
    block[i] = MathF.Sin(i * 0.01f) * 0.3f;
    block[i + 1] = block[i];
}
chain.ProcessInterleaved(block);
Check("блок обработан без NaN", block.All(v => !float.IsNaN(v) && Math.Abs(v) < 4f));

var json = settings.ToJson();
var back = SoundSettings.FromJson(json);
Check("настройки сериализуются", back.EqPreset == EqPreset.Vocal && back.DeepBassLevel == 4, $"{json.Length} байт JSON");

// ── 8. Библиотека ───────────────────────────────────────────────────────────
Console.WriteLine("\n8. Определение кодека по файлу");
var t1 = new TrackInfo { Path = "music/song.flac", Bitrate = 900_000, BitDepth = 24, SampleRate = 96_000 };
Check("FLAC 24/96 → hi-res + Metal", t1.Decision.Kind == CassetteKind.Metal, t1.Decision.Reason);
var t2 = new TrackInfo { Path = "music/song.flac", BitDepth = 16, SampleRate = 44_100 };
Check("FLAC 16/44.1 → UCX", t2.Decision.Kind == CassetteKind.Ucx);
var t3 = new TrackInfo { Path = "music/song.mp3", Bitrate = 96_000 };
Check("MP3 96к → CHF", t3.Decision.Kind == CassetteKind.Chf);
var t4 = new TrackInfo { Path = "music/song.mp3", Bitrate = 320_000 };
Check("MP3 320к → JHF", t4.Decision.Kind == CassetteKind.Jhf);
var t5 = new TrackInfo { Path = "music/take.dsf" };
Check(".dsf → DSD → Metal Master", t5.Decision.Kind == CassetteKind.MetalMaster);
var t6 = new TrackInfo { Path = "music/rec.aiff", BitDepth = 16, SampleRate = 44_100 };
Check(".aiff → UCX-S", t6.Decision.Kind == CassetteKind.UcxS);
Check("APE не декодируется платформой", !TrackInfo.IsPlayableByPlatform("x.ape") && TrackInfo.IsPlayableByPlatform("x.flac"));


// ── 9. HFX AI: настоящая модель из прошивки ────────────────────────────────
Console.WriteLine("\n9. HFX AI: разбор vendor/etc/hfx_net.bin и прогон сети");
string binPath = Path.Combine(AppContext.BaseDirectory, "hfx_net.bin");
string dcfgPath = Path.Combine(AppContext.BaseDirectory, "hfx_net.cfg");
if (!File.Exists(binPath))
{
    binPath = Path.Combine("..", "..", "..", "..", "..", "vendor", "etc", "hfx_net.bin");
    dcfgPath = Path.Combine("..", "..", "..", "..", "..", "vendor", "etc", "hfx_net.cfg");
}
if (File.Exists(binPath))
{
    byte[] bin = File.ReadAllBytes(binPath);
    byte[] dcfg = File.Exists(dcfgPath) ? File.ReadAllBytes(dcfgPath) : new byte[20];
    Check("файл 60 000 байт", bin.Length == 60000, bin.Length.ToString());

    var container = Hoditman.Core.Sound.Hfx.HfxAiContainer.Parse(bin, dcfg);
    Check("контейнер: 8 моделей stdres", container.StandardModels.Count == 8, container.StandardModels.Count.ToString());
    Check("контейнер: highres-модель есть", container.HighResModel is not null);
    Check("dcfg = 5 полей", container.Dcfg.Length == 5, string.Join(",", container.Dcfg));

    var first = container.StandardModels[0];
    Check("сеть: 12 свёрток", first.ConvolutionCount == 12, first.ConvolutionCount.ToString());
    Check("сеть: 24 полосы на входе", first.BandCount == 24, first.BandCount.ToString());
    Check("сеть: регрессия и число предсказываемых полос", first.Regression is not null && first.PredictedBands == 8,
        "A=" + first.PredictedBands);

    // структурная проверка «A = C» (у последней свёртки out_ch == вход регрессии) по всем 8 моделям
    bool acOk = true;
    var areas = new List<int>();
    foreach (var net in container.StandardModels)
    {
        var lastConv = net.Layers.OfType<Hoditman.Core.Sound.Hfx.ConvLayer>().LastOrDefault();
        if (lastConv is null || net.Regression is null) { acOk = false; break; }
        if (lastConv.OutChannels != net.Regression.Inputs) acOk = false;
        areas.Add(net.Regression.Inputs);
    }
    Check("во всех 8 моделях out_ch последней свёртки = C регрессии", acOk, "A = " + string.Join(",", areas));

    // веса первой свёртки: у автора разбора min −57, max 67, std 9.27 (int8 до де-квантования)
    var conv0 = first.Layers.OfType<Hoditman.Core.Sound.Hfx.ConvLayer>().First();
    int wmin = conv0.Weights.Min(), wmax = conv0.Weights.Max();
    double wmean = conv0.Weights.Average(w => (double)w);
    double wstd = Math.Sqrt(conv0.Weights.Average(w => (w - wmean) * (w - wmean)));
    Check("веса первой свёртки 576 int8", conv0.Weights.Length == 576, conv0.Weights.Length.ToString());
    Check("диапазон весов как в отчёте (−57…67)", wmin == -57 && wmax == 67, $"{wmin}…{wmax}, std {wstd:F2}");
    Check("де-квантование 2^G", Math.Abs(conv0.DequantScale - MathF.Pow(2, conv0.QuantExp)) < 1e-9,
        $"G={conv0.QuantExp} → {conv0.DequantScale}");

    // прогон сети: 8 измеренных полос + нули
    var bands = new float[24];
    for (int i = 0; i < 8; i++) bands[i] = -20f - i * 5f;
    var predicted = first.Forward(bands);
    Check("прямой проход даёт 24 значения", predicted.Length == 24, predicted.Length.ToString());
    Check("выход без NaN/Inf", predicted.All(v => !float.IsNaN(v) && !float.IsInfinity(v)));
    Check("выход в разумном диапазоне (дБ)", predicted.All(v => Math.Abs(v) < 500),
        $"min {predicted.Min():F1}, max {predicted.Max():F1}");

    // сквозная проверка STFT/ISTFT: при Strength = 0 сигнал должен вернуться почти без изменений
    var ext = new Hoditman.Core.Sound.Hfx.HfxBandExtender(48_000, container) { Strength = 0f };
    int nrt = 4096;
    var rt = new float[nrt];
    for (int i = 0; i < nrt; i++) rt[i] = 0.3f * MathF.Sin(2 * MathF.PI * 1000f * i / 48_000f);
    var rtBefore = (float[])rt.Clone();
    ext.Process(rt);
    double e0 = 0, e1 = 0;
    for (int i = nrt / 4; i < nrt - nrt / 4; i++) { e0 += rtBefore[i] * rtBefore[i]; e1 += rt[i] * rt[i]; }
    double rtRatio = Math.Sqrt(e1 / Math.Max(e0, 1e-12));
    Check("STFT/ISTFT без обработки сохраняет уровень", Math.Abs(rtRatio - 1) < 0.15, $"отношение {rtRatio:F3}");

    // качество на «сжатом» материале: шумоподобный сигнал с жёстким срезом 16 кГц (как MP3 128).
    // Верх должен восстановиться ШУМОПОДОБНЫМ (не линиями — линии и были «металлом»),
    // по уровню — продолжением спектра, низ — без изменений.
    {
        static float[] BandNoise(int len, double topHz, int seed)
        {
            var rnd = new Random(seed);
            var x = new double[len];
            for (int s = 0; s < 600; s++)
            {
                double f = 200 * Math.Pow(topHz / 200, rnd.NextDouble());       // равномерно по октавам
                double a = 0.02 * Math.Pow(1000 / f, 0.35), ph = rnd.NextDouble() * 2 * Math.PI;
                double w = 2 * Math.PI * f / 48_000;
                for (int i = 0; i < len; i++) x[i] += a * Math.Sin(w * i + ph);
            }
            double peak = x.Max(Math.Abs);
            return x.Select(v => (float)(v * 0.5 / peak)).ToArray();          // пик 0,5
        }

        double Flatness(float[] sig, double lo, double hi)
        {
            const int n = 2048;
            double logSum = 0, linSum = 0; int cnt = 0;
            for (int start = 4096; start + n <= sig.Length; start += n)
            {
                var re = new double[n]; var im = new double[n];
                var spec = new System.Numerics.Complex[n];
                for (int i = 0; i < n; i++) spec[i] = sig[start + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)));
                spec = Dft(spec);
                for (int k = (int)(lo / 48_000 * n); k < (int)(hi / 48_000 * n); k++)
                {
                    double pw = spec[k].Magnitude * spec[k].Magnitude + 1e-24;
                    logSum += Math.Log(pw); linSum += pw; cnt++;
                }
            }
            return Math.Exp(logSum / cnt) / (linSum / cnt);
        }

        int len = 48_000;
        var probe = BandNoise(len, 16_000, 1);
        var probeBefore = (float[])probe.Clone();
        var probeExt = new Hoditman.Core.Sound.Hfx.HfxBandExtender(48_000, container) { Strength = 0.8f };
        probeExt.Process(probe);
        int lat0 = Hoditman.Core.Sound.Hfx.HfxBandExtender.LatencySamples;
        // первые ~0,25 с — поиск среза и прогрев сети (12 кадров по 128 отсчётов + удержание границы)
        var aligned = probe.Skip(lat0 + 12_000).ToArray();
        var reference = probeBefore.Skip(12_000).Take(aligned.Length).ToArray();

        double lowBefore = BandLevelOf(reference, 48_000, 2000);
        double lowAfter = BandLevelOf(aligned, 48_000, 2000);
        double edgeBefore = 10 * Math.Log10(Hoditman.Core.Sound.Hfx.HfxBandExtender.HighBandEnergy(reference, 48_000, 13_000)
                                            - Hoditman.Core.Sound.Hfx.HfxBandExtender.HighBandEnergy(reference, 48_000, 15_000) + 1e-20);
        double hfBefore0 = Hoditman.Core.Sound.Hfx.HfxBandExtender.HighBandEnergy(reference, 48_000, 17_000);
        double hfAfter0 = Hoditman.Core.Sound.Hfx.HfxBandExtender.HighBandEnergy(aligned, 48_000, 17_000)
                        - Hoditman.Core.Sound.Hfx.HfxBandExtender.HighBandEnergy(aligned, 48_000, 19_000);
        double restoredDb = 10 * Math.Log10(hfAfter0 + 1e-20);
        double flat = Flatness(aligned, 16_500, 20_000);
        double probePeak = aligned.Max(v => Math.Abs(v));

        // синтез начинается с полосы Sony (Fs/32) не выше настоящего среза: 16 кГц → полоса 10 = 15,0 кГц
        Check("HFX: срез найден, синтез с полосы под ним (≈15 кГц)", probeExt.LastCutoffHz > 13_400 && probeExt.LastCutoffHz <= 16_000, $"{probeExt.LastCutoffHz / 1000:F1} кГц, полоса {probeExt.DebugCutoffBand}");
        Check("HFX: низ (2 кГц) не тронут", Math.Abs(lowAfter - lowBefore) < 0.3, $"{lowBefore:F2} → {lowAfter:F2} дБ");
        Check("HFX: верх 17–19 кГц восстановлен продолжением спектра",
            hfAfter0 > hfBefore0 * 1000 && restoredDb > edgeBefore - 20 && restoredDb < edgeBefore + 3,
            $"было {10 * Math.Log10(hfBefore0 + 1e-20):F0} дБ, стало {restoredDb:F1} дБ (13–15 кГц: {edgeBefore:F1} дБ)");
        Check("HFX: восстановленный верх шумоподобный, без тональных линий", flat > 0.3, $"плоскостность {flat:F2} (шум ≈ 0,5, линии → 0)");
        Check("HFX: без клиппинга", probePeak < 0.99, $"пик {probePeak:F2}");

        // банк анализа Sony: синус в центре полосы m даёт максимум именно в полосе m
        {
            bool allOk = true; string worst = "";
            for (int m = 0; m < 16; m++)
            {
                var an = new Hoditman.Core.Sound.Hfx.NetBandAnalyzer();
                double w = 2 * Math.PI * (2 * m + 1) / 64.0;                        // центр полосы, рад/отсчёт
                for (int i = 0; i < 1024; i++) an.Push((float)(0.5 * Math.Sin(w * i)));
                int best = Array.IndexOf(an.LevelDb, an.LevelDb.Max());
                double lvl = an.LevelDb[m];
                // усиление в центре = Σ прототипа ≈ 0,66 → −12,65 дБ; у крайних полос (0, 15) добавляется зеркало: −10,3
                double expect = m is 0 or 15 ? -10.33 : -12.65;
                if (best != m || Math.Abs(lvl - expect) > 0.5) { allOk = false; worst = $"m={m}: максимум в {best}, {lvl:F1} дБ"; }
            }
            Check("HFX: банк Sony — синус в полосе m ↦ максимум в m, уровень −12,65 дБ (как в прошивке)", allOk, allOk ? "16/16" : worst);
        }

        // таблицы прошивки: кодек и битрейт → полоса среза (модель сети set1_(полоса−8))
        {
            var t = Hoditman.Core.Sound.Hfx.HfxCodecTable.CutoffBand;
            bool ok = t("mp3", 128_000) == 11 && t("mp3", 320_000) == 13 && t("mp3", 64_000) == 8 && t("mp3", 32_000) == 16
                   && t("aac", 256_000) == 14 && t("aac", 128_000) == 11 && t("aac", 64_000) == 8
                   && t("flac", 900_000) == 16 && t("vorbis", 192_000) == -1;
            Check("HFX: таблица кодек/битрейт → полоса среза как в прошивке", ok,
                $"mp3 128→{t("mp3", 128_000)}, 320→{t("mp3", 320_000)}, 64→{t("mp3", 64_000)}; aac 256→{t("aac", 256_000)}, 128→{t("aac", 128_000)}; flac→{t("flac", 0)}");
        }

        // lossless по кодеку — синтез выключен, даже если у материала есть срез
        {
            var p2 = BandNoise(len, 16_000, 3);
            var losslessExt = new Hoditman.Core.Sound.Hfx.HfxBandExtender(48_000, container) { CutoffHintHz = double.PositiveInfinity };
            losslessExt.Process(p2);
            Check("HFX: кодек lossless — синтез выключен", losslessExt.FramesSynthesized == 0, $"кадров с синтезом {losslessExt.FramesSynthesized}");
        }

        // полнополосный материал (lossless) — HFX ничего не добавляет
        var full = BandNoise(len, 23_000, 2);
        var fullExt = new Hoditman.Core.Sound.Hfx.HfxBandExtender(48_000, container) { Strength = 0.8f };
        fullExt.Process(full);
        Check("HFX: lossless без среза не трогается", fullExt.FramesSynthesized == 0, $"кадров с синтезом {fullExt.FramesSynthesized}");
    }

    var hfxAi = new Hoditman.Core.Sound.HfxProcessor();
    hfxAi.Configure(48_000);
    hfxAi.LoadModel(bin, dcfg);
    hfxAi.SetMode(Hoditman.Core.Sound.HfxProcessor.Mode.NetModel);
    Check("режим NetModel включается", hfxAi.CurrentMode == Hoditman.Core.Sound.HfxProcessor.Mode.NetModel, hfxAi.Describe());

    // блочная обработка: «MP3 128» — набор тонов 300 Гц…15,8 кГц со срезом 16 кГц; верх
    // выше среза должен досинтезироваться
    int n4 = 16384;
    var aiBlock = new float[n4 * 2];
    {
        var rnd = new Random(5);
        var tones = Enumerable.Range(0, 300).Select(_ => (f: 300 * Math.Pow(15_800 / 300.0, rnd.NextDouble()), ph: rnd.NextDouble() * 6.283)).ToArray();
        for (int i = 0; i < n4; i++)
        {
            double v = 0;
            foreach (var (f, ph) in tones) v += 0.004 * Math.Sin(2 * Math.PI * f * i / 48_000 + ph);
            aiBlock[2 * i] = (float)v;
            aiBlock[2 * i + 1] = (float)v;
        }
    }
    var before = (float[])aiBlock.Clone();
    hfxAi.ProcessBlock(aiBlock);
    double energyBefore = 0, energyAfter = 0, diff = 0;
    for (int i = 0; i < aiBlock.Length; i++)
    {
        energyBefore += before[i] * before[i];
        energyAfter += aiBlock[i] * aiBlock[i];
        diff += Math.Abs(aiBlock[i] - before[i]);
    }
    Check("HFX AI меняет сигнал (работает)", diff > 1e-3, $"Δ={diff:F3}, энергия {Math.Sqrt(energyBefore / aiBlock.Length):F4} → {Math.Sqrt(energyAfter / aiBlock.Length):F4}");
    Check("HFX AI не разносит тракт (нет NaN)", aiBlock.All(v => !float.IsNaN(v) && Math.Abs(v) < 8f));

    // главное свойство: сеть добавляет верхние частоты, которых в исходнике почти нет
    // тракт HFX имеет постоянную задержку — сравниваем с учётом неё
    int lat = Hoditman.Core.Sound.Hfx.HfxBandExtender.LatencySamples;
    int cmpN = n4 - lat;
    var monoBefore = new float[cmpN];
    var monoAfter = new float[cmpN];
    for (int i = 0; i < cmpN; i++) { monoBefore[i] = before[2 * (i + lat)]; monoAfter[i] = aiBlock[2 * (i + lat)]; }
    double hfBefore = Hoditman.Core.Sound.Hfx.HfxBandExtender.HighBandEnergy(monoBefore, 48_000, 16_500);
    double hfAfter = Hoditman.Core.Sound.Hfx.HfxBandExtender.HighBandEnergy(monoAfter, 48_000, 16_500);
    Check("HFX AI досинтезирует верх выше среза 16 кГц", hfAfter > hfBefore * 100,
        $"{10 * Math.Log10(hfBefore + 1e-20):F1} дБ → {10 * Math.Log10(hfAfter + 1e-20):F1} дБ");

    // ── стыки блоков и бюджет реального времени ───────────────────────────────
    // Плеер отдаёт звук кусками по 2048 кадров (42,7 мс). Если на стыке кусков
    // появляется ступенька — это слышно как треск, даже когда процессор свободен.
    const int chunkFrames = 2048;
    var chunkChain = new Hoditman.Core.Sound.DspChain();
    chunkChain.Configure(48_000);
    chunkChain.Hfx.LoadModel(bin, dcfg);
    chunkChain.Hfx.SetMode(Hoditman.Core.Sound.HfxProcessor.Mode.NetModel);
    chunkChain.Hfx.OutputTrimDb = 0f;
    chunkChain.Hfx.Strength = 0.8f;

    int streamFrames = chunkFrames * 24;
    var streamBuf = new float[streamFrames * 2];
    for (int i = 0; i < streamFrames; i++)
    {
        float v = 0.25f * MathF.Sin(2 * MathF.PI * 1000f * i / 48_000f);
        streamBuf[2 * i] = v;
        streamBuf[2 * i + 1] = v;
    }

    var sw = System.Diagnostics.Stopwatch.StartNew();
    for (int i = 0; i < streamFrames * 2; i += chunkFrames * 2)
        chunkChain.ProcessInterleaved(streamBuf.AsSpan(i, chunkFrames * 2));
    sw.Stop();

    double chunks = streamFrames / (double)chunkFrames;
    double msPerChunk = sw.Elapsed.TotalMilliseconds / chunks;
    Check("HFX успевает в реальном времени (блок 2048 = 42,7 мс)", msPerChunk < 42.7,
        $"{msPerChunk:F1} мс на блок, это ×{msPerChunk / 42.7:F2} бюджета");

    double boundaryJump = 0, innerJump = 0;
    for (int i = 1; i < streamFrames; i++)
    {
        double d = Math.Abs(streamBuf[2 * i] - streamBuf[2 * (i - 1)]);
        if (i % chunkFrames == 0) boundaryJump = Math.Max(boundaryJump, d);
        else if (i > 2 * chunkFrames) innerJump = Math.Max(innerJump, d);
    }
    Check("нет ступенек на стыках блоков", boundaryJump < innerJump * 1.5 + 0.005,
        $"стык {boundaryJump:F4}, внутри {innerJump:F4}");
}
else
{
    Console.WriteLine("  (hfx_net.bin не найден — проверки модели пропущены)");
}

static double BandLevelOf(float[] data, int sampleRate, double freq)
{
    int n = Math.Min(16384, data.Length);
    double re = 0, im = 0, w = 2 * Math.PI * freq / sampleRate;
    for (int i = 0; i < n; i++)
    {
        double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1));
        re += data[i] * win * Math.Cos(w * i);
        im += data[i] * win * Math.Sin(w * i);
    }
    double mag = Math.Sqrt(re * re + im * im) / n * 2;
    return 20 * Math.Log10(mag + 1e-12);
}


static byte[] MakeWave(int rate, int bits)
{
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    const int channels = 2;
    int blockAlign = channels * bits / 8;
    w.Write("RIFF"u8); w.Write(36); w.Write("WAVE"u8);
    w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels);
    w.Write(rate); w.Write(rate * blockAlign); w.Write((short)blockAlign); w.Write((short)bits);
    w.Write("data"u8); w.Write(0);
    w.Flush();
    return ms.ToArray();
}

static byte[] MakeFlac(int rate, int bits)
{
    // «fLaC» + единственный блок STREAMINFO (последний, тип 0, длина 34)
    var b = new byte[42];
    b[0] = (byte)'f'; b[1] = (byte)'L'; b[2] = (byte)'a'; b[3] = (byte)'C';
    b[4] = 0x80; b[5] = 0; b[6] = 0; b[7] = 34;
    ulong packed = ((ulong)rate << 44) | (1UL << 41) | ((ulong)(bits - 1) << 36);
    for (int i = 0; i < 8; i++) b[18 + i] = (byte)(packed >> (56 - 8 * i));
    return b;
}

static byte[] MakeAiff(int rate, int bits)
{
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    w.Write("FORM"u8); w.Write(26 + 18); w.Write("AIFF"u8);
    w.Write("COMM"u8); w.Write(18);
    w.Write(new byte[] { 0x00, 0x02 });                      // каналы (BE)
    w.Write(new byte[] { 0x00, 0x00, 0x00, 0x00 });          // кадров (BE)
    w.Write(new byte[] { (byte)(bits >> 8), (byte)bits });   // биты (BE)
    foreach (byte x in Ext80(rate)) w.Write(x);
    w.Flush();
    return ms.ToArray();
}

static byte[] Ext80(double value)
{
    if (value <= 0) return new byte[10];
    int exp = (int)Math.Floor(Math.Log2(value));
    double mant = value / Math.Pow(2, exp);          // 1..2
    ulong m = (ulong)(mant * Math.Pow(2, 63));
    int e = 16383 + exp;
    var b = new byte[10];
    b[0] = (byte)(e >> 8);
    b[1] = (byte)(e & 0xFF);
    for (int i = 0; i < 8; i++) b[2 + i] = (byte)(m >> (56 - 8 * i));
    return b;
}

static byte[] MakeMp3Frame(int kbps, int rate)
{
    int[] bitrates = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 };
    int index = Array.IndexOf(bitrates, kbps);
    int rateIndex = rate switch { 44_100 => 0, 48_000 => 1, 32_000 => 2, _ => 0 };
    var frame = new byte[512];
    frame[0] = 0xFF;
    frame[1] = 0xFB;                                  // MPEG1, Layer III, без CRC
    frame[2] = (byte)((index << 4) | (rateIndex << 2));
    frame[3] = 0x64;
    return frame;
}

// ─── мусор декодера и смена трека ───────────────────────────────────────────
// Декодер Samsung обещал float, а отдавал 16 бит: тихое начало трека превращалось в NaN,
// NaN оставался в фильтрах и переходил в следующие треки — в наушниках гудение вместо музыки.
Console.WriteLine("\n── мусор декодера и смена трека ──");
{
    const int rate = 44_100;
    float[] Song(double seconds, double hz)
    {
        var b = new float[(int)(rate * seconds) * 2];
        for (int i = 0; i < b.Length / 2; i++) b[2 * i] = b[2 * i + 1] = (float)(0.4 * Math.Sin(2 * Math.PI * hz * i / rate));
        return b;
    }
    static byte[] Pcm16(Func<int, short> f, int n)
    {
        var b = new byte[n * 2];
        for (int i = 0; i < n; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 2), f(i));
        return b;
    }
    static void Play(DspChain c, float[] data)
    {
        for (int p = 0; p < data.Length; p += 4096) c.ProcessInterleaved(data.AsSpan(p, Math.Min(4096, data.Length - p)));
    }
    var rnd = new Random(7);
    var quiet = Pcm16(_ => (short)rnd.Next(-3, 4), 9216);
    var loud = Pcm16(_ => (short)rnd.Next(-20000, 20000), 9216);
    var floats = new byte[9216 * 4];
    for (int i = 0; i < 9216; i++) BitConverter.TryWriteBytes(floats.AsSpan(i * 4), (float)(Math.Round((rnd.NextDouble() - 0.5) * 60) / 8388608.0));
    Check("16 бит под видом float: тихий буфер распознан", PcmSniffer.Inspect(quiet, out _, out _) == PcmSniffer.Guess.Pcm16);
    Check("16 бит под видом float: громкий буфер распознан", PcmSniffer.Inspect(loud, out _, out _) == PcmSniffer.Guess.Pcm16);
    Check("настоящий float, даже очень тихий, — float", PcmSniffer.Inspect(floats, out _, out _) == PcmSniffer.Guess.Float);
    Check("полная тишина — не решаем", PcmSniffer.Inspect(new byte[4096], out _, out _) == PcmSniffer.Guess.Unknown);

    var garbage = new float[quiet.Length / 4];
    for (int i = 0; i < garbage.Length; i++) garbage[i] = BitConverter.ToSingle(quiet, i * 4);
    Check("мусор действительно содержит NaN", garbage.Any(float.IsNaN));
    var huge = new float[4096];
    for (int i = 0; i < huge.Length; i++) huge[i] = (i % 3) switch { 0 => float.PositiveInfinity, 1 => 3.3e38f, _ => -3.3e38f };

    var setups = new (string Name, Action<DspChain> Set)[]
    {
        ("без эффектов", _ => { }),
        ("EQ", c => c.Equalizer.ApplyPreset(EqPreset.Bright)),
        ("Deep Bass", c => c.DeepBass.SetLevel(6)),
        ("Bass Phase", c => { c.BassPhase.SetEnabled(true); c.BassPhase.SetType(BassPhaseType.TypeCHigh); }),
        ("Normalizer", c => c.Normalizer.SetEnabled(true)),
        ("HFX (эмуляция)", c => c.Hfx.SetMode(HfxProcessor.Mode.Emulated)),
    };
    foreach (var (name, set) in setups)
    {
        DspChain Fresh() { var c = new DspChain(); set(c); c.Configure(rate); c.Reset(); return c; }
        var clean = Song(1, 440); Play(Fresh(), clean);

        var dirty = Fresh();
        Play(dirty, (float[])garbage.Clone());
        Play(dirty, (float[])huge.Clone());
        var after = Song(3, 440); Play(dirty, after);
        double rms = Math.Sqrt(after.Skip(after.Length - rate).Average(v => (double)v * v));
        double want = Math.Sqrt(clean.Skip(clean.Length - rate).Average(v => (double)v * v));
        Check($"{name}: после мусора музыка играет дальше", after.All(float.IsFinite) && Math.Abs(20 * Math.Log10(rms / want)) < 1.5,
            $"{20 * Math.Log10(rms / want):+0.00;-0.00} дБ к чистому");

        dirty.Configure(rate); dirty.Reset();            // «следующий трек»
        var next = Song(1, 440); Play(dirty, next);
        float worst = 0; for (int i = 0; i < next.Length; i++) worst = Math.Max(worst, Math.Abs(next[i] - clean[i]));
        Check($"{name}: следующий трек не помнит прошлого", worst < 1e-6f, $"отличие {worst:E1}");
    }
}

// ─── аналог: треск винила, плёнка, лампа ───────────────────────────────────
Console.WriteLine("\n── аналог: треск, плёнка, лампа ──");
{
    const int rate = 44_100;
    static float[] Tone(double hz, double level, double seconds)
    {
        var b = new float[(int)(rate * seconds) * 2];
        for (int i = 0; i < b.Length / 2; i++) b[2 * i] = b[2 * i + 1] = (float)(level * Math.Sin(2 * Math.PI * hz * i / rate));
        return b;
    }
    // уровень частоты в левом канале на последней секунде, дБ
    static double Level(float[] b, double hz)
    {
        int n = rate, start = b.Length / 2 - n;
        double re = 0, im = 0;
        for (int i = 0; i < n; i++)
        {
            double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n), p = 2 * Math.PI * hz * i / rate;
            re += b[2 * (start + i)] * w * Math.Cos(p); im += b[2 * (start + i)] * w * Math.Sin(p);
        }
        return 20 * Math.Log10(Math.Sqrt(re * re + im * im) * 4 / n + 1e-12);
    }
    static float[] Run(Action<SoundSettings> set, float[] x, CassetteKind kind = CassetteKind.Chf, DspChain? chain = null)
    {
        var c = chain ?? new DspChain();
        var s = new SoundSettings(); set(s);
        c.Tape.Cassette = kind;
        c.Configure(rate); s.ApplyTo(c); c.Reset();
        for (int p = 0; p < x.Length; p += 4096) c.ProcessInterleaved(x.AsSpan(p, Math.Min(4096, x.Length - p)));
        return x;
    }
    static double Rms(float[] b) => 10 * Math.Log10(b.Average(v => (double)v * v) + 1e-20);

    // плёнка: громкий верх смягчается, тихий — почти нет; середина на месте
    Action<SoundSettings> tape = s => { s.TapeEnabled = true; s.TapeWear = 60; s.TapeByCassette = s.TapeWow = s.TapeHiss = s.TapeDropouts = false; };
    double loudHigh = Level(Run(tape, Tone(8000, 0.5, 2)), 8000) - 20 * Math.Log10(0.5);
    double quietHigh = Level(Run(tape, Tone(8000, 0.01, 2)), 8000) - 20 * Math.Log10(0.01);
    double loudMid = Level(Run(tape, Tone(500, 0.5, 2)), 500) - 20 * Math.Log10(0.5);
    Check("плёнка: громкие верха насыщаются и смягчаются", loudHigh < quietHigh - 4 && loudHigh < loudMid - 4,
        $"8 кГц громко {loudHigh:F1} дБ, тихо {quietHigh:F1} дБ, 500 Гц громко {loudMid:F1} дБ");
    // у 8 кГц третья гармоника — 24 кГц, без передискретизации она отразилась бы в 20,1 кГц
    double alias = Level(Run(tape, Tone(8000, 0.5, 2)), 20_100);
    Check("плёнка: нет цифровой грязи от насыщения", alias < -50, $"отражение на 20,1 кГц {alias:F0} дБ");
    var silent = new float[rate * 4];
    double hissChf = Rms(Run(s => { s.TapeEnabled = true; s.TapeDropouts = false; }, (float[])silent.Clone(), CassetteKind.Chf));
    double hissMetal = Rms(Run(s => { s.TapeEnabled = true; s.TapeDropouts = false; }, (float[])silent.Clone(), CassetteKind.MetalMaster));
    Check("плёнка: CHF шипит слышно, Metal Master почти нет", hissChf > -56 && hissChf < -38 && hissMetal < hissChf - 8, $"CHF {hissChf:F0} дБ, Metal Master {hissMetal:F0} дБ");
    double still = Level(Run(tape, Tone(3000, 0.1, 3)), 3000);
    double wobble = Level(Run(s => { tape(s); s.TapeWow = true; }, Tone(3000, 0.1, 3)), 3000);
    Check("плёнка: скорость плавает (тон размазан)", wobble < still - 2, $"{wobble - still:F1} дБ на чистой частоте");
    var dropChain = new DspChain();
    Run(s => { s.TapeEnabled = true; s.TapeWear = 100; }, Tone(1000, 0.2, 30), CassetteKind.Chf, dropChain);
    Check("плёнка: провалы случаются, но не сплошь", dropChain.Tape.DropCount is >= 4 and <= 40, $"{dropChain.Tape.DropCount} за 30 с при полном износе");

    // «Романтик»: моно и жуёт, но низ и верх на месте
    Action<SoundSettings> romantik = s => { s.TapeEnabled = s.TapeRomantik = true; s.TapeHiss = s.TapeDropouts = s.TapeWow = false; };
    var stereo = new float[rate * 4];
    for (int i = 0; i < stereo.Length / 2; i++)
    {
        stereo[2 * i] = (float)(0.3 * Math.Sin(2 * Math.PI * 700 * i / rate));
        stereo[2 * i + 1] = (float)(0.3 * Math.Sin(2 * Math.PI * 1100 * i / rate));
    }
    Run(s => { s.TapeEnabled = s.TapeRomantik = true; }, stereo);
    float apart = 0;
    for (int i = 0; i < stereo.Length; i += 2) apart = Math.Max(apart, Math.Abs(stereo[i] - stereo[i + 1]));
    Check("«Романтик»: честное моно, вместе с шумом и провалами", apart < 1e-6f, $"разница каналов {apart:E1}");
    double voice = Level(Run(romantik, Tone(1000, 0.1, 2)), 1000), top = Level(Run(romantik, Tone(8000, 0.05, 2)), 8000) + 6, deep = Level(Run(romantik, Tone(60, 0.1, 2)), 60);
    Check("«Романтик»: низ и верх на месте", voice - top < 12 && voice - deep < 6, $"8 кГц −{voice - top:F0} дБ, 60 Гц −{voice - deep:F0} дБ к середине");
    double soft = Level(Run(romantik, Tone(1000, 0.02, 2)), 1000), loud = Level(Run(romantik, Tone(1000, 0.5, 2)), 1000);
    Check("«Романтик»: автоматика уровня только слегка дышит", loud - soft is > 14 and < 26, $"было 28 дБ разницы, стало {loud - soft:F0} дБ");
    // жуёт: высота тона (по переходам через ноль) в эти моменты уходит на проценты
    var chewed = new DspChain();
    var tone = Run(romantik, Tone(1000, 0.3, 40), CassetteKind.Chf, chewed);
    double flat = 1e9, sharp = 0, cross = -1;
    for (int i = 1; i < tone.Length / 2; i++)
    {
        float a = tone[2 * i - 2], b = tone[2 * i];
        if (a > 0 || b <= 0) continue;
        double at = i - b / (b - a);
        if (cross > rate) { double hz = rate / (at - cross); if (hz is > 700 and < 1400) { flat = Math.Min(flat, hz); sharp = Math.Max(sharp, hz); } }
        cross = at;
    }
    Check("«Романтик»: жуёт плёнку", chewed.Tape.ChewCount is >= 3 and <= 15 && sharp - flat > 40, $"{chewed.Tape.ChewCount} раз за 40 с, 1000 Гц гуляет {flat:F0}…{sharp:F0}");

    // пасхалка: 16 с тон поднимается, дальше тишина — и в тишине он проступает, спускаясь
    static (long Count, double First, double Last, double Peak) OtherSide(bool on)
    {
        var c = new DspChain();
        c.Tape.SetSideBEvery(20);
        var x = new float[rate * 34 * 2];
        double phase = 0;
        for (int i = 0; i < rate * 16; i++)
        {
            phase += 2 * Math.PI * (300 + 75.0 * i / rate) / rate;
            x[2 * i] = x[2 * i + 1] = (float)(0.4 * Math.Sin(phase));
        }
        Run(s => { s.TapeEnabled = true; s.TapeSideB = on; s.TapeHiss = s.TapeDropouts = s.TapeWow = false; }, x, CassetteKind.Ucx, c);
        double first = 0, last = 0, peak = 0, cross = -1;
        for (int i = (int)(rate * 16.3); i < x.Length / 2; i++)
        {
            float a = x[2 * i - 2], b = x[2 * i];
            peak = Math.Max(peak, Math.Abs(b));
            if (Math.Abs(b) < 1e-4f && Math.Abs(a) < 1e-4f) { cross = -1; continue; }
            if (a > 0 || b <= 0) continue;
            double at = i - b / (b - a);
            if (cross > 0) { double hz = rate / (at - cross); if (first == 0) first = hz; last = hz; }
            cross = at;
        }
        return (c.Tape.SideBCount, first, last, peak);
    }
    var sideB = OtherSide(true); var noSideB = OtherSide(false);
    Check("пасхалка: вторая сторона проступает задом наперёд", sideB.Count >= 1 && sideB.First > sideB.Last + 100 && sideB.Peak is > 0.02 and < 0.25,
        $"тон шёл вверх, слышно вниз: {sideB.First:F0} → {sideB.Last:F0} Гц, пик {20 * Math.Log10(sideB.Peak + 1e-9):F0} дБ");
    Check("пасхалка: отключили — её нет", noSideB.Count == 0 && noSideB.Peak < 1e-3);

    // износ трека: счёт, файл, замятия на своих местах
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hoditman-wear-{Environment.ProcessId}.json");
        var book = new TrackWear { Enabled = true };
        book.Load(file);
        string key = TrackWear.KeyOf("Linkin Park", " In The End ", "x.flac");
        book.Begin(key, 200);
        bool early = book.Advance(99), half = book.Advance(2), again = book.Advance(90);
        Check("износ: прослушивание засчитано с половины трека и один раз", !early && half && !again && book.Plays == 1);
        book.Begin(key, 200); book.Advance(101);
        book.Begin("другой", 200); book.Advance(50);
        book.Enabled = false; book.Advance(500); book.Enabled = true;
        Check("износ: недослушал или выключено — не в счёт", book.Plays == 0);
        book.Flush();
        var reopened = new TrackWear(); reopened.Load(file); reopened.Begin(TrackWear.KeyOf("linkin park", "in the end", "copy.mp3"), 10);
        Check("износ: счёт сохранился, тот же трек узнан по названию", reopened.Plays == 2, $"{reopened.Plays} раза");
        reopened.Renew(); reopened.Flush();
        Check("износ: новая кассета — счёт с нуля", reopened.Plays == 0);
        File.Delete(file);

        static (float[] Sound, long Spots, double Last) Worn(string track, int plays, bool on = true)
        {
            var c = new DspChain();
            c.Configure(rate);
            c.Tape.SetTrack(track, 30, plays);
            var s = new SoundSettings { TrackWear = on, TapeWow = false, TapeHiss = false };
            s.ApplyTo(c); c.Reset();
            var x = Tone(6000, 0.2, 30);
            for (int p = 0; p < x.Length; p += 4096)
            {
                c.Tape.Position = p / 2 / (double)rate;
                c.ProcessInterleaved(x.AsSpan(p, Math.Min(4096, x.Length - p)));
            }
            return (x, c.Tape.SpotCount, c.Tape.LastSpotAt);
        }
        var clean = Worn("песня", 0); var off = Worn("песня", 200, on: false);
        var some = Worn("песня", 10); var lots = Worn("песня", 100); var same = Worn("песня", 100); var other = Worn("другая", 100);
        Check("износ: новый трек и выключенная функция — звук не тронут", clean.Spots == 0 && clean.Sound.AsSpan().SequenceEqual(off.Sound));
        Check("износ: чем больше слушали, тем больше замятий", some.Spots >= 1 && lots.Spots > some.Spots + 5, $"10 раз — {some.Spots}, 100 раз — {lots.Spots}");
        Check("износ: замятия у трека всегда на одних местах, у другого — свои", lots.Spots == same.Spots && lots.Last == same.Last && Math.Abs(lots.Last - other.Last) > 0.01);
        double drop = 20 * Math.Log10(Math.Sqrt(lots.Sound.Average(v => (double)v * v)) / Math.Sqrt(clean.Sound.Average(v => (double)v * v)));
        Check("износ: заслушанный трек глуше нового", drop < -1.5, $"6 кГц {drop:F1} дБ");
    }

    // лампа: у баса появились гармоники, чётная сильнее нечётной, постоянной составляющей нет
    var bassTone = Run(s => { s.TubeEnabled = true; s.TubeHeat = 60; }, Tone(60, 0.3, 3));
    double h1 = Level(bassTone, 60), h2 = Level(bassTone, 120), h3 = Level(bassTone, 180);
    Check("лампа: бас дорисован гармониками", h2 - h1 is > -18 and < -5 && h3 - h1 > -30 && h2 > h3, $"2-я {h2 - h1:F1} дБ, 3-я {h3 - h1:F1} дБ");
    var midTone = Run(s => { s.TubeEnabled = true; s.TubeHeat = 60; }, Tone(1000, 0.3, 3));
    double m2 = Level(midTone, 2000) - Level(midTone, 1000), m3 = Level(midTone, 3000) - Level(midTone, 1000);
    Check("лампа: середина окрашена мягко, чётная гармоника главная", m2 is > -40 and < -18 && m2 > m3 + 3, $"2-я {m2:F1} дБ, 3-я {m3:F1} дБ");
    double offset = bassTone.Skip(bassTone.Length - rate * 2).Average(v => (double)v);
    Check("лампа: нет постоянной составляющей", Math.Abs(offset) < 1e-3, $"{offset:E1}");

    // треск: случайный, разный в каналах, растёт с ползунком
    static (long Events, double Peak, int Heard, double Same) Crackle(double amount)
    {
        var c = new VinylCrackle(); c.Configure(rate); c.SetAmount(amount);
        var xl = new float[rate * 30]; var xr = new float[rate * 30];
        for (int i = 0; i < xl.Length; i++) c.Process(ref xl[i], ref xr[i]);
        int heard = 0, last = -rate;
        for (int i = 0; i < xl.Length; i++)
            if (Math.Max(Math.Abs(xl[i]), Math.Abs(xr[i])) > 0.0126f) { if (i - last > rate / 50) heard++; last = i; }   // −38 дБ
        double lr = 0, ll = 0, rr = 0;
        for (int i = 0; i < xl.Length; i++) { lr += xl[i] * xr[i]; ll += xl[i] * xl[i]; rr += xr[i] * xr[i]; }
        return (c.Events, 20 * Math.Log10(xl.Max(Math.Abs) + 1e-9), heard, lr / Math.Sqrt(ll * rr + 1e-20));
    }
    var usual = Crackle(0.45); var worn = Crackle(1); var fresh = Crackle(0);
    Check("винил: щелчки слышны при обычном положении", usual.Heard is >= 15 and <= 150 && usual.Peak is > -24 and < -8, $"{usual.Heard} слышимых за 30 с, пик {usual.Peak:F0} дБ");
    Check("винил: заезженная трещит сильнее, новая молчит", worn.Events > usual.Events * 2 && fresh.Events == 0, $"{fresh.Events} / {usual.Events} / {worn.Events} щелчков");
    Check("винил: каналы трещат по-разному", Math.Abs(usual.Same) < 0.9, $"сходство {usual.Same:F2}");

    // всё вместе: не разносит, не щёлкает при включении
    Action<SoundSettings> all = s => { s.TapeEnabled = s.VinylEnabled = s.TubeEnabled = true; s.TapeWear = s.TubeHeat = s.VinylClicks = 100; s.TapeRomantik = true; };
    var hot = Run(all, Tone(80, 0.95, 5));
    Check("всё на максимуме: без NaN и перегруза", hot.All(float.IsFinite) && hot.Max(Math.Abs) <= 0.945f, $"пик {hot.Max(Math.Abs):F2}");
    foreach (var (name, on) in new (string, Action<SoundSettings>)[] { ("плёнка", s => { s.TapeEnabled = true; s.TapeHiss = s.TapeDropouts = false; }), ("лампа", s => s.TubeEnabled = true) })
    {
        var c = new DspChain(); c.Configure(rate); c.Reset();
        var x = Tone(200, 0.3, 2); float jump = 0; bool was = false;
        for (int p = 0, n = 0; p < x.Length; p += 4096, n++)
        {
            bool want = n / 6 % 2 == 1;
            if (want != was) { var s = new SoundSettings(); if (want) on(s); s.ApplyTo(c); was = want; }
            c.ProcessInterleaved(x.AsSpan(p, Math.Min(4096, x.Length - p)));
        }
        for (int i = 2; i < x.Length; i += 2) jump = Math.Max(jump, Math.Abs(x[i] - x[i - 2]));
        Check($"{name}: включение и выключение без щелчка", jump < 0.016f, $"скачок {jump:F4} (у самого тона 0,0085)");
    }
    var plain = Run(_ => { }, Tone(1000, 0.3, 1));
    Check("выключено — звук не тронут", Math.Abs(Level(plain, 1000) - 20 * Math.Log10(0.3)) < 0.02);
}

JoinChecks.Run((what, ok, info) => Check(what, ok, info ?? ""));
LyricsChecks.Run((what, ok, info) => Check(what, ok, info ?? ""));

// ─── данные из комплекта: каждый файл загружается и меняет звук ─────────────
// Не «если найдётся»: нет файла — провал. Иначе эффект тихо пропадает из плеера.
{
    const int rate = 44_100;
    DirectoryInfo? root = new(AppContext.BaseDirectory);
    while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "assets", "data"))) root = root.Parent;
    string folder = root is null ? "" : Path.Combine(root.FullName, "assets", "data");
    Check("папка assets/data на месте", root is not null);
    if (root is not null)
    {
        string phone = Path.Combine(root.FullName, "Android", "Hoditman.Android", "Assets", "data");
        var names = Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Check("данные для Android — те же файлы", names.Length == 4 && names.SequenceEqual(Directory.GetFiles(phone).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal))
            && names.All(n => File.ReadAllBytes(Path.Combine(folder, n)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(phone, n)))), $"{names.Length} файлов");
        byte[] Data(string name) => File.ReadAllBytes(Path.Combine(folder, name));
        DspChain Full()
        {
            var c = new DspChain();
            using (var csv = new StringReader(System.Text.Encoding.UTF8.GetString(Data("vinyl_types.csv")))) c.Vinyl.LoadCsv(csv);
            c.Hfx.LoadModel(Data("hfx_net.bin"), Data("hfx_net.cfg"));
            c.Rxt.Load(Data("rxt_rooms.bin"));
            return c;
        }
        float[] Play(Action<SoundSettings> set)
        {
            var c = Full();
            var s = new SoundSettings { VinylClicks = 0 };
            set(s);
            c.Configure(rate); s.ApplyTo(c); c.Reset();
            var noise = new Random(3);
            var x = new float[rate * 2];
            for (int i = 0; i < x.Length; i++) x[i] = (float)(noise.NextDouble() - 0.5) * 0.4f;
            for (int p = 0; p < x.Length; p += 4096) c.ProcessInterleaved(x.AsSpan(p, Math.Min(4096, x.Length - p)));
            return x;
        }
        var dry = Play(_ => { });
        foreach (var (name, set) in new (string, Action<SoundSettings>)[]
                 {
                     ("RXT студия", s => s.RxtMode = RxtMode.Studio), ("RXT клуб", s => s.RxtMode = RxtMode.Club), ("RXT зал", s => s.RxtMode = RxtMode.Hall),
                     ("Vinyl", s => s.VinylEnabled = true)
                 })
        {
            var wet = Play(set);
            double diff = Math.Sqrt(wet.Zip(dry, (a, b) => (double)(a - b) * (a - b)).Average());
            Check($"{name}: данные загрузились и эффект слышен", wet.All(float.IsFinite) && diff > 0.005, $"отличие {20 * Math.Log10(diff + 1e-9):F0} дБ");
        }
        Check("HFX: сеть загрузилась", Full().Hfx.Model is not null);

        // ─── наушники: база OPRA и коррекция ────────────────────────────────
        string opra = Path.Combine(root.FullName, "assets", "opra");
        HeadphoneDatabase db;
        using (var f = File.OpenRead(Path.Combine(opra, "headphones.bin"))) db = HeadphoneDatabase.Load(f);
        Check("OPRA: рядом с базой лежат лицензия и авторы", File.Exists(Path.Combine(opra, "LICENSE.txt")) && File.Exists(Path.Combine(opra, "ATTRIBUTION.md")));
        int profiles = db.Models.Sum(m => m.Profiles.Count);
        Check("OPRA: база читается целиком", db.Models.Count == 6229 && profiles == 12594, $"{db.Models.Count} моделей, {profiles} профилей");
        Check("OPRA: у каждого профиля есть автор и полосы", db.Models.All(m => m.Profiles.All(p => p.Author.Length > 0 && p.Bands.Length > 0)));
        Check("OPRA: поиск не зависит от дефисов и порядка слов",
            db.Search("wh1000 xm4 sony")[0].Name == "Sony WH-1000XM4" && db.Search("hd 650")[0].Product == "HD 650" && db.Search("щщщ").Count == 0 && db.Search(" ").Count == db.Models.Count,
            $"{db.Search("wh1000 xm4 sony")[0].Name}; {db.Search("hd 650")[0].Name}");
        var ier = db.Find("Sony IER-NW510N")!.Profiles[0];
        Check("OPRA: профиль совпадает с исходным", ier.GainDb == -7 && ier.Bands.Length == 10 && ier.Bands[0] == new HeadphoneBand(HeadphoneBandType.LowShelf, 105, -5, 0.7) && ier.Author == "AutoEQ", ier.Source);

        // каждый профиль на каждой частоте: устойчив, и после запаса ни одна частота не громче исходной
        double worst = -99; int broken = 0;
        var grid = Enumerable.Range(0, 60).Select(i => 20 * Math.Pow(1000, i / 59.0)).ToArray();
        foreach (int fs in new[] { 44_100, 48_000, 192_000 })
        {
            var hpEq = new HeadphoneEq();
            hpEq.Configure(fs);
            foreach (var p in db.Models.SelectMany(m => m.Profiles))
            {
                hpEq.SetProfile(p);
                foreach (double f in grid) { double v = hpEq.ResponseDb(f); if (!double.IsFinite(v)) broken++; else worst = Math.Max(worst, v); }
            }
        }
        Check("наушники: ни один профиль не поднимает звук выше исходного", broken == 0 && worst < 0.1, $"наибольший уровень {worst:F2} дБ");

        double Level(HeadphoneEq hpEq, double f, int fs)
        {
            hpEq.Reset();
            double sum = 0; int n = fs, skip = fs / 2;
            for (int i = 0; i < n; i++)
            {
                float l = (float)(0.5 * Math.Sin(2 * Math.PI * f * i / fs)), r = l;
                hpEq.Process(ref l, ref r);
                if (l != r) return double.NaN;
                if (i >= skip) sum += (double)l * l;
            }
            return 10 * Math.Log10(sum / (n - skip) / 0.125);
        }
        double miss = 0;
        foreach (int fs in new[] { 44_100, 192_000 })
        {
            var hpEq = new HeadphoneEq(); hpEq.Configure(fs); hpEq.SetProfile(ier);
            foreach (double f in new[] { 30.0, 180, 1000, 5766, 12_000 }) miss = Math.Max(miss, Math.Abs(Level(hpEq, f, fs) - hpEq.ResponseDb(f)));
        }
        Check("наушники: звук меняется ровно по профилю", miss < 0.05, $"ошибка до {miss:F3} дБ");

        // включение на ходу: соседние отсчёты синуса не должны прыгать
        {
            var hpEq = new HeadphoneEq(); hpEq.Configure(rate); hpEq.Reset();
            float last = 0; double jump = 0;
            for (int i = 0; i < rate; i++)
            {
                if (i == 9000) hpEq.SetProfile(ier);
                if (i == 20_000) hpEq.SetProfile(db.Find("Sony WH-1000XM4")!.Profiles[0]);
                if (i == 31_000) hpEq.SetProfile(null);
                float l = (float)(0.5 * Math.Sin(2 * Math.PI * 100 * i / rate)), r = l;
                hpEq.Process(ref l, ref r);
                jump = Math.Max(jump, Math.Abs(l - last)); last = l;
            }
            Check("наушники: смена профиля без щелчка", jump < 0.5 * 2 * Math.PI * 100 / rate * 1.3, $"скачок {jump:F4}");
        }

        var chosen = new SoundSettings { HeadphoneProfile = ier, HeadphoneEqEnabled = true };
        var hpBack = SoundSettings.FromJson(chosen.ToJson());
        Check("наушники: профиль сохраняется в настройках целиком", hpBack.HeadphoneEqActive && hpBack.HeadphoneProfile!.Bands.SequenceEqual(ier.Bands) && hpBack.HeadphoneProfile.Source == ier.Source);
        var c2 = new DspChain(); c2.Configure(rate); hpBack.ApplyTo(c2);
        bool onNow = c2.HeadphoneEq.Enabled; hpBack.DirectSource = true; hpBack.ApplyTo(c2);
        Check("наушники: Direct отключает коррекцию", onNow && !c2.HeadphoneEq.Enabled);
        var corrected = Play(s => { s.HeadphoneProfile = ier; s.HeadphoneEqEnabled = true; });
        Check("наушники: коррекция слышна в общей цепочке", corrected.All(float.IsFinite) && corrected.Zip(dry, (a, b) => Math.Abs(a - b)).Max() > 0.01);
    }
}

// ─── настройки, сохранённые до переименования эффектов ─────────────────────
{
    var old = SoundSettings.FromJson("""{ "VptMode": 2, "DseeEnabled": true, "DseeLevelDb": 4, "DseeStrength": 0.5, "ClearPhaseEnabled": true, "ClearBassLevel": 7, "DcPhaseEnabled": true, "DcPhaseType": 8, "VinylEnabled": true }""");
    Check("старые настройки читаются под новыми именами",
        (int)old.RxtMode == 2 && old.HfxEnabled && old.HfxLevelDb == 4 && Math.Abs(old.HfxStrength - 0.5) < 1e-6
        && old.DeepBassLevel == 7 && old.BassPhaseEnabled && (int)old.BassPhaseType == 8 && old.VinylEnabled);
    var again = SoundSettings.FromJson(old.ToJson());
    Check("новые настройки сохраняются и читаются", again.RxtMode == old.RxtMode && again.DeepBassLevel == 7 && again.HfxEnabled);
}

Console.WriteLine("\n── Потоки, винты, ускорение");
// на GitHub журнал без входа не прочитать: провал выносим в пометку к сборке
void Report(string name, bool ok, string note)
{
    Check(name, ok, note);
    if (!ok && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Console.WriteLine($"::error::{name}: {note}");
}
try { StreamChecks.Run(Report); }
catch (Exception ex) { Report("потоки: проверка упала", false, ex.GetType().Name + ": " + ex.Message + " " + ex.StackTrace?.Split('\n')[0].Trim()); }

Console.WriteLine($"\n════ ИТОГО: {checks - failures} из {checks} проверок пройдено" + (failures == 0 ? " — всё зелёное" : $" — ПРОВАЛОВ {failures}"));
return failures == 0 ? 0 : 1;

// БПФ по основанию 2 (рекурсивно) — для проверок спектра в тестах
static System.Numerics.Complex[] Dft(System.Numerics.Complex[] x)
{
    int n = x.Length;
    if (n == 1) return new[] { x[0] };
    var even = new System.Numerics.Complex[n / 2];
    var odd = new System.Numerics.Complex[n / 2];
    for (int i = 0; i < n / 2; i++) { even[i] = x[2 * i]; odd[i] = x[2 * i + 1]; }
    var e = Dft(even); var o = Dft(odd);
    var y = new System.Numerics.Complex[n];
    for (int k = 0; k < n / 2; k++)
    {
        var t = System.Numerics.Complex.FromPolarCoordinates(1, -2 * Math.PI * k / n) * o[k];
        y[k] = e[k] + t;
        y[k + n / 2] = e[k] - t;
    }
    return y;
}
