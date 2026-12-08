using System;
using Walkman.Core.Audio;
using Walkman.Core.Sound.Dsee;

namespace Walkman.Core.Sound;

/// <summary>
/// DSEE (Digital Sound Enhancement Engine) с НАСТОЯЩЕЙ моделью из прошивки.
///
/// Три режима:
///  * <see cref="Mode.Off"/> — сквозной;
///  * <see cref="Mode.Emulated"/> — своя быстрая эмуляция: ×2 апсемплер + гармоники;
///  * <see cref="Mode.FirmwareModel"/> — сеть Sony из `vendor/etc/DseeAi_ICX1293.bin`:
///    разбор контейнера и веса настоящие (см. <see cref="DseeAiContainer"/>), анализ/синтез
///    полос — наш (в прошивке там рантайм-фильтры банка DSX).
/// </summary>
public sealed class DseeProcessor
{
    public enum Mode { Off, Emulated, FirmwareModel }

    /// <summary>Состояние тракта эмуляции для одного канала.</summary>
    private sealed class EmuState
    {
        public readonly float[] UpHistory = new float[63];
        public readonly float[] Exciter = new float[32];
        public int UpPos;
        public int ExcPos;
        public Biquad HpHarmonics = new();
        public Biquad HpTransients = new();

        public void Reset(float sampleRate)
        {
            Array.Clear(UpHistory);
            Array.Clear(Exciter);
            UpPos = ExcPos = 0;
            HpHarmonics = FilterDesign.HighPass(sampleRate, 3_000, 0.7);
            HpTransients = FilterDesign.HighPass(sampleRate, 1_200, 0.7);
        }
    }

    private readonly float[] _halfBand = new float[63];
    private readonly EmuState _left = new();
    private readonly EmuState _right = new();

    private DseeBandExtender? _extL;
    private DseeBandExtender? _extR;
    private float[] _scratchL = Array.Empty<float>();
    private float[] _scratchR = Array.Empty<float>();
    private double _sampleRate = 48_000;

    public Mode CurrentMode { get; private set; } = Mode.Off;
    public float HarmonicsAmount { get; set; } = 0.25f;
    public float TransientAmount { get; set; } = 0.15f;
    public float UpsampleFactor => CurrentMode == Mode.Off ? 1f : 2f;
    public DseeAiContainer? Model { get; private set; }
    public int PredictedBands => _extL?.PredictedBands ?? 0;
    /// <summary>Множитель, которым лимитер последний раз приглушил блок (1 — не понадобился).</summary>
    public float LastTrim { get; private set; } = 1f;
    /// <summary>Граница сигнала, найденная последним кадром (Гц).</summary>
    public double LastCutoffHz => _extL?.LastCutoffHz ?? 0;
    private float _outputTrimDb;

    /// <summary>Насколько громко добавлять синтезированный верх (дБ). Значение сразу уходит в тракт.</summary>
    public float OutputTrimDb
    {
        get => _outputTrimDb;
        set
        {
            _outputTrimDb = value;
            if (_extL is not null) _extL.OutputTrimDb = value;
            if (_extR is not null) _extR.OutputTrimDb = value;
        }
    }
    private double _cutoffHintHz = double.NaN;
    private int _sourceRate;

    /// <summary>Полоса среза из таблицы прошивки для текущего трека (8…16) или −1 — кодек неизвестен.</summary>
    public int SourceCutoffBand { get; private set; } = -1;

    /// <summary>
    /// Кодек и битрейт текущего трека → полоса среза по таблицам прошивки (<see cref="Dsee.DseeCodecTable"/>):
    /// по ней выбирается модель сети set1_(полоса−8). Lossless — синтез выключен.
    /// </summary>
    public void SetSourceCodec(string? codec, int bitRateBps, int sourceSampleRate)
    {
        int band = Dsee.DseeCodecTable.CutoffBand(codec, bitRateBps);
        SourceCutoffBand = band;
        int fs = sourceSampleRate > 0 ? sourceSampleRate : (int)_sampleRate;
        _cutoffHintHz = band < 0 ? double.NaN : Dsee.DseeCodecTable.CutoffHz(band, fs);
        _sourceRate = Math.Max(0, sourceSampleRate);
        if (_extL is not null) { _extL.CutoffHintHz = _cutoffHintHz; _extL.SourceSampleRate = _sourceRate; }
        if (_extR is not null) { _extR.CutoffHintHz = _cutoffHintHz; _extR.SourceSampleRate = _sourceRate; }
    }

    private float _strength = 0.8f;

    /// <summary>0…1 — насколько доверять предсказанию сети. Значение сразу уходит в тракт.</summary>
    public float Strength
    {
        get => _strength;
        set
        {
            _strength = value;
            if (_extL is not null) _extL.Strength = value;
            if (_extR is not null) _extR.Strength = value;
        }
    }
    /// <summary>Диагностика: кадров обработано / в скольких синтезировался верх.</summary>
    public long FramesProcessed => _extL?.FramesProcessed ?? 0;
    public long FramesSynthesized => _extL?.FramesSynthesized ?? 0;
    public double LastSynthesizedBandDb => _extL?.LastSynthesizedBandDb ?? 0;
    public DseeBandExtender? LeftExtender => _extL;

    public DseeProcessor()
    {
        DesignHalfBand();
        Configure(48_000);
    }

    public void Configure(double sampleRate)
    {
        _sampleRate = sampleRate;
        _left.Reset((float)sampleRate);
        _right.Reset((float)sampleRate);
        RebuildExtenders();
    }

    public void SetMode(Mode mode)
    {
        var next = mode == Mode.FirmwareModel && _extL is null ? Mode.Emulated : mode;
        if (next == CurrentMode) return;
        CurrentMode = next;
        // при включении/выключении не тащим накопленное состояние — иначе щелчок
        _extL?.Reset();
        _extR?.Reset();
    }

    /// <summary>Загрузка настоящей модели: DseeAi_ICX1293.bin + DseeAi_ICX1293.dcfg.</summary>
    public DseeAiContainer LoadModel(ReadOnlySpan<byte> bin, ReadOnlySpan<byte> dcfg)
    {
        Model = DseeAiContainer.Parse(bin, dcfg);
        RebuildExtenders();
        return Model;
    }

    private void RebuildExtenders()
    {
        if (Model is null) return;
        try
        {
            bool hires = _sampleRate > 48_000;
            _extL = new DseeBandExtender((int)_sampleRate, Model, hires, 0) { OutputTrimDb = _outputTrimDb, Strength = _strength, CutoffHintHz = _cutoffHintHz, SourceSampleRate = _sourceRate };
            _extR = new DseeBandExtender((int)_sampleRate, Model, hires, 0) { OutputTrimDb = _outputTrimDb, Strength = _strength, CutoffHintHz = _cutoffHintHz, SourceSampleRate = _sourceRate };
        }
        catch (InvalidOperationException)
        {
            _extL = _extR = null;
        }
    }

    /// <summary>Блочная обработка стерео-буфера для режима FirmwareModel (STFT + сеть).</summary>
    public void ProcessBlock(Span<float> interleaved)
    {
        if (CurrentMode != Mode.FirmwareModel || _extL is null || _extR is null) return;

        int frames = interleaved.Length / 2;
        if (_scratchL.Length < frames) { _scratchL = new float[frames]; _scratchR = new float[frames]; }
        for (int i = 0; i < frames; i++)
        {
            _scratchL[i] = interleaved[2 * i];
            _scratchR[i] = interleaved[2 * i + 1];
        }

        _extL.Process(_scratchL.AsSpan(0, frames));
        _extR.Process(_scratchR.AsSpan(0, frames));

        // синтез добавляет верх — следим, чтобы блок не вышел за полную шкалу (иначе клиппинг)
        float peak = 0;
        for (int i = 0; i < frames; i++)
        {
            float al = Math.Abs(_scratchL[i]);
            float ar = Math.Abs(_scratchR[i]);
            if (al > peak) peak = al;
            if (ar > peak) peak = ar;
        }
        // раньше блок целиком приглушался при пике > 0.99 — ступенька громкости на каждом блоке;
        // теперь перегруз ловит общий ограничитель на выходе цепочки (OutputLimiter)
        float trim = 1f;
        LastTrim = peak > 0.99f ? 0.99f / peak : 1f;

        for (int i = 0; i < frames; i++)
        {
            interleaved[2 * i] = _scratchL[i] * trim;
            interleaved[2 * i + 1] = _scratchR[i] * trim;
        }
    }

    /// <summary>Сброс накопленного состояния (перемотка, стоп) — чтобы не тянуть старый звук.</summary>
    public void ResetState()
    {
        _extL?.Reset();
        _extR?.Reset();
        Array.Clear(_halfBand, 0, 0);     // halfband пересоздавать не нужно
        _left.Reset((float)_sampleRate);
        _right.Reset((float)_sampleRate);
    }

    /// <summary>Поканальная эмуляция (режим Emulated).</summary>
    public void ProcessEmulated(ref float left, ref float right)
    {
        left = Emulate(_left, left);
        right = Emulate(_right, right);
    }

    /// <summary>Один отсчёт через тракт эмуляции (для тестов и моно-режима).</summary>
    public float ProcessMono(float x) => Emulate(_left, x);

    private float Emulate(EmuState st, float x)
    {
        float harmonicSource = st.HpHarmonics.Process(x);
        float harmonics = harmonicSource - SoftClip(harmonicSource * 2.2f) * 0.5f;

        float hp = st.HpTransients.Process(x);
        st.Exciter[st.ExcPos] = Math.Abs(hp);
        st.ExcPos = (st.ExcPos + 1) & 31;
        float avg = 0;
        for (int i = 0; i < 32; i++) avg += st.Exciter[i];
        avg /= 32f;
        float transient = (Math.Abs(hp) - avg) * TransientAmount;
        if (transient < 0) transient = 0;

        float enhanced = x + harmonics * HarmonicsAmount + Math.Sign(x) * transient;

        st.UpHistory[st.UpPos] = enhanced;
        st.UpPos = (st.UpPos + 1) % st.UpHistory.Length;
        float acc = 0;
        for (int k = 0; k < st.UpHistory.Length; k++)
        {
            int idx = (st.UpPos + k) % st.UpHistory.Length;
            acc += st.UpHistory[idx] * _halfBand[k] * 2f;
        }
        return acc;
    }

    private void DesignHalfBand()
    {
        const int n = 63;
        double beta = 8.6, mid = (n - 1) / 2.0;
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i - mid;
            double sinc = t == 0 ? 0.5 : Math.Sin(Math.PI * t / 2) / (Math.PI * t);
            double r = 2 * t / (n - 1);
            double i0Arg = beta * Math.Sqrt(Math.Max(0, 1 - r * r));
            double w = BesselI0(i0Arg) / BesselI0(beta);
            _halfBand[i] = (float)(sinc * w);
            sum += _halfBand[i];
        }
        for (int i = 0; i < n; i++) _halfBand[i] = (float)(_halfBand[i] / sum);
    }

    private static double BesselI0(double x)
    {
        double sum = 1, term = 1;
        for (int k = 1; k < 40; k++)
        {
            term *= (x / (2.0 * k)) * (x / (2.0 * k));
            sum += term;
            if (term < 1e-12 * sum) break;
        }
        return sum;
    }

    private static float SoftClip(float v)
    {
        float a = Math.Abs(v);
        if (a <= 1f) return v;
        float t = 1f - 1f / a;
        return Math.Sign(v) * (0.75f + 0.25f * MathF.Tanh(t * 3f));
    }

    public string Describe() => CurrentMode switch
    {
        Mode.FirmwareModel => _extL?.Describe() ?? "DSEE: модель не загружена",
        Mode.Emulated => "DSEE: эмуляция (×2 + гармоники)",
        _ => "DSEE: выключен"
    };
}
