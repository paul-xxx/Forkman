using System;
using Hoditman.Core.Audio;

namespace Hoditman.Core.Sound;

/// <summary>Пресеты из @array/equalizer_preset_array (A300 v3.0.2), индексы как в прошивке.</summary>
public enum EqPreset
{
    Off = 0, Bright = 1, Excited = 2, Mellow = 3, Relaxed = 4, Vocal = 5, Custom1 = 6, Custom2 = 7
}

/// <summary>
/// Эквалайзер Hoditman: 10 полос 31…16 кГц, ±20 дБ, шаг 1 дБ
/// (AudioManagerEnum$Eq10BandFreq / MIN_EQ10_GAIN / MAX_EQ10_GAIN).
/// </summary>
public sealed class Equalizer10
{
    public static readonly double[] Frequencies = { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    public const int MinGain = -20;
    public const int MaxGain = 20;
    public const int Bands = 10;

    private readonly int[] _gains = new int[Bands];
    // у каждого канала свои фильтры: общий фильтр на L,R,L,R… видит один поток с удвоенной
    // частотой — полосы съезжают, разница каналов уходит к Найквисту (искажения)
    private readonly Biquad[] _filters = new Biquad[Bands];
    private readonly Biquad[] _filtersR = new Biquad[Bands];
    private double _sampleRate = 48_000;

    public Equalizer10()
    {
        for (int i = 0; i < Bands; i++) { _filters[i] = new Biquad(); _filtersR[i] = new Biquad(); }
    }

    public bool Enabled { get; private set; }
    public EqPreset Preset { get; private set; } = EqPreset.Off;
    public ReadOnlySpan<int> Gains => _gains;

    public int this[int band]
    {
        get => _gains[band];
        set => SetGain(band, value);
    }

    public void Configure(double sampleRate)
    {
        _sampleRate = sampleRate;
        SnapToTarget();
    }

    public void SetEnabled(bool enabled)
    {
        Enabled = enabled;
        if (!enabled) Preset = EqPreset.Off;
        Rebuild();
    }

    /// <summary>Шаг квантования в прошивке — 1 дБ (AIDL setEq10BandGain(int freqIndex, int gainDb)).</summary>
    public void SetGain(int band, int gainDb)
    {
        if (band < 0 || band >= Bands) return;
        _gains[band] = Math.Clamp(gainDb, MinGain, MaxGain);
        if (Preset is not (EqPreset.Custom1 or EqPreset.Custom2)) Preset = EqPreset.Custom1;
        Rebuild();
    }

    public void ApplyPreset(EqPreset preset)
    {
        Preset = preset;
        Enabled = preset != EqPreset.Off;
        var curve = EqPresets.Curve(preset);
        for (int i = 0; i < Bands; i++) _gains[i] = curve is null ? 0 : Math.Clamp(curve[i], MinGain, MaxGain);
        Rebuild();
    }

    // ─── плавное изменение ─────────────────────────────────────────────────
    // Полосы не прыгают к новому значению, а скользят к нему (экспонента ≈ 60 мс): движение
    // ползунка, смена пресета и включение/выключение звучат без рывков и щелчков.
    // Коэффициенты пересчитываются каждые 32 отсчёта, пока идёт переход; память фильтров
    // сохраняется.
    private readonly double[] _current = new double[Bands];
    private const int SmoothStep = 32;
    private const double SmoothMs = 60;
    private int _countdown;
    private bool _moving;

    /// <summary>Идёт переход к новым значениям (для тестов).</summary>
    public bool IsMoving => _moving;

    private double TargetGain(int band) => Enabled ? _gains[band] : 0;

    private void Rebuild() => _moving = true;      // дальше — плавно в Process

    private void StepTowardsTarget(int frames)
    {
        double k = 1 - Math.Exp(-frames / (_sampleRate * SmoothMs / 1000.0));
        bool still = false;
        for (int i = 0; i < Bands; i++)
        {
            double target = TargetGain(i);
            double next = _current[i] + (target - _current[i]) * k;
            if (Math.Abs(target - next) < 0.01) next = target;
            else still = true;
            if (next != _current[i])
            {
                _current[i] = next;
                var design = Math.Abs(next) < 1e-6
                    ? new Biquad()
                    : FilterDesign.Peaking(_sampleRate, Frequencies[i], 1.41, next);
                _filters[i].CopyFrom(design);
                _filtersR[i].CopyFrom(design);
            }
        }
        _moving = still;
    }

    /// <summary>Сразу встать на целевые значения (смена частоты дискретизации, тесты).</summary>
    public void SnapToTarget()
    {
        for (int i = 0; i < Bands; i++)
        {
            _current[i] = TargetGain(i);
            // соседние полосы отстоят на октаву → Q ≈ 1.41 даёт ровную сумму полок
            var design = Math.Abs(_current[i]) < 1e-6
                ? new Biquad()
                : FilterDesign.Peaking(_sampleRate, Frequencies[i], 1.41, _current[i]);
            _filters[i].CopyFrom(design);
            _filtersR[i].CopyFrom(design);
        }
        _moving = false;
    }

    /// <summary>Забыть прошлый звук (новый трек, перемотка): память фильтров — в ноль.</summary>
    public void Reset()
    {
        for (int i = 0; i < Bands; i++) { _filters[i].Reset(); _filtersR[i].Reset(); }
        SnapToTarget();
    }

    /// <summary>Хотя бы одна полоса ещё не нулевая (выключенный EQ дозвучивает спад).</summary>
    private bool Active
    {
        get
        {
            if (_moving) return true;
            for (int i = 0; i < Bands; i++) if (_current[i] != 0) return true;
            return false;
        }
    }

    public void Process(ref float l, ref float r)
    {
        if (!Active) return;
        if (_moving && --_countdown <= 0)
        {
            _countdown = SmoothStep;
            StepTowardsTarget(SmoothStep);
        }
        for (int i = 0; i < Bands; i++)
        {
            if (_current[i] == 0) continue;
            l = _filters[i].Process(l);
            r = _filtersR[i].Process(r);
        }
    }

    /// <summary>АЧХ по целевым значениям полос, дБ (для тестов, отрисовки и запаса по уровню).</summary>
    public double ResponseDb(double frequency)
    {
        double mag = 1;
        for (int i = 0; i < Bands; i++)
        {
            double g = TargetGain(i);
            if (g == 0) continue;
            mag *= FilterDesign.Peaking(_sampleRate, Frequencies[i], 1.41, g).MagnitudeAt(frequency, _sampleRate);
        }
        return 20 * Math.Log10(Math.Max(mag, 1e-9));
    }
}

/// <summary>
/// Кривые пресетов. ВНИМАНИЕ: в APK числовых кривых нет — их считает аудиосервис
/// (см. _out/SOUNDADJUSTMENT.md §10, вопрос 2). Пока это наши кривые, подобранные
/// по смыслу названий; когда разберём таблицы DPFHEQ из audio.primary.icx1293.so,
/// подставим настоящие значения — форма класса от этого не изменится.
/// </summary>
public static class EqPresets
{
    private static readonly int[] Bright = { 2, 3, 3, 2, 0, 0, 1, 2, 3, 3 };
    private static readonly int[] Excited = { 4, 4, 2, 0, -1, -1, 1, 3, 4, 4 };
    private static readonly int[] Mellow = { 2, 2, 1, 0, 0, -1, -2, -3, -3, -2 };
    private static readonly int[] Relaxed = { 0, -1, -1, 0, 0, 0, -1, -2, -2, -1 };
    private static readonly int[] Vocal = { -2, -1, 0, 2, 4, 4, 2, 0, -1, -2 };

    public static int[]? Curve(EqPreset preset) => preset switch
    {
        EqPreset.Bright => Bright,
        EqPreset.Excited => Excited,
        EqPreset.Mellow => Mellow,
        EqPreset.Relaxed => Relaxed,
        EqPreset.Vocal => Vocal,
        _ => null
    };

    public static string Name(EqPreset preset) => preset switch
    {
        EqPreset.Off => "Off",
        EqPreset.Bright => "Bright",
        EqPreset.Excited => "Excited",
        EqPreset.Mellow => "Mellow",
        EqPreset.Relaxed => "Relaxed",
        EqPreset.Vocal => "Vocal",
        EqPreset.Custom1 => "Custom 1",
        EqPreset.Custom2 => "Custom 2",
        _ => "?"
    };
}

/// <summary>Deep Bass: полка на низких частотах. В этих APK регулятора нет (он в сервисе), поэтому ±10 дБ / 62 Гц.</summary>
public sealed class DeepBass
{
    private readonly Biquad _filter = new(), _filterR = new();
    private double _sampleRate = 48_000;

    public const int MinLevel = -10;
    public const int MaxLevel = 10;

    public int Level { get; private set; }
    public bool Enabled => Level != 0;

    public void Configure(double sampleRate)
    {
        _sampleRate = sampleRate;
        SnapToTarget();
    }

    public void SetLevel(int level)
    {
        Level = Math.Clamp(level, MinLevel, MaxLevel);
        Rebuild();
    }

    // уровень скользит к новому значению (≈ 60 мс), как полосы эквалайзера
    private double _current;
    private int _countdown;

    private void Rebuild()
    {
        if (_sampleRate <= 0) return;
    }

    /// <summary>Забыть прошлый звук (новый трек, перемотка).</summary>
    public void Reset()
    {
        _filter.Reset();
        _filterR.Reset();
        SnapToTarget();
    }

    private void Design(double level)
    {
        var design = Math.Abs(level) < 1e-6 ? new Biquad() : FilterDesign.LowShelf(_sampleRate, 62, 0.9, level);
        _filter.CopyFrom(design);
        _filterR.CopyFrom(design);
    }

    public void SnapToTarget()
    {
        _current = Level;
        Design(_current);
    }

    public void Process(ref float l, ref float r)
    {
        if (_current == Level && Level == 0) return;
        if (_current != Level && --_countdown <= 0)
        {
            _countdown = 32;
            double k = 1 - Math.Exp(-32 / (_sampleRate * 0.060));
            _current += (Level - _current) * k;
            if (Math.Abs(Level - _current) < 0.01) _current = Level;
            Design(_current);
        }
        l = _filter.Process(l);
        r = _filterR.Process(r);
    }
    /// <summary>АЧХ при целевом уровне, дБ.</summary>
    public double ResponseDb(double frequency) => Level == 0 ? 0
        : 20 * Math.Log10(Math.Max(FilterDesign.LowShelf(_sampleRate, 62, 0.9, Level).MagnitudeAt(frequency, _sampleRate), 1e-9));
}
