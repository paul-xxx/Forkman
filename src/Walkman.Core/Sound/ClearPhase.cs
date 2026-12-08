using System;
using System.Collections.Generic;
using Walkman.Core.Sound.Dsee;

namespace Walkman.Core.Sound;

/// <summary>
/// Один расшифрованный файл `vendor/etc/ClearPhase_HP_NW5x0N_&lt;fs&gt;.lps`
/// (разбор — `_out/dsee/clearphase.md`, парсер прошивки `clearphase_update_coef` @0xa2058 в
/// `libspmedia_walkman.so`).
/// </summary>
public sealed class ClearPhaseLps
{
    public int SampleRate { get; init; }
    public int SizeClass { get; init; }
    /// <summary>Тело: спектр КИХ в упаковке CCS, int16 Q12 (4096 = 1.0), 512 комплексных бинов на партицию.</summary>
    public short[] Body { get; init; } = Array.Empty<short>();
    public bool ChecksumOk { get; init; }

    /// <summary>
    /// Магия `LPSP`, заголовок 16 байт, тело `u32[h6]` + хвост 37 слов, XOR-гамма LCG:
    /// state = 0x36597104 + seed; ks = state + (state >> 24); state = state·0x80849 + 0x2A3B5.
    /// Контроль: 8-битная сумма расшифрованных байт = seed (байт 0x0d).
    /// </summary>
    public static ClearPhaseLps Parse(ReadOnlySpan<byte> data, int sampleRate)
    {
        if (data.Length < 16 || data[0] != 'L' || data[1] != 'P' || data[2] != 'S' || data[3] != 'P')
            throw new FormatException("не .lps (нет магии LPSP)");
        int sizeClass = BitConverter.ToUInt16(data.Slice(4, 2));
        int words = BitConverter.ToUInt16(data.Slice(6, 2));
        byte seed = data[0x0d];
        int total = words + 37;
        if (data.Length < 16 + 4 * total) throw new FormatException(".lps короче заявленного");

        uint state = unchecked(0x36597104u + seed);
        var plain = new uint[total];
        int sum = 0;
        for (int i = 0; i < total; i++)
        {
            uint w = BitConverter.ToUInt32(data.Slice(16 + 4 * i, 4));
            uint ks = unchecked(state + (state >> 24));
            state = unchecked(state * 0x00080849u + 0x0002A3B5u);
            uint p = w ^ ks;
            plain[i] = p;
            sum += (int)(p & 0xFF) + (int)((p >> 8) & 0xFF) + (int)((p >> 16) & 0xFF) + (int)(p >> 24);
        }
        var body = new short[words * 2];
        for (int i = 0; i < words; i++)
        {
            body[2 * i] = unchecked((short)(plain[i] & 0xFFFF));
            body[2 * i + 1] = unchecked((short)(plain[i] >> 16));
        }
        return new ClearPhaseLps { SampleRate = sampleRate, SizeClass = sizeClass, Body = body, ChecksumOk = (sum & 0xFF) == seed };
    }

    /// <summary>
    /// Импульсная характеристика партиции 0: H[0] = int16[0], H[N/2] = int16[1],
    /// бин k = (Re = int16[2k+1], Im = int16[2k]) — порядок (Im, Re), как пишет `clearphase_convolve`.
    /// Длина 1024 (512 комплексных бинов).
    /// </summary>
    public float[] ImpulseResponse()
    {
        const int n = 1024;
        var re = new float[n];
        var im = new float[n];
        re[0] = Body[0] / 4096f;
        re[n / 2] = Body[1] / 4096f;
        for (int k = 1; k < n / 2; k++)
        {
            float r = Body[2 * k + 1] / 4096f, i = Body[2 * k] / 4096f;
            re[k] = r; im[k] = i;
            re[n - k] = r; im[n - k] = -i;
        }
        Fft.Complex(re, im, inverse: true);
        return re;
    }
}

/// <summary>
/// ClearPhase — коррекция АЧХ и фазы под комплектные наушники IER-NW500N / NW510N
/// (`ro.effect.clear_phase.enabled`, на устройстве — сервисный переключатель без экрана).
/// Коэффициенты — из `.lps` прошивки для частоты тракта. В прошивке это партиционная
/// FFT-свёртка; здесь та же характеристика как КИХ: у ИХ ~15 % энергии в «отрицательном
/// времени» (конец буфера, ГВЗ до −7 отсчётов), поэтому она сдвигается на
/// <see cref="Delay"/> отсчётов и обрезается до <see cref="Taps"/> отводов (ошибка АЧХ &lt; 0,1 дБ).
/// </summary>
public sealed class ClearPhaseFilter
{
    public const int Taps = 256;
    public const int Delay = 64;

    private readonly Dictionary<int, ClearPhaseLps> _files = new();
    private float[] _h = Array.Empty<float>();
    private float[] _histL = new float[2 * Taps], _histR = new float[2 * Taps];
    private int _pos;
    private double _sampleRate = 48_000;

    public bool Enabled { get; private set; }
    public bool Loaded => _h.Length > 0;
    public int LoadedFiles => _files.Count;
    /// <summary>Частота файла, по которому собран текущий фильтр (0 — нет данных).</summary>
    public int ActiveFileRate { get; private set; }
    public IReadOnlyList<float> Coefficients => _h;

    public static readonly int[] FileRates = { 44100, 48000, 88200, 96000, 176400, 192000 };

    public void AddFile(ReadOnlySpan<byte> data, int sampleRate)
    {
        var lps = ClearPhaseLps.Parse(data, sampleRate);
        if (!lps.ChecksumOk) throw new FormatException($"ClearPhase {sampleRate}: контрольная сумма не сошлась");
        _files[sampleRate] = lps;
        Rebuild();
    }

    public void Configure(double sampleRate)
    {
        _sampleRate = sampleRate;
        Rebuild();
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled == Enabled) return;
        Enabled = enabled;
        Reset();
    }

    public void Reset()
    {
        Array.Clear(_histL);
        Array.Clear(_histR);
        _pos = 0;
    }

    private void Rebuild()
    {
        if (_files.Count == 0) { _h = Array.Empty<float>(); ActiveFileRate = 0; return; }
        // файл ровно для частоты тракта; иначе ближайший (характеристика задана на нормированной оси)
        int best = -1;
        foreach (int fs in _files.Keys)
            if (best < 0 || Math.Abs(fs - _sampleRate) < Math.Abs(best - _sampleRate)) best = fs;
        ActiveFileRate = best;
        float[] ir = _files[best].ImpulseResponse();
        var h = new float[Taps];
        for (int n = 0; n < Taps; n++)
        {
            float v = ir[(n - Delay + ir.Length) % ir.Length];
            // мягкий край хвоста: последние 32 отвода
            if (n >= Taps - 32) v *= 0.5f + 0.5f * MathF.Cos(MathF.PI * (n - (Taps - 32)) / 32f);
            h[n] = v;
        }
        _h = h;
        Reset();
    }

    /// <summary>АЧХ фильтра на частоте f, дБ (0, если выключен или нет данных).</summary>
    public double ResponseDb(double f)
    {
        if (!Enabled || _h.Length == 0) return 0;
        return ResponseDbRaw(f);
    }

    /// <summary>АЧХ независимо от переключателя — для графика на экране.</summary>
    public double ResponseDbRaw(double f)
    {
        if (_h.Length == 0) return 0;
        double w = 2 * Math.PI * f / _sampleRate, re = 0, im = 0;
        for (int n = 0; n < _h.Length; n++) { re += _h[n] * Math.Cos(w * n); im -= _h[n] * Math.Sin(w * n); }
        return 10 * Math.Log10(re * re + im * im + 1e-30);
    }

    public void Process(ref float left, ref float right)
    {
        if (!Enabled || _h.Length == 0) return;
        // двойной кольцевой буфер: окно последних Taps отсчётов всегда непрерывно
        _histL[_pos] = _histL[_pos + Taps] = left;
        _histR[_pos] = _histR[_pos + Taps] = right;
        float l = 0, r = 0;
        int start = _pos + Taps;            // самый свежий отсчёт
        var h = _h;
        for (int n = 0; n < h.Length; n++)
        {
            l += h[n] * _histL[start - n];
            r += h[n] * _histR[start - n];
        }
        _pos = (_pos + 1) % Taps;
        left = l;
        right = r;
    }
}
