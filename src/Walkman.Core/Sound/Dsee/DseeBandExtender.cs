using System;

namespace Walkman.Core.Sound.Dsee;

/// <summary>Быстрое БПФ по основанию 2 — без внешних зависимостей.</summary>
internal static class Fft
{
    public static void Complex(Span<float> re, Span<float> im, bool inverse)
    {
        int n = re.Length;
        if (n <= 1) return;
        if ((n & (n - 1)) != 0) throw new ArgumentException("длина должна быть степенью двойки");

        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = 2 * Math.PI / len * (inverse ? 1 : -1);
            float wRe = (float)Math.Cos(angle), wIm = (float)Math.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                float curRe = 1, curIm = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = i + k + len / 2;
                    float tRe = re[b] * curRe - im[b] * curIm;
                    float tIm = re[b] * curIm + im[b] * curRe;
                    re[b] = re[a] - tRe;
                    im[b] = im[a] - tIm;
                    re[a] += tRe;
                    im[a] += tIm;
                    float nextRe = curRe * wRe - curIm * wIm;
                    curIm = curRe * wIm + curIm * wRe;
                    curRe = nextRe;
                }
            }
        }

        if (inverse)
            for (int i = 0; i < n; i++) { re[i] /= n; im[i] /= n; }
    }
}

/// <summary>
/// DSEE AI: обвязка вокруг сети из прошивки.
///
/// НАСТОЯЩЕЕ (из Sony): сама сеть — 12 свёрток 8×3 + CReLU + линейная регрессия на 24 полосы,
/// веса int8 с пер-слойным 2^G, bias float32, стандартизация.
///
/// СИНТЕЗ — как в прошивке (разобрано по `dsx_v2_envelope_extrapolation` @0x129654 и
/// `dsx_v2_FIR_2band_filtering` @0x12d094): верх строится НЕ из гармоник, а из настоящего
/// материала полосы под границей среза. В прошивке это зеркальный образ при ×2-интерполяции
/// (полифазный 41-точечный КИХ), а КИХ каждый кадр собирается из коэффициентов полос:
/// усиление полосы = 10^((цель − уровень полосы-источника)/20), с ограничением скорости
/// изменения цели за кадр и потолком. Здесь то же в STFT:
///
///   1. граница среза — по бинам, с удержанием максимума ~3 с (не прыгает от кадра к кадру);
///   2. полоса под границей копируется вверх со сдвигом, кратным 4 бинам — при шаге N/4
///      это точный частотный сдвиг (фаза согласована, «песка» нет);
///   3. сеть задаёт наклон огибающей; усиление полосы = цель − уровень копии, сглаживается;
///   4. у тональных источников к копии подмешивается шум по той же огибающей — чтобы
///      сдвинутые тоны не звенели;
///   5. низ (всё ниже границы) не трогается.
///
/// Прежний синтез «по гармоникам пиков» давал ровные тональные линии — это и был металл.
///
/// Обработка ПОТОКОВАЯ: задержка тракта 1023 отсчёта (≈ 21 мс при 48 кГц), без стыков.
/// </summary>
public sealed class DseeBandExtender
{
    public static readonly int BandCount = 24;
    private const int FftSize = 1024;
    private const int HopSize = 256;                    // перекрытие 75 %: Σw² = 1.5 для окна Ханна
    private const float WindowSumSquares = 1.5f;
    private const int MeasuredBands = 8;                // сеть обучена на 8 измеряемых нижних полосах

    /// <summary>Задержка тракта: столько отсчётов накапливается до первого полного кадра.</summary>
    public const int LatencySamples = FftSize - 1;

    private readonly int _sampleRate;
    private readonly DseeAiContainer _container;
    private readonly float[] _window;
    private readonly float[] _bandEdges;
    private readonly DseeNetwork _network;
    private readonly float[] _targetDb = new float[BandCount];

    // ─── буферы без выделений в реальном времени ───────────────────────────────
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];
    private readonly float[] _bandDb = new float[BandCount];
    private readonly float[] _predicted = new float[BandCount];
    private readonly float[] _netInput = new float[BandCount];
    private readonly float[] _inBuf = new float[FftSize];
    private readonly float[] _ola = new float[FftSize];
    private readonly float[] _power = new float[FftSize / 2 + 1];
    private readonly float[] _gainDb = new float[BandCount];      // сглаженное усиление полос, дБ
    private readonly float[] _binGain = new float[FftSize / 2 + 1];
    private float[] _outQueue = new float[FftSize * 4];
    private int _inCount;
    private int _outCount = LatencySamples;             // очередь стартует с тишины — это и есть задержка

    // граница среза: максимум по 6 отрезкам ≈ 0,5 с — держится ~3 с, кадр её не сдвигает
    private const int HoldSegments = 6;
    private readonly int[] _holdMax = new int[HoldSegments];
    private int _holdSegment;
    private int _holdFrames;
    private readonly int _framesPerSegment;
    private int _cutoffBin;                             // 0 — граница ещё не найдена
    // ─── анализ Sony: 16 полос Fs/32 на блоках 128 отсчётов → сеть set1_(w20−8) ─────
    private SonyBandAnalyzer _analyzer = new();
    private int _sourceRate;

    /// <summary>
    /// Частота дискретизации файла. Полосы Sony (Fs/32) строятся на её сетке, даже если тракт
    /// работает на 48 кГц: модели обучены на полосах частоты файла (на сетке 48 кГц у 44,1 кГц MP3
    /// верх выходил на 2…7 дБ ярче). 0 — равна частоте обработки.
    /// </summary>
    public int SourceSampleRate
    {
        get => _sourceRate > 0 ? _sourceRate : _sampleRate;
        set
        {
            int v = value > 0 ? value : 0;
            if (v == _sourceRate) return;
            _sourceRate = v;
            _analyzer = new SonyBandAnalyzer(SourceSampleRate / (double)_sampleRate);
            _netBand = -1;
            _sonyReady = false;
            foreach (var n in _nets) n?.Reset();
        }
    }

    /// <summary>Ширина полосы Sony в бинах STFT (32 при равных частотах).</summary>
    private double BandBins => FftSize / 32.0 * SourceSampleRate / _sampleRate;
    private readonly DseeStreamNet?[] _nets = new DseeStreamNet?[8];
    private readonly float[][] _levelHistory = CreateHistory();
    private int _levelPos;
    private int _netBand = -1;                          // полоса среза, для которой сейчас идёт сеть
    private readonly float[] _sonyPred = new float[16];
    private int _sonyPredCount;
    private readonly float[] _sonyLevels = new float[SonyBandAnalyzer.Bands];
    private bool _sonyReady;
    private readonly float[] _srcRms = new float[4];

    private static float[][] CreateHistory()
    {
        var h = new float[16][];
        for (int i = 0; i < h.Length; i++) { h[i] = new float[SonyBandAnalyzer.Bands]; Array.Fill(h[i], -120f); }
        return h;
    }

    /// <summary>
    /// Подсказка кодека: частота среза по таблице прошивки (<see cref="DseeCodecTable"/>), Гц.
    /// NaN — кодек неизвестен (только измеренная граница), +∞ — lossless, синтез выключен.
    /// </summary>
    public double CutoffHintHz { get; set; } = double.NaN;

    /// <summary>Ограничение изменения усиления полосы за кадр STFT (5,3 мс), дБ. Симметрично: при +3/−1,5
    /// уровень верха смещался вверх (на пиках поднимался быстрее, чем опускался).</summary>
    public float SlewUpDb { get; set; } = 1.5f;
    public float SlewDownDb { get; set; } = 1.5f;
    private uint _noise = 0x9E3779B9u;

    public int PredictedBands { get; }
    public bool UseHighRes { get; }

    /// <summary>0 — выключено, 1 — полностью доверять предсказанию сети.</summary>
    public float Strength { get; set; } = 0.8f;

    /// <summary>
    /// Поправка уровня синтезированного верха, дБ. 0 — естественное продолжение спектра
    /// (наклон по сети, всегда тише полосы под границей); плюс — ярче.
    /// </summary>
    public float OutputTrimDb { get; set; } = 0f;

    /// <summary>Пик последнего обработанного блока — для индикатора уровня и тестов.</summary>
    public float LastPeak { get; private set; }
    /// <summary>Граница сигнала (Гц), определённая в последнем кадре.</summary>
    public double LastCutoffHz { get; private set; }
    /// <summary>Диагностика: сколько кадров обработано и в скольких синтезировался верх.</summary>
    public long FramesProcessed { get; private set; }
    public long FramesSynthesized { get; private set; }
    public double LastSynthesizedBandDb { get; private set; }
    /// <summary>Диагностика по полосам: цель и что получилось (дБ) в последнем синтезированном кадре.</summary>
    public readonly float[] DebugTargetDb = new float[BandCount];
    public readonly float[] DebugResultDb = new float[BandCount];
    public int DebugCutoffBand { get; private set; }
    public float DebugAnchorDb { get; private set; }

    public DseeBandExtender(int sampleRate, DseeAiContainer container, bool useHighRes = false, int modelIndex = 0)
    {
        _sampleRate = sampleRate;
        _container = container;
        UseHighRes = useHighRes;

        DseeNetwork? net = useHighRes ? container.HighResModel : null;
        net ??= container.StandardModels.Count > 0
            ? container.StandardModels[Math.Clamp(modelIndex, 0, container.StandardModels.Count - 1)]
            : null;
        _network = net ?? throw new InvalidOperationException("в контейнере нет моделей");
        PredictedBands = _network.PredictedBands;

        _window = new float[FftSize];
        for (int i = 0; i < FftSize; i++) _window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (FftSize - 1));
        Array.Fill(_targetDb, float.NaN);

        _bandEdges = BuildBandEdges(sampleRate, BandCount);
        _framesPerSegment = Math.Max(1, (int)(0.5 * sampleRate / HopSize));
        Array.Fill(_gainDb, float.NaN);
    }

    /// <summary>Границы 24 полос: линейно от 0 до Найквиста (по 1 кГц при 48 кГц).</summary>
    public static float[] BuildBandEdges(int sampleRate, int bands)
    {
        var edges = new float[bands + 1];
        double hi = sampleRate / 2.0;
        for (int i = 0; i <= bands; i++) edges[i] = (float)(hi * i / (double)bands);
        return edges;
    }

    /// <summary>Один кадр через сеть: на вход 24 полосы в дБ (верхние 16 — нули).</summary>
    public float[] Predict(float[] bandDb)
    {
        var input = new float[BandCount];
        Array.Copy(bandDb, input, Math.Min(bandDb.Length, BandCount));
        for (int i = MeasuredBands; i < BandCount; i++) input[i] = 0f;
        return _network.Forward(input);
    }

    /// <summary>Сбросить состояние тракта (после смены настроек или перемотки).</summary>
    public void Reset()
    {
        Array.Clear(_inBuf);
        Array.Clear(_ola);
        _inCount = 0;
        Array.Clear(_outQueue);
        _outCount = LatencySamples;
        Array.Fill(_targetDb, float.NaN);
        Array.Fill(_gainDb, float.NaN);
        Array.Clear(_holdMax);
        _holdSegment = 0;
        _holdFrames = 0;
        _cutoffBin = 0;
        _analyzer.Reset();
        foreach (var n in _nets) n?.Reset();
        foreach (var h in _levelHistory) Array.Fill(h, -120f);
        _netBand = -1;
        _sonyReady = false;
        LastPeak = 0;
    }

    /// <summary>
    /// STFT → синтез отсутствующих полос → ISTFT с перекрытием. Потоково, без ступенек
    /// на стыках кусков: сколько отсчётов пришло, столько и ушло (с задержкой
    /// <see cref="LatencySamples"/>).
    /// </summary>
    public void Process(Span<float> mono)
    {
        int n = mono.Length;
        if (n == 0) return;

        EnsureQueue(_outCount + n + HopSize);

        float peak = 0;
        for (int i = 0; i < n; i++)
        {
            _inBuf[_inCount++] = mono[i];
            if (_analyzer.Push(mono[i])) OnAnalysisBlock();
            while (_inCount >= FftSize)
            {
                ProcessFrame();

                // первые HopSize отсчётов накопителя сложены полностью — они готовы
                for (int k = 0; k < HopSize; k++)
                {
                    float v = _ola[k] / WindowSumSquares;
                    _outQueue[_outCount++] = v;
                    float a = Math.Abs(v);
                    if (a > peak) peak = a;
                }

                // сдвигаем вход на шаг кадра
                Array.Copy(_inBuf, HopSize, _inBuf, 0, FftSize - HopSize);
                _inCount -= HopSize;

                // и накопитель перекрытия
                Array.Copy(_ola, HopSize, _ola, 0, FftSize - HopSize);
                Array.Clear(_ola, FftSize - HopSize, HopSize);
            }
        }

        // очередь всегда не короче n: она стартует с LatencySamples нулей
        int take = Math.Min(n, _outCount);
        for (int i = 0; i < take; i++) mono[i] = _outQueue[i];
        for (int i = take; i < n; i++) mono[i] = 0f;

        int rest = _outCount - take;
        if (rest > 0) Array.Copy(_outQueue, take, _outQueue, 0, rest);
        _outCount = rest;
        LastPeak = peak;
    }

    private void EnsureQueue(int needed)
    {
        if (_outQueue.Length >= needed) return;
        int size = Math.Max(needed, _outQueue.Length * 2);
        Array.Resize(ref _outQueue, size);
    }

    /// <summary>Один кадр: окно → БПФ → полосы → сеть → синтез → ОБПФ → перекрытие.</summary>
    private void ProcessFrame()
    {
        for (int i = 0; i < FftSize; i++)
        {
            float s = _inBuf[i] * _window[i];
            _re[i] = s;
            _im[i] = 0f;
        }

        Fft.Complex(_re, _im, inverse: false);

        FramesProcessed++;
        if (Synthesize(_re, _im)) FramesSynthesized++;

        Fft.Complex(_re, _im, inverse: true);

        for (int i = 0; i < FftSize; i++) _ola[i] += _re[i] * _window[i];
    }

    private void MeasureBands(float[] re, float[] im, float[] db)
    {
        int half = FftSize / 2;
        for (int b = 0; b < BandCount; b++)
        {
            double lo = _bandEdges[b] / _sampleRate * FftSize;
            double hi = _bandEdges[b + 1] / _sampleRate * FftSize;
            int from = Math.Clamp((int)Math.Floor(lo), 1, half - 1);
            int to = Math.Clamp((int)Math.Ceiling(hi), from + 1, half);
            double energy = 0;
            for (int k = from; k < to; k++) energy += re[k] * re[k] + im[k] * im[k];
            energy /= to - from;
            db[b] = (float)(10 * Math.Log10(energy + 1e-20));
        }
    }

    /// <summary>Мощность бина, соответствующая синусу полной шкалы (окно Ханна 1024: |X| = N/4).</summary>
    private const float FullScalePower = FftSize / 4f * (FftSize / 4f);

    /// <summary>
    /// Граница среза в этом кадре (бин, с которого сигнала нет), или −1 — кадр не говорит
    /// ничего определённого (тишина, плавный естественный спад без «стены» кодека).
    /// </summary>
    private int EstimateEdge(int half, out float peak)
    {
        peak = 0;
        for (int k = 1; k < half; k++) if (_power[k] > peak) peak = _power[k];
        if (peak < FullScalePower * 1e-8f) return -1;                   // тише −80 дБFS — тишина

        float floor = Math.Max(peak * 1e-7f, FullScalePower * 1e-11f);  // −70 дБ от пика
        int edge = -1;
        for (int k = half - 2; k >= 2; k--)
        {
            float local = (_power[k - 1] + _power[k] + _power[k + 1]) / 3f;
            if (local > floor) { edge = k + 1; break; }
        }
        if (edge < 0) return -1;
        if (edge >= half - 2) return half;                              // сигнал до самого Найквиста

        // «стена» кодека: сразу под границей ещё есть сигнал (не тише −55 дБ от пика)
        double below = 0;
        int from = Math.Max(1, edge - 8);
        for (int k = from; k < edge; k++) below += _power[k];
        below /= edge - from;
        return below > peak * 3.2e-6 ? edge : -1;
    }

    private void UpdateCutoff(int edge, int half)
    {
        if (edge > 0 && edge > _holdMax[_holdSegment]) _holdMax[_holdSegment] = edge;
        if (++_holdFrames >= _framesPerSegment)
        {
            _holdFrames = 0;
            _holdSegment = (_holdSegment + 1) % HoldSegments;
            _holdMax[_holdSegment] = 0;
        }
        int hold = 0;
        foreach (int v in _holdMax) hold = Math.Max(hold, v);
        if (hold > 0) _cutoffBin = hold;                                  // нет сведений — граница прежняя
    }

    private float NextNoisePhase()
    {
        _noise ^= _noise << 13;
        _noise ^= _noise >> 17;
        _noise ^= _noise << 5;
        return _noise * (2f * MathF.PI / 4294967296f);
    }

    /// <summary>Сеть для полосы среза w20 (модель set1_(w20−8)); создаётся при первом обращении.</summary>
    private DseeStreamNet? NetFor(int w20)
    {
        if (_container.StandardModels.Count == 0) return null;
        int idx = Math.Min(Math.Clamp(w20 - 8, 0, 7), _container.StandardModels.Count - 1);
        return _nets[idx] ??= new DseeStreamNet(_container.StandardModels[idx]);
    }

    /// <summary>Блок 128 отсчётов готов: уровни 16 полос Sony → сеть текущей полосы среза.</summary>
    private void OnAnalysisBlock()
    {
        var levels = _analyzer.LevelDb;
        _levelPos = (_levelPos + 1) % _levelHistory.Length;
        Array.Copy(levels, _levelHistory[_levelPos], SonyBandAnalyzer.Bands);
        if (_netBand < 8 || _netBand >= 16) return;
        var net = NetFor(_netBand);
        if (net is null) return;
        net.Step(levels.AsSpan(_netBand - 8, 8));
        if (!net.Ready) return;
        _sonyPredCount = Math.Min(net.Output.Length, 16 - _netBand);
        Array.Copy(net.Output, _sonyPred, _sonyPredCount);
        // уровни источника — того же момента, что вход сети (задержка ResDelay = net.Delay кадров)
        int back = ((_levelPos - net.Delay) % _levelHistory.Length + _levelHistory.Length) % _levelHistory.Length;
        Array.Copy(_levelHistory[back], _sonyLevels, SonyBandAnalyzer.Bands);
        _sonyReady = true;
    }

    /// <summary>
    /// Полоса среза (Fs/32) для этого кадра: подсказка кодека (таблица прошивки) и измеренная
    /// граница — берётся меньшая, чтобы вход сети не попадал в зону спада фильтра кодека.
    /// −1 — синтезировать не нужно.
    /// </summary>
    private int ChooseCutoffBand()
    {
        double bandBins = BandBins;
        double fs = _sampleRate;
        if (double.IsPositiveInfinity(CutoffHintHz)) return -1;                 // lossless по кодеку
        int hint = !double.IsNaN(CutoffHintHz) && CutoffHintHz > 0
            ? (int)Math.Floor(CutoffHintHz * 32 / SourceSampleRate + 1e-6) : -1;

        int measured = -1;
        if (_cutoffBin > 0)
        {
            double hz = _cutoffBin * fs / FftSize;
            // граница у самого Найквиста (lossless, в т.ч. 44,1 кГц, поднятые до 48 кГц) — нечего восстанавливать
            if (hz > 19_500) return -1;
            if (hint < 0 && hz < 9000) return -1;                                // не срез кодека, а тёмный материал
            measured = (int)Math.Floor(_cutoffBin / bandBins + 1e-6);
        }
        int w20 = hint >= 0 ? (measured >= 0 ? Math.Min(hint, measured) : hint) : measured;
        return w20 >= 8 && w20 < 16 ? w20 : -1;
    }

    /// <summary>
    /// Синтез верхних полос (`envelope_extrapolation` + `FIR_2band_filtering`): полосы над срезом
    /// w20 — копии 4 полос под ним (карта источников 0,1,2,3,0,1,2 из `set_ibmap`), усиление
    /// полосы = предсказание сети − уровень источника (оба в единицах банка анализа Sony).
    /// Полосы ниже среза не изменяются; где у оригинала над срезом уже есть сигнал, копия
    /// добавляет только недостающее.
    /// </summary>
    private bool Synthesize(float[] re, float[] im)
    {
        int half = FftSize / 2;
        for (int k = 0; k <= half; k++) _power[k] = re[k] * re[k] + im[k] * im[k];

        int edge = EstimateEdge(half, out float peakPower);
        UpdateCutoff(edge, half);
        if (peakPower < FullScalePower * 1e-8f) return false;           // тишина

        int w20 = ChooseCutoffBand();
        if (w20 != _netBand)
        {
            _netBand = w20;
            _sonyReady = false;
            if (w20 > 0) NetFor(w20)?.Reset();
            Array.Fill(_gainDb, float.NaN);
        }
        DebugCutoffBand = w20 > 0 ? w20 : SonyBandAnalyzer.Bands;
        if (w20 < 0 || !_sonyReady) return false;

        double bb = BandBins;
        int shift = (int)Math.Round(4 * bb / 4) * 4;                     // 4 полосы, кратно 4 бинам (фаза)
        int bandBins = shift / 4;                                        // ширина полосы-источника в бинах
        int c = (int)Math.Round(w20 * bb / 4) * 4;
        LastCutoffHz = c * (double)_sampleRate / FftSize;
        int source = c - shift;                                          // 4 полосы под срезом
        // выше Найквиста файла синтезировать нечего (у 44,1 кГц — 22,05 кГц)
        int limit = Math.Min(half, (int)(SourceSampleRate / 2.0 / _sampleRate * FftSize));

        // тональность источника: спектральная плоскостность (шум ≈ 0,5…0,6, тоны → 0)
        double logSum = 0, linSum = 0;
        for (int k = source; k < c; k++) { double pw = _power[k] + 1e-20; logSum += Math.Log(pw); linSum += pw; }
        int width = c - source;
        double flatness = Math.Exp(logSum / width) / (linSum / width);
        // у низких битрейтов источник «дырявый» (отдельные тоны) — шума больше, до 70 %
        float noiseShare = (float)Math.Clamp((0.5 - flatness) / 0.4, 0, 1) * 0.7f;
        float copyAmp = MathF.Sqrt(1 - noiseShare), noiseAmp = MathF.Sqrt(noiseShare);
        for (int s = 0; s < 4; s++)
        {
            double p = 0;
            for (int k = source + s * bandBins; k < source + (s + 1) * bandBins; k++) p += _power[k];
            _srcRms[s] = (float)Math.Sqrt(p / bandBins);
        }

        // Strength: 0,8 (по умолчанию) — как есть; 0 — эффект выключен
        float strengthDb = 20f * MathF.Log10(Math.Max(Strength, 1e-3f) / 0.8f);

        // ── усиление по полосам: предсказание − уровень источника; ограничение скорости ─
        Array.Fill(DebugTargetDb, float.NaN);
        for (int j = w20; j < SonyBandAnalyzer.Bands; j++)
        {
            int i = j - w20;
            int s = w20 - 4 + i % 4;
            // моделей с одной полосой нет (set1_7 предсказывает 2) — лишние полосы спадают по 3 дБ
            float predicted = i < _sonyPredCount ? _sonyPred[i] : _sonyPred[_sonyPredCount - 1] - 3f * (i - _sonyPredCount + 1);
            float target = predicted + OutputTrimDb + strengthDb;
            float gain = Math.Clamp(target - _sonyLevels[s], -60f, 12f);
            float previous = _gainDb[j];
            // как в прошивке: изменение за кадр ограничено
            _gainDb[j] = float.IsNaN(previous) ? gain : previous + Math.Clamp(gain - previous, -SlewDownDb, SlewUpDb);
            DebugTargetDb[j] = target;
            DebugResultDb[j] = _sonyLevels[s] + _gainDb[j];
            LastSynthesizedBandDb = DebugResultDb[j];
        }

        // усиление по бинам: линейно между центрами полос — без ступенек на границах
        for (int k = c; k < limit; k++)
        {
            double pos = k / bb - 0.5;
            int b0 = Math.Clamp((int)Math.Floor(pos), w20, SonyBandAnalyzer.Bands - 1);
            int b1 = Math.Min(b0 + 1, SonyBandAnalyzer.Bands - 1);
            float t = (float)Math.Clamp(pos - b0, 0, 1);
            float db = _gainDb[b0] + (_gainDb[b1] - _gainDb[b0]) * t;
            _binGain[k] = MathF.Pow(10f, db / 20f);
        }

        // ── копия вверх (сдвиг на 4·m полос = 128·m бинов, фаза согласована) + шум ──
        for (int k = c; k < limit; k++)
        {
            int from = k - shift * (1 + (k - c) / shift);
            if (from < source || from < 1) continue;
            float g = _binGain[k];
            float rms = _srcRms[Math.Min(3, (from - source) / bandBins)];
            float nr = re[from] * copyAmp, ni = im[from] * copyAmp;
            // «обратная фильтрация» как в SBR: отдельный сильный тон источника не переносится
            // вверх звенящей линией — бин не громче 4× RMS полосы (шум этого порога не достигает)
            float mag = MathF.Sqrt(nr * nr + ni * ni);
            float cap = 4f * rms * copyAmp;
            if (mag > cap) { float k2 = cap / mag; nr *= k2; ni *= k2; }
            if (noiseAmp > 0)
            {
                float ph = NextNoisePhase();
                nr += noiseAmp * rms * MathF.Cos(ph);
                ni += noiseAmp * rms * MathF.Sin(ph);
            }
            nr *= g; ni *= g;
            // где оригинал над срезом уже звучит (таблица кодека осторожна) — только недостающее
            float want = nr * nr + ni * ni;
            if (want <= _power[k]) continue;
            float w = 1f - MathF.Sqrt(_power[k] / want);
            nr *= w; ni *= w;
            re[k] += nr;
            im[k] += ni;
            int mirror = FftSize - k;
            re[mirror] = re[k];
            im[mirror] = -im[k];
        }
        return true;
    }

    /// <summary>Энергия выше частоты fromHz — по ней проверяем, что верх действительно появился.</summary>
    public static double HighBandEnergy(ReadOnlySpan<float> signal, int sampleRate, double fromHz, int fftSize = 2048)
    {
        int n = Math.Min(fftSize, signal.Length);
        if (n < 16) return 0;
        var re = new float[fftSize];
        var im = new float[fftSize];
        for (int i = 0; i < n; i++)
        {
            float w = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (n - 1));
            re[i] = signal[i] * w;
        }
        Fft.Complex(re, im, false);
        int from = (int)(fromHz / sampleRate * fftSize);
        double energy = 0;
        for (int k = Math.Max(1, from); k < fftSize / 2; k++) energy += re[k] * re[k] + im[k] * im[k];
        return energy;
    }

    public string Describe()
        => $"DSEE AI: моделей {_container.StandardModels.Count}+{(_container.HighResModel is null ? 0 : 1)}, " +
           $"свёрток {_network.ConvolutionCount}, полос {_network.BandCount}, предсказывает {PredictedBands}, " +
           $"режим {(UseHighRes ? "highres" : "stdres")}";
}
