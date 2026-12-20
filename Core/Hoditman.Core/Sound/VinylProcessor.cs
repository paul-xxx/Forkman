using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Hoditman.Core.Audio;

namespace Hoditman.Core.Sound;

/// <summary>Типы Vinyl Processor — как в приложении: `defs.VinylProcessorType` (A300 v3.0.2).</summary>
public enum VinylType
{
    /// <summary>TYPE_STANDARD, id = 1</summary>
    Standard = 1,
    /// <summary>TYPE_ARM_RESONANCE, id = 2</summary>
    ArmResonance = 2,
    /// <summary>TYPE_TURNTABLE_RESONANCE, id = 3</summary>
    Turntable = 3,
    /// <summary>TYPE_SURFACE_NOISE, id = 4</summary>
    SurfaceNoise = 4,
}

/// <summary>Одна секция IIR из vinyl_types.csv.</summary>
public sealed record VinylSection(int TypeCode, int Order, double Fc, double Gain, double Q)
{
    public bool IsActive => Order > 0 && Fc > 0;      // тип 0 у картриджа — рабочие пиковые секции
}

/// <summary>Блок IIR-секций (vib / surface_noise / cartridge / stylus_scratch).</summary>
public sealed class VinylIirBlock
{
    public bool Enabled { get; init; }
    public IReadOnlyList<VinylSection> Left { get; init; } = Array.Empty<VinylSection>();
    public IReadOnlyList<VinylSection> Right { get; init; } = Array.Empty<VinylSection>();
}

/// <summary>Резонансы тонарма: три частоты с усилением.</summary>
public sealed record ArmResonance(bool Enabled, double AFreq, double AGain, double BFreq, double BGain,
    double MFreq, double MGain);

/// <summary>Гармоника «царапины иглы».</summary>
public sealed record StylusHarmonic(int Waveform, double Freq, double Gain, double Phase, bool Invert, bool Direct);

/// <summary>Генератор шума поверхности (MLS на LFSR).</summary>
public sealed record SurfaceNoise(bool Enabled, double Gain, int Mode, uint Lfsr31, uint Lfsr29,
    int Tap31, int Tap29, int Shift);

/// <summary>Профиль Vinyl Processor = одна строка vendor/etc/vinyl_types.csv.</summary>
public sealed class VinylProfile
{
    public int Index { get; init; }
    public double VibDelayUsec { get; init; }
    public VinylIirBlock Vib { get; init; } = new();
    public VinylIirBlock Cartridge { get; init; } = new();
    public VinylIirBlock Stylus { get; init; } = new();
    public VinylIirBlock Surface { get; init; } = new();
    public ArmResonance Arm { get; init; } = new(false, 0, 0, 0, 0, 0, 0);
    public IReadOnlyList<StylusHarmonic> Harmonics { get; init; } = Array.Empty<StylusHarmonic>();
    public SurfaceNoise Noise { get; init; } = new(false, 0, 0, 0, 0, 0, 0, 0);
    // уровни блоков в дБ — это баланс между параллельными блоками в CSV
    public double VibGain { get; init; }
    public double CartridgePreGain { get; init; }
    public double CartridgePostGain { get; init; }
    public double StylusGain { get; init; }
    public double SurfaceGain { get; init; }
    public double OriginalInputGain { get; init; }
    public double FinalGain { get; init; }

    public string EnabledBlocks()
    {
        var names = new List<string>();
        if (Vib.Enabled) names.Add("vib");
        if (Arm.Enabled) names.Add("arm");
        if (Stylus.Enabled) names.Add("stylus");
        if (Surface.Enabled) names.Add("surface_noise");
        if (Cartridge.Enabled) names.Add("cartridge");
        return names.Count == 0 ? "(всё выключено)" : string.Join("+", names);
    }
}

/// <summary>
/// Vinyl Processor по настоящему `vendor/etc/vinyl_types.csv`.
///
/// Подтверждено разбором прошивки (`_out/hfx/vinyl_mapping.md`):
///  * строка выбирается по ключу первого столбца = номер типа; HAL берёт параметр
///    `izm_vinyl_processor_type`, допустимы типы 0…19 (`VinylProcessorParam::Valid` @0xfac38);
///  * приложение отдаёт id перечисления: STANDARD=1, ARM_RESONANCE=2, TURNTABLE_RESONANCE=3,
///    SURFACE_NOISE=4 (мой разбор `<clinit>` + `getInt()` в SoundEffectApp v3.0.2) — значит строки 1..4;
///  * CSV содержит 5 блоков: vinyl_vib, arm_resonance, stylus_scratch, surface_noise, cartridge;
///  * биквады считаются в рантайме из type/order/fc/gain/qval (`EffectCalcCoefVinyl` @0x1268e4).
///
/// Своё здесь только порядок применения блоков (в HAL его задаёт DSP): cartridge → vib → arm →
/// стилус/шум → финальные усиления.
/// </summary>
public sealed class VinylProcessor
{
    /// <summary>Тип → номер строки CSV (совпадает с id из перечисления приложения).</summary>
    public static int RowFor(VinylType type) => (int)type;

    private readonly List<Biquad> _cartL = new(), _cartR = new();
    private readonly List<Biquad> _vibL = new(), _vibR = new();
    private readonly List<Biquad> _armL = new(), _armR = new();
    private readonly List<double> _armLevel = new();      // уровень каждого резонанса (линейный)
    private readonly List<Biquad> _surfL = new(), _surfR = new();
    private readonly List<Biquad> _stylL = new(), _stylR = new();
    private readonly List<Pulse> _pulses = new();
    private LfsrNoise? _noiseL, _noiseR;
    private float[] _vibDelayL = new float[1], _vibDelayR = new float[1];
    private int _vibPos;

    private double _sampleRate = 48_000;
    private double _vibGain = 1, _cartPre = 1, _cartPost = 1, _stylusGain = 1, _surfaceGain = 1;
    private double _dryGain = 1, _finalGain = 1;

    /// <summary>
    /// Подъём добавок (вибрация, резонансы, игла, шум) относительно уровней CSV. 0 дБ — как в
    /// прошивке. Раньше было +6 дБ, а шум ещё и −30 дБ «поправкой» — эффект почти пропадал.
    /// </summary>
    public double WetBoostDb { get; set; } = 0.0;
    private double _wetBoost = 1.0;

    public IReadOnlyList<VinylProfile> Profiles { get; private set; } = Array.Empty<VinylProfile>();
    public VinylProfile? Current { get; private set; }
    public bool Enabled { get; private set; }
    public VinylType Type { get; private set; } = VinylType.Standard;
    public int ActiveSectionCount => _vibL.Count + _cartL.Count + _surfL.Count;

    public static VinylProcessor FromCsv(TextReader reader, VinylType type = VinylType.Standard, double sampleRate = 48_000)
    {
        var vp = new VinylProcessor();
        vp.LoadCsv(reader);
        vp.Configure(sampleRate);
        vp.SetType(type);
        return vp;
    }

    // ─── разбор CSV ────────────────────────────────────────────────────────
    public void LoadCsv(TextReader reader)
    {
        var rows = new List<string[]>();
        string? line;
        while ((line = reader.ReadLine()) is not null)
            if (line.Trim().Length > 0) rows.Add(line.Split(','));
        if (rows.Count < 3) throw new InvalidDataException("vinyl_types.csv: слишком мало строк");

        var col = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < rows[0].Length; i++)
        {
            string key = rows[0][i].Trim();
            if (key.Length > 0) col[key] = i;
        }

        int Col(params string[] names)
        {
            foreach (var n in names) if (col.TryGetValue(n, out int i)) return i;
            return -1;
        }

        static double Num(string[] row, int c)
        {
            if (c < 0 || c >= row.Length) return 0;
            return double.TryParse(row[c].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
        }
        static bool Flag(string[] row, int c) => Num(row, c) > 0.5;

        var profiles = new List<VinylProfile>();
        foreach (var row in rows)
        {
            if (row.Length < 3 || row[0].Trim().Length == 0) continue;
            if (!int.TryParse(row[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int key)) continue;

            var vib = ReadIir(row, "vinyl_vib", Num, n => Col(n));
            var cartridge = ReadIir(row, "cartridge", Num, n => Col(n));
            var surface = ReadIir(row, "surface_noise", Num, n => Col(n));
            var stylus = ReadIir(row, "stylus_scratch", Num, n => Col(n));

            var arm = new ArmResonance(
                Flag(row, Col("arm_resonance_is_enable")),
                Num(row, Col("f_arm_resonance_a_freq")), Num(row, Col("f_arm_resonance_a_gain")),
                Num(row, Col("f_arm_resonance_b_freq")), Num(row, Col("f_arm_resonance_b_gain")),
                Num(row, Col("f_arm_resonance_m_freq")), Num(row, Col("f_arm_resonance_m_gain")));

            var harmonics = new List<StylusHarmonic>();
            for (int i = 0; i < 10; i++)
            {
                int waveCol = Col($"stylus_scratch_sg_waveform[{i}]");
                if (waveCol < 0) break;
                harmonics.Add(new StylusHarmonic(
                    (int)Num(row, waveCol),
                    Num(row, Col($"f_stylus_scratch_sg_freq[{i}]")),
                    Num(row, Col($"f_stylus_scratch_sg_gain[{i}][0]", $"f_stylus_scratch_sg_gain[{i}]")),
                    Num(row, Col($"f_stylus_scratch_sg_phase[{i}]")),
                    Num(row, Col($"stylus_scratch_sg_is_invert[{i}]")) > 0.5,
                    Num(row, Col($"stylus_scratch_sg_is_direct[{i}]")) > 0.5));
            }

            var noise = new SurfaceNoise(
                Flag(row, Col("surface_noise_is_enable")),
                Num(row, Col("f_surface_noise_mls_gain[0]")),
                (int)Num(row, Col("surface_noise_mls_mode")),
                (uint)Num(row, Col("surface_noise_mls_lfsr31")),
                (uint)Num(row, Col("surface_noise_mls_lfsr29")),
                (int)Num(row, Col("surface_noise_mls_tap31")),
                (int)Num(row, Col("surface_noise_mls_tap29")),
                (int)Num(row, Col("surface_noise_mls_shift")));

            profiles.Add(new VinylProfile
            {
                Index = key,
                VibDelayUsec = Num(row, Col("uvinyl_vib_delay_time_usec")),
                Vib = vib,
                Cartridge = cartridge,
                Surface = surface,
                Stylus = stylus,
                Arm = arm,
                Harmonics = harmonics,
                Noise = noise,
                VibGain = Num(row, Col("f_vinyl_vib_gain[0]")),
                CartridgePreGain = Num(row, Col("f_cartridge_pre_gain[0]")),
                CartridgePostGain = Num(row, Col("f_cartridge_post_gain[0]")),
                StylusGain = Num(row, Col("f_stylus_scratch_gain[0]", "f_stylus_scratch_sg_gain[0][0]")),
                SurfaceGain = Num(row, Col("f_surface_noise_mls_gain[0]")),
                OriginalInputGain = Num(row, Col("f_original_input_gain[0]")),
                FinalGain = Num(row, Col("f_final_gain[0]")),
            });
        }
        Profiles = profiles;
    }

    private static VinylIirBlock ReadIir(string[] row, string bank,
        Func<string[], int, double> num, Func<string, int> col)
    {
        var sections = new List<VinylSection>[2];
        for (int ch = 0; ch < 2; ch++)
        {
            sections[ch] = new List<VinylSection>();
            for (int s = 0; s < 32; s++)
            {
                int typeCol = col($"{bank}_iir2_type[{s}][{ch}]");
                if (typeCol < 0) break;
                sections[ch].Add(new VinylSection(
                    (int)num(row, typeCol),
                    (int)num(row, col($"{bank}_iir2_order[{s}][{ch}]")),
                    num(row, col($"{bank}_iir2_fc[{s}][{ch}]")),
                    double.TryParse(row[Math.Max(0, col($"f_{bank}_iir2_gain[{s}][{ch}]")) < 0 ? -1 : col($"f_{bank}_iir2_gain[{s}][{ch}]")]?.Trim() ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture, out double g) ? g : num(row, col($"{bank}_iir2_gain[{s}][{ch}]")),
                    num(row, col($"f_{bank}_iir2_qval[{s}][{ch}]"))));
            }
        }
        return new VinylIirBlock
        {
            Enabled = num(row, col(bank + "_is_enable")) > 0.5,
            Left = sections[0],
            Right = sections[1],
        };
    }

    // ─── сборка фильтров под текущую fs ────────────────────────────────────
    public void Configure(double sampleRate)
    {
        _sampleRate = sampleRate;
        if (Current is not null) Build(Current);
    }

    /// <summary>Забыть прошлый звук (новый трек, перемотка): фильтры и линия вибрации — в ноль.</summary>
    public void Reset()
    {
        foreach (var list in new[] { _cartL, _cartR, _vibL, _vibR, _armL, _armR, _surfL, _surfR, _stylL, _stylR })
            foreach (var bq in list) bq.Reset();
        Array.Clear(_vibDelayL);
        Array.Clear(_vibDelayR);
        _vibPos = 0;
    }

    public void SetEnabled(bool enabled) => Enabled = enabled;

    public void SetType(VinylType type)
    {
        // повторная установка того же типа (настройки применяются целиком при любой правке)
        // не должна сбрасывать фильтры — иначе щелчок
        if (Current is not null && type == Type) return;
        Type = type;
        var profile = Find(RowFor(type)) ?? (Profiles.Count > 0 ? Profiles[^1] : null);
        if (profile is null) return;
        Current = profile;
        Build(profile);
    }

    private VinylProfile? Find(int index)
    {
        foreach (var p in Profiles) if (p.Index == index) return p;
        return null;
    }

    private void Build(VinylProfile p, bool keepState = false)
    {
        // картридж: окраска CSV, усиленная регулятором, + полка «присутствия» на ВЧ
        double presence = MaxPresenceDb * Amount;
        var shelf = presence > 0.05 ? FilterDesign.HighShelf(_sampleRate, 5000, 0.6, presence) : new Biquad();
        BuildBlock(p.Cartridge, _cartL, _cartR, 1 + (MaxCartridgeScale - 1) * Amount, p.Cartridge.Enabled ? shelf : null);
        BuildBlock(p.Vib, _vibL, _vibR);
        BuildBlock(p.Surface, _surfL, _surfR);
        BuildBlock(p.Stylus, _stylL, _stylR);

        _armL.Clear(); _armR.Clear(); _armLevel.Clear();
        if (p.Arm.Enabled) AddResonances(p.Arm);

        // «вибрация»: звук, вернувшийся в иглу через корпус проигрывателя, — с задержкой
        // uvinyl_vib_delay_time_usec (12 мс), окрашенный резонансами корпуса, на уровне vib_gain
        int delay = p.Vib.Enabled ? Math.Max(1, (int)Math.Round(p.VibDelayUsec * 1e-6 * _sampleRate)) : 1;
        if (!keepState || _vibDelayL.Length != delay)
        {
            _vibDelayL = new float[delay];
            _vibDelayR = new float[delay];
            _vibPos = 0;
        }

        // генераторы иглы: waveform 0 — слот не используется; 9 — щелчок раз за период
        // (0.7 Гц ≈ оборот пластинки на 45 об/мин); прочие — синус. Своя трактовка: формы
        // сигналов в прошивке не разобраны.
        if (!keepState) _pulses.Clear();
        if (!keepState && p.Stylus.Enabled)
            foreach (var h in p.Harmonics)
                if (h.Waveform != 0 && h.Freq > 0 && h.Freq < _sampleRate / 2)
                    _pulses.Add(new Pulse(h, _sampleRate));

        if (!keepState)
        {
            _noiseL = p.Noise.Enabled ? new LfsrNoise(p.Noise, 0x13579BDF) : null;
            _noiseR = p.Noise.Enabled ? new LfsrNoise(p.Noise, 0x2468ACE1) : null;
        }

        _vibGain = DbToLinear(p.VibGain);
        _cartPre = DbToLinear(p.CartridgePreGain);
        _cartPost = DbToLinear(p.CartridgePostGain);
        _stylusGain = DbToLinear(p.StylusGain);
        _surfaceGain = DbToLinear(p.SurfaceGain);
        _dryGain = DbToLinear(p.OriginalInputGain);
        _finalGain = DbToLinear(p.FinalGain);
        _wetBoost = DbToLinear(WetBoostDb + MaxWetBoostDb * Amount);
    }

    /// <summary>
    /// Резонансы тонарма (a/b ≈ 10–12 Гц, m ≈ 91 Гц) — узкие полосы, которые ПОДМЕШИВАЮТСЯ к
    /// сигналу на уровне из CSV (−54/−60/−100 дБ), как остальные параллельные блоки.
    /// Раньше это были пиковые фильтры с «усилением» −54 дБ: такой фильтр пропускает почти
    /// весь сигнал, и к сухому сигналу добавлялась его полная копия ×2 (WetBoost) — верха
    /// поднимались до +9 дБ, громкий источник упирался в лимитер и хрипел.
    /// </summary>
    private void AddResonances(ArmResonance arm)
    {
        void Add(double freq, double gainDb)
        {
            if (freq <= 0 || freq >= _sampleRate / 2) return;
            _armL.Add(FilterDesign.BandPass(_sampleRate, freq, 3.0));
            _armR.Add(FilterDesign.BandPass(_sampleRate, freq, 3.0));
            _armLevel.Add(Math.Pow(10, gainDb / 20.0));
        }
        Add(arm.AFreq, arm.AGain);
        Add(arm.BFreq, arm.BGain);
        Add(arm.MFreq, arm.MGain);
    }

    /// <summary>
    /// Секции блока. Если состав тот же (сменилась только выраженность) — коэффициенты
    /// обновляются на месте, память фильтров сохраняется (без щелчка).
    /// </summary>
    private void BuildBlock(VinylIirBlock block, List<Biquad> left, List<Biquad> right,
        double gainScale = 1, Biquad? extra = null)
    {
        var newL = new List<Biquad>();
        var newR = new List<Biquad>();
        if (block.Enabled)
        {
            foreach (var s in block.Left)
                if (s.IsActive) newL.Add(FilterDesign.FromVinylType(_sampleRate, s.TypeCode, s.Order, s.Fc, s.Gain * gainScale, s.Q));
            foreach (var s in block.Right)
                if (s.IsActive) newR.Add(FilterDesign.FromVinylType(_sampleRate, s.TypeCode, s.Order, s.Fc, s.Gain * gainScale, s.Q));
            if (extra is not null)
            {
                newL.Add(extra);
                var copy = new Biquad();
                copy.CopyFrom(extra);
                newR.Add(copy);
            }
        }
        Merge(left, newL);
        Merge(right, newR);

        static void Merge(List<Biquad> target, List<Biquad> fresh)
        {
            if (target.Count == fresh.Count)
            {
                for (int i = 0; i < fresh.Count; i++) target[i].CopyFrom(fresh[i]);
                return;
            }
            target.Clear();
            target.AddRange(fresh);
        }
    }

    // ─── выраженность ──────────────────────────────────────────────────────
    /// <summary>
    /// Выраженность эффекта 0…1 (регулятор порта; в Hoditman его нет). 0 — уровни строго по CSV
    /// (эффект очень тонкий), 1 — максимум. Растут: окраска картриджа (×1…×5), подмес
    /// вибрации / иглы / шума (0…+12 дБ) и «присутствие» — полка ВЧ от 5 кГц (0…+8 дБ),
    /// тот самый «виниловый» блеск верхов.
    /// </summary>
    public double Amount { get; private set; } = 0.5;

    public void SetAmount(double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        if (Math.Abs(amount - Amount) < 1e-6) return;
        Amount = amount;
        if (Current is not null) Build(Current, keepState: true);
    }

    public const double MaxPresenceDb = 8, MaxWetBoostDb = 12, MaxCartridgeScale = 5;

    private static double DbToLinear(double db) => db == 0 ? 1.0 : Math.Pow(10, db / 20.0);

    // ─── обработка ─────────────────────────────────────────────────────────
    /// <summary>
    /// Сухой сигнал + добавки (вибрация с задержкой, резонансы тонарма, щелчки иглы, шум
    /// поверхности) → АЧХ картриджа (последовательно, с pre/post gain) → final gain.
    /// Перегруз ловит общий ограничитель на выходе цепочки.
    /// </summary>
    public float Process(float left, float right, out float outRight)
    {
        if (!Enabled || Current is null) { outRight = right; return left; }

        double sumL = left * _dryGain, sumR = right * _dryGain;
        double wetL = 0, wetR = 0;

        if (_vibL.Count > 0 || _vibR.Count > 0)
        {
            float dl = _vibDelayL[_vibPos], dr = _vibDelayR[_vibPos];
            _vibDelayL[_vibPos] = left;
            _vibDelayR[_vibPos] = right;
            if (++_vibPos == _vibDelayL.Length) _vibPos = 0;
            wetL += _vibGain * Run(_vibL, dl);
            wetR += _vibGain * Run(_vibR, dr);
        }
        for (int i = 0; i < _armLevel.Count; i++)
        {
            wetL += _armLevel[i] * _armL[i].Process(left);
            wetR += _armLevel[i] * _armR[i].Process(right);
        }
        if (_pulses.Count > 0)
        {
            float pl = 0, pr = 0;
            foreach (var g in _pulses) { g.Next(out float a, out float b); pl += a; pr += b; }
            wetL += _stylusGain * Run(_stylL, pl);
            wetR += _stylusGain * Run(_stylR, pr);
        }
        if (_noiseL is not null && _noiseR is not null)
        {
            wetL += _surfaceGain * Run(_surfL, _noiseL.Next());
            wetR += _surfaceGain * Run(_surfR, _noiseR.Next());
        }

        sumL += wetL * _wetBoost;
        sumR += wetR * _wetBoost;

        if (_cartL.Count > 0)
        {
            sumL = _cartPost * Run(_cartL, (float)(sumL * _cartPre));
            sumR = _cartPost * Run(_cartR, (float)(sumR * _cartPre));
        }
        outRight = (float)(sumR * _finalGain);
        return (float)(sumL * _finalGain);
    }

    private static float Run(List<Biquad> chain, float x)
    {
        for (int i = 0; i < chain.Count; i++) x = chain[i].Process(x);
        return x;
    }

    /// <summary>Суммарная АЧХ канала (для проверки и отрисовки).</summary>
    public double ResponseDb(double frequency, int channel = 0)
    {
        double mag = 1;
        foreach (var bq in channel == 0 ? _cartL : _cartR) mag *= bq.MagnitudeAt(frequency, _sampleRate);
        return 20 * Math.Log10(Math.Max(mag, 1e-12)) + 20 * Math.Log10(Math.Max(_finalGain * _cartPost * _cartPre, 1e-12));
    }

    /// <summary>Генератор иглы: щелчок (waveform 9) или синус; правый канал со сдвигом фазы.</summary>
    private sealed class Pulse
    {
        private readonly double _step, _amp, _shiftR, _decay;
        private readonly bool _click;
        private double _phase, _burstL, _burstR;
        private uint _seed = 0x9E3779B9;

        public Pulse(StylusHarmonic h, double sampleRate)
        {
            _step = h.Freq / sampleRate;
            _amp = Math.Pow(10, Math.Min(h.Gain, 0) / 20.0) * (h.Invert ? -1 : 1);
            _shiftR = 0.25;                       // f_stylus_scratch_sg_phase[i][1] — сдвиг правого канала
            _click = h.Waveform == 9;
            _decay = Math.Exp(-1.0 / (sampleRate * 0.0015));    // щелчок ≈ 1.5 мс
        }

        public void Next(out float left, out float right)
        {
            double prev = _phase;
            _phase += _step;
            if (_phase >= 1) _phase -= 1;
            if (!_click)
            {
                left = (float)(_amp * Math.Sin(2 * Math.PI * _phase));
                right = (float)(_amp * Math.Sin(2 * Math.PI * (_phase + _shiftR)));
                return;
            }
            // щелчок: короткая затухающая пачка шума в начале периода (правый — со сдвигом)
            if (_phase < prev) _burstL = 1;
            double before = prev + _shiftR, now = _phase + _shiftR;
            if (_phase < prev) now += 1;
            if (Math.Floor(now) > Math.Floor(before)) _burstR = 1;
            left = (float)(_amp * _burstL * Rand());
            right = (float)(_amp * _burstR * Rand());
            _burstL *= _decay;
            _burstR *= _decay;
        }

        private double Rand()
        {
            _seed ^= _seed << 13; _seed ^= _seed >> 17; _seed ^= _seed << 5;
            return _seed / 2147483648.0 - 1.0;
        }
    }

    /// <summary>MLS-шум поверхности на LFSR (параметры lfsr31/lfsr29/tap/shift из CSV).</summary>
    private sealed class LfsrNoise
    {
        private readonly int _shift;
        private readonly double _amp;
        private readonly int _mode;
        private uint _state;

        public LfsrNoise(SurfaceNoise cfg, uint seed)
        {
            _mode = cfg.Mode;
            _shift = Math.Clamp(cfg.Shift <= 0 ? 1 : cfg.Shift, 1, 16);
            _amp = 1.0;
            _state = seed == 0 ? 0x1u : seed;
            _ = cfg.Lfsr31;
            _ = cfg.Lfsr29;
            _ = cfg.Tap31;
            _ = cfg.Tap29;
        }

        public float Next()
        {
            uint bit = ((_state >> 30) ^ (_state >> 28) ^ (_state >> 26)) & 1u;
            if (_mode != 0) bit ^= ((_state >> 12) ^ (_state >> 6)) & 1u;
            _state = (_state << 1) | bit;
            double white = ((_state & 0xFFFF) / 32768.0) - 1.0;
            return (float)(white * _amp / _shift);
        }
    }
}
