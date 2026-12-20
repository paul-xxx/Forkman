using System;

namespace Walkman.Core.Sound;

/// <summary>
/// Цепочка эффектов порта: запас по уровню → DSEE → EQ → Clear Bass → DC Phase → VPT → ClearPhase →
/// плёнка → Vinyl (с живым треском) → ламповый усилитель → Dynamic Normalizer → ограничитель.
/// Порядок — наш (в прошивке его задаёт HAL, точный порядок DPF-эффектов неизвестен),
/// поэтому он вынесен в одно место и легко меняется.
/// </summary>
public sealed class DspChain
{
    public DseeProcessor Dsee { get; } = new();
    public Equalizer10 Equalizer { get; } = new();
    public ClearBass ClearBass { get; } = new();
    public DcPhaseLinearizer DcPhase { get; } = new();
    public VptProcessor Vpt { get; } = new();
    public ClearPhaseFilter ClearPhase { get; } = new();
    public TapeEmulator Tape { get; } = new();
    public VinylProcessor Vinyl { get; } = new();
    public VinylCrackle Crackle { get; } = new();
    public TubeAmp Tube { get; } = new();
    public DynamicNormalizer Normalizer { get; } = new();
    public OutputLimiter Limiter { get; } = new();

    public double SampleRate { get; private set; } = 48_000;

    /// <summary>
    /// Запас: если EQ / Clear Bass / DC Phase поднимают какую-то полосу на B дБ, весь сигнал
    /// заранее опускается на B/2 (не больше 6 дБ). Вторую половину подъёма и всё остальное
    /// (DSEE, Vinyl, пики от фазовых фильтров) ловит ограничитель — так подъём баса слышен,
    /// а громкий трек не хрипит. Своё решение порта: в прошивке уровни ведёт DSP.
    /// </summary>
    public double HeadroomDb { get; private set; }
    public const double MaxHeadroomDb = 6;

    private float _preGain = 1f;
    private bool _snapPreGain;          // начало трека: запас сразу на месте, без подъезда
    private object? _headroomKey;

    public void Configure(double sampleRate)
    {
        SampleRate = sampleRate;
        Dsee.Configure(sampleRate);
        Equalizer.Configure(sampleRate);
        ClearBass.Configure(sampleRate);
        DcPhase.Configure(sampleRate);
        Vpt.Configure(sampleRate);
        ClearPhase.Configure(sampleRate);
        Tape.Configure(sampleRate);
        Vinyl.Configure(sampleRate);
        Crackle.Configure(sampleRate);
        Tube.Configure(sampleRate);
        Normalizer.Configure(sampleRate);
        Limiter.Configure(sampleRate);
    }

    /// <summary>
    /// Новый трек или перемотка: вся память эффектов — в ноль. Configure этого не делает
    /// (коэффициенты меняются на ходу без щелчка), поэтому раньше звук — и мусор — прошлого
    /// трека оставался в фильтрах и переходил в следующий.
    /// </summary>
    public void Reset()
    {
        Dsee.ResetState();
        Equalizer.Reset();
        ClearBass.Reset();
        DcPhase.Reset();
        Vpt.Reset();
        ClearPhase.Reset();
        Tape.Reset();
        Vinyl.Reset();
        Crackle.Reset();
        Tube.Reset();
        Normalizer.Reset();
        Limiter.Reset();
        _snapPreGain = true;
    }

    /// <summary>Сколько раз на вход или выход попадали NaN/бесконечность (0 — всё хорошо).</summary>
    public long Faults { get; private set; }

    /// <summary>Отсчёты громче этого (+12 дБ над полной шкалой) в музыке не бывают — это мусор декодера.</summary>
    private const float MaxInput = 4f;

    /// <summary>Наибольший подъём линейных эффектов по слышимому диапазону, дБ.</summary>
    public double MaxBoostDb()
    {
        double max = 0;
        for (double f = 20; f <= 20_000; f *= 1.06)
        {
            double db = (Equalizer.Enabled ? Equalizer.ResponseDb(f) : 0) + ClearBass.ResponseDb(f) + DcPhase.ResponseDb(f)
                      + Vpt.ResponseDb(f) + ClearPhase.ResponseDb(f)
                      + (Vinyl.Enabled ? Vinyl.ResponseDb(f) : 0);
            if (db > max) max = db;
        }
        return max;
    }

    /// <summary>Обрабатывает блок стерео-интерливед float (L,R,L,R…). Апсемплинг DSEE учитывается через <see cref="OutputSampleRate"/>.</summary>
    public void ProcessInterleaved(Span<float> buffer)
    {
        // Один NaN на входе навсегда остаётся в рекурсивных фильтрах, а Android превращает NaN
        // в постоянный ток полного уровня. Поэтому мусор не впускаем и — на всякий случай — не выпускаем.
        bool badInput = false;
        for (int i = 0; i < buffer.Length; i++)
        {
            float v = buffer[i];
            if (!float.IsFinite(v)) { buffer[i] = 0f; badInput = true; }
            else if (v > MaxInput) buffer[i] = MaxInput;
            else if (v < -MaxInput) buffer[i] = -MaxInput;
        }
        if (badInput) Faults++;

        ProcessClean(buffer);

        for (int i = 0; i < buffer.Length; i++)
        {
            if (float.IsFinite(buffer[i])) continue;
            Faults++;
            Reset();
            buffer.Clear();          // короткая тишина вместо гула; со следующего блока звук снова чистый
            return;
        }
    }

    private void ProcessClean(Span<float> buffer)
    {
        // запас по уровню — плавно (за блок) к новому значению, без щелчка при смене настроек
        // пересчёт только при смене настроек (АЧХ по сетке частот — не на каждый блок)
        var key = (Equalizer.Enabled, string.Join(",", Equalizer.Gains.ToArray()), ClearBass.Level, DcPhase.Enabled, DcPhase.Type, Vpt.Mode, ClearPhase.Enabled,
                   Vinyl.Enabled, Vinyl.Type, Vinyl.Amount);
        if (!key.Equals(_headroomKey))
        {
            _headroomKey = key;
            HeadroomDb = Math.Min(MaxHeadroomDb, MaxBoostDb() / 2);
        }
        float targetPre = (float)Math.Pow(10, -HeadroomDb / 20);
        if (_snapPreGain) { _preGain = targetPre; _snapPreGain = false; }
        int frames = buffer.Length / 2;
        float step = frames > 0 ? (targetPre - _preGain) / frames : 0;
        for (int i = 0; i + 1 < buffer.Length; i += 2)
        {
            _preGain += step;
            buffer[i] *= _preGain;
            buffer[i + 1] *= _preGain;
        }
        _preGain = targetPre;

        // DSEE с моделью из прошивки работает блоками (STFT), поэтому идёт до пост-отсчётных эффектов
        Dsee.ProcessBlock(buffer);

        Limiter.BeginBlock();
        for (int i = 0; i + 1 < buffer.Length; i += 2)
        {
            float l = buffer[i], r = buffer[i + 1];
            if (Dsee.CurrentMode == DseeProcessor.Mode.Emulated) Dsee.ProcessEmulated(ref l, ref r);
            Equalizer.Process(ref l, ref r);
            ClearBass.Process(ref l, ref r);
            DcPhase.Process(ref l, ref r);
            Vpt.Process(ref l, ref r);
            ClearPhase.Process(ref l, ref r);
            Tape.Process(ref l, ref r);
            if (Vinyl.Enabled)
            {
                l = Vinyl.Process(l, r, out r);
                Crackle.Process(ref l, ref r);
            }
            Tube.Process(ref l, ref r);
            Normalizer.Process(ref l, ref r);
            Limiter.Process(ref l, ref r);
            buffer[i] = l;
            buffer[i + 1] = r;
        }
    }

    public double OutputSampleRate => SampleRate * Dsee.UpsampleFactor;

    public bool AnyEnabled =>
        Dsee.CurrentMode != DseeProcessor.Mode.Off || Equalizer.Enabled || ClearBass.Enabled ||
        DcPhase.Enabled || Vpt.Enabled || ClearPhase.Enabled || Tape.Enabled || Vinyl.Enabled ||
        Tube.Enabled || Normalizer.Enabled;
}
