using System;
using System.Collections.Generic;

namespace Walkman.Core.Sound.Dsee;

/// <summary>
/// Полоса среза DSEE по кодеку и битрейту — таблицы прошивки (`dsx_set_config` @0x1161f0,
/// пары {полоса, порог кбит/с} @0x162dec…0x162f0c, выбор по `DsxParam::ResolveCodecType` @0xf63a8).
///
/// Полоса считается в единицах Fs/32: полоса 11 при 44,1 кГц = 15,16 кГц. Всё выше синтезируется,
/// 8 полос ниже — вход сети. 16 = до Найквиста, синтезировать нечего (lossless).
/// Таблица осторожная: срез берётся ниже настоящего фильтра кодека, чтобы во вход сети не
/// попадала зона его спада.
/// </summary>
public static class DseeCodecTable
{
    // TrackConfig::CodecType 3 (MP3) → таблица 2, 6 (AAC) → таблица 3 (коды подтверждены картой DRX:
    // там 3 → MP3, 6 → AAC)
    private static readonly (int Band, int Kbps)[] Mp3 = { (13, 256), (12, 224), (11, 128), (10, 96), (9, 80), (8, 60) };
    private static readonly (int Band, int Kbps)[] Aac = { (14, 256), (13, 192), (11, 160), (11, 80), (8, 48) };

    /// <summary>
    /// Полоса среза (8…16) или −1, если кодек не из таблиц (тогда — только по измеренной границе).
    /// Битрейт ниже последнего порога прошивка считает «не к чему применять» → 16 (выключено).
    /// </summary>
    public static int CutoffBand(string? codec, int bitRateBps)
    {
        string c = (codec ?? "").Trim().ToLowerInvariant();
        if (c.Length == 0) return -1;
        if (IsLossless(c)) return 16;
        (int Band, int Kbps)[]? table = c switch
        {
            "mp3" or "mp3float" or "mp2" or "mp3adu" => Mp3,
            "aac" or "aac_latm" or "aac_fixed" or "he-aac" => Aac,
            _ => null
        };
        if (table is null) return -1;
        int kbps = bitRateBps / 1000;
        if (kbps <= 0) return -1;
        foreach (var (band, threshold) in table)
            if (kbps >= threshold) return band;
        return 16;
    }

    public static bool IsLossless(string codec)
    {
        string c = codec.ToLowerInvariant();
        return c.StartsWith("pcm") || c.StartsWith("dsd") || c is "flac" or "alac" or "ape" or "wavpack"
            or "tta" or "wmalossless" or "mlp" or "truehd" or "tak";
    }

    /// <summary>Частота среза (Гц) для полосы при частоте файла; +∞ — синтезировать нечего.</summary>
    public static double CutoffHz(int band, int sampleRate)
        => band >= 16 ? double.PositiveInfinity : band * sampleRate / 32.0;
}

/// <summary>
/// Банк анализа Sony: `dsx_v2_lpf_to_bpf` @0x118fec + `dsx_v2_4band_filtering` @0x12d9cc.
/// 16 полос шириной Fs/32 (центр (2m+1)·Fs/64), каждая — 41-точечный симметричный КИХ:
/// h_m[n] = 2·lpf[n]·cos(2π(2m+1)/64·(n − 20)), прототип — 21 полуотвод из `.rodata` @0x162fa4.
/// Блок 128 отсчётов, выход каждый 8-й (16 на блок), уровень = 10·lg(Σy²/16), пол 1e-12.
/// </summary>
public sealed class SonyBandAnalyzer
{
    public const int Bands = 16;
    public const int BlockSize = 128;
    private const int Taps = 41;
    private const int History = 40;

    private static readonly float[] Prototype =
    {
        0.00095f, 0.0012f, 0.001901f, 0.002815f, 0.003962f, 0.005355f, 0.006997f, 0.008877f, 0.010976f,
        0.013261f, 0.015686f, 0.018195f, 0.020723f, 0.023197f, 0.025543f, 0.027685f, 0.029551f, 0.031077f,
        0.032208f, 0.032903f, 0.033138f
    };

    private readonly float[][] Filters;
    private readonly float[] _buf = new float[History + BlockSize];
    private int _fill = History;

    /// <summary>Уровни 16 полос последнего блока, дБ.</summary>
    public float[] LevelDb { get; } = new float[Bands];

    /// <param name="freqScale">Fs файла / Fs обработки: полосы — на сетке Fs/32 частоты файла
    /// (модели обучены на ней); 1 — обработка на частоте файла.</param>
    public SonyBandAnalyzer(double freqScale = 1.0)
    {
        Filters = BuildFilters(freqScale);
        Array.Fill(LevelDb, -120f);
    }

    private static float[][] BuildFilters(double r)
    {
        var f = new float[Bands][];
        for (int m = 0; m < Bands; m++)
        {
            f[m] = new float[Taps];
            for (int n = 0; n < Taps; n++)
            {
                float lpf = Prototype[n <= 20 ? n : Taps - 1 - n];
                f[m][n] = (float)(2 * lpf * Math.Cos(2 * Math.PI * (2 * m + 1) / 64.0 * r * (n - 20)));
            }
        }
        return f;
    }

    public void Reset()
    {
        Array.Clear(_buf);
        _fill = History;
        Array.Fill(LevelDb, -120f);
    }

    /// <summary>Добавить отсчёт; true — блок готов, <see cref="LevelDb"/> обновлены.</summary>
    public bool Push(float sample)
    {
        _buf[_fill++] = sample;
        if (_fill < _buf.Length) return false;

        for (int m = 0; m < Bands; m++)
        {
            float[] h = Filters[m];
            double sum = 0;
            for (int i = 0; i < 16; i++)
            {
                int start = 8 * i;           // выход в позиции start + 20 (центр КИХ)
                float y = 0;
                for (int n = 0; n < Taps; n++) y += h[n] * _buf[start + n];
                sum += y * y;
            }
            LevelDb[m] = (float)(10 * Math.Log10(Math.Max(0.0625 * sum, 1e-12)));
        }
        Array.Copy(_buf, BlockSize, _buf, 0, History);
        _fill = History;
        return true;
    }
}

/// <summary>
/// Сеть DSEE AI в потоке, как её исполняет libnn (`SequentialModel`):
///   Delta (v = 0): 8 уровней → [x, Δx, Δ²x] = 24 (история 2 кадра, `DeltaLayer::process` @0x130df4);
///   стандартизация (x − mean)/σ;
///   12 свёрток ядра 3 по времени — каждая задерживает на 1 кадр, CReLU между ними;
///   ResDelay(12): вход, задержанный на те же 12 кадров;
///   LinearRegression: y[o] = свёртка[o] + bias[o] + Σ_a W[o][a]·вход₁₂[a].
/// Выход — уровни полос над срезом в тех же единицах, что вход (дБ банка анализа).
/// Проверено на парах FLAC/MP3 128: ошибка уровня верха ±1…3 дБ.
/// </summary>
public sealed class DseeStreamNet
{
    private readonly DseeNetwork _net;
    private readonly List<ConvLayer> _convs = new();
    private readonly float[][] _hist1, _hist2;           // вход каждой свёртки: t−1 и t−2
    private readonly float[] _deltaPrev1 = new float[8], _deltaPrev2 = new float[8];
    private readonly float[][] _resDelay;
    private int _resPos;
    private readonly float[] _x = new float[24];
    private float[] _work = new float[24];
    private float[] _next = new float[24];
    private long _frames;

    public int Outputs { get; }
    public int Delay => _convs.Count;
    public bool Ready => _frames > Delay;
    public float[] Output { get; }

    public DseeStreamNet(DseeNetwork net)
    {
        _net = net;
        foreach (var l in net.Layers) if (l is ConvLayer c) _convs.Add(c);
        if (_convs.Count == 0 || net.Standardizing is null || net.Regression is null)
            throw new InvalidOperationException("модель без свёрток/стандартизации/регрессии");
        _hist1 = new float[_convs.Count][];
        _hist2 = new float[_convs.Count][];
        for (int i = 0; i < _convs.Count; i++)
        {
            _hist1[i] = new float[_convs[i].InChannels];
            _hist2[i] = new float[_convs[i].InChannels];
        }
        _resDelay = new float[_convs.Count + 1][];
        for (int i = 0; i < _resDelay.Length; i++) _resDelay[i] = new float[24];
        Outputs = net.Regression.Inputs;
        Output = new float[Outputs];
        int max = 24;
        foreach (var c in _convs) max = Math.Max(max, Math.Max(c.InChannels, 2 * c.OutChannels));
        _work = new float[max];
        _next = new float[max];
    }

    public void Reset()
    {
        foreach (var h in _hist1) Array.Clear(h);
        foreach (var h in _hist2) Array.Clear(h);
        foreach (var r in _resDelay) Array.Clear(r);
        Array.Clear(_deltaPrev1);
        Array.Clear(_deltaPrev2);
        _resPos = 0;
        _frames = 0;
    }

    /// <summary>Один кадр (128 отсчётов): 8 уровней под срезом → <see cref="Output"/> (с задержкой <see cref="Delay"/>).</summary>
    public void Step(ReadOnlySpan<float> bands8)
    {
        var std = _net.Standardizing!;
        for (int c = 0; c < 8; c++)
        {
            float x = bands8[c];
            float d1 = x - _deltaPrev1[c];
            float d1Prev = _deltaPrev1[c] - _deltaPrev2[c];
            _x[c] = x;
            _x[8 + c] = d1;
            _x[16 + c] = d1 - d1Prev;
            _deltaPrev2[c] = _deltaPrev1[c];
            _deltaPrev1[c] = x;
        }
        for (int i = 0; i < 24; i++)
        {
            float s = std.Scale[i];
            _work[i] = (_x[i] - std.Mean[i]) / (s == 0 ? 1f : s);
        }
        // вход для ResDelay: кольцо на Delay+1 кадров
        Array.Copy(_work, _resDelay[_resPos], 24);
        _resPos = (_resPos + 1) % _resDelay.Length;
        float[] delayed = _resDelay[_resPos];               // самый старый = вход 12 кадров назад

        int channels = 24;
        for (int li = 0; li < _convs.Count; li++)
        {
            var conv = _convs[li];
            float[] h1 = _hist1[li], h2 = _hist2[li];
            int cin = conv.InChannels;
            // выход в момент t−1 по входам t−2, t−1, t (свёртка «same», сдвинутая на кадр)
            for (int o = 0; o < conv.OutChannels; o++)
            {
                float acc = 0;
                for (int c = 0; c < cin; c++)
                    acc += conv[o, 0, c] * h2[c] + conv[o, 1, c] * h1[c] + conv[o, 2, c] * _work[c];
                _next[o] = (o < conv.Bias.Length ? conv.Bias[o] : 0f) + conv.DequantScale * acc;
            }
            Array.Copy(h1, h2, cin);
            Array.Copy(_work, h1, cin);
            channels = conv.OutChannels;
            if (li < _convs.Count - 1)
            {
                for (int o = 0; o < channels; o++)
                {
                    float v = _next[o];
                    _work[o] = v > 0 ? v : 0f;
                    _work[channels + o] = v < 0 ? -v : 0f;
                }
                channels *= 2;
            }
            else Array.Copy(_next, _work, channels);
        }

        var lr = _net.Regression!;
        int inCount = lr.Outputs;                           // 24
        for (int o = 0; o < Outputs; o++)
        {
            float y = (o < channels ? _work[o] : 0f) + (o < lr.Bias.Length ? lr.Bias[o] : 0f);
            int wBase = o * inCount;
            for (int a = 0; a < inCount && a < 24; a++)
            {
                int idx = wBase + a;
                if (idx < lr.Weights.Length) y += lr.Weights[idx] * delayed[a];
            }
            Output[o] = y;
        }
        _frames++;
    }
}
