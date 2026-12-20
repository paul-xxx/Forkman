using System;
using System.Collections.Generic;
using System.IO;
using Hoditman.Core.Sound.Hfx;

namespace Hoditman.Core.Sound;

/// <summary>Окружение RXT (Virtual Phones Technology). Номера — как в `rxt_set` Sony.</summary>
public enum RxtMode
{
    Off = 4,
    Studio = 0,
    Club = 1,
    Hall = 3
}

/// <summary>
/// Отклики RXT, снятые с кода Sony (`libspmedia.so` из add-on sony-equializer, `rxt_proc` @0x1b839c)
/// в эмуляторе ARM64: `_work/rxt/emu.py`, `measure*.py`, выгрузка `export.py` → `_out/rxt/rxt_rooms.bin`.
///
/// Формат: 'RXTI', u32 версия, u32 записей; запись: i32 fs, i32 режим, i32 входов, i32 длина,
/// float32[входов][2][длина]. Режимы 0/1 (Студия/Клуб) — сквозной 2×2: обработка Sony там линейна
/// (ошибка модели −48…−52 дБ). Режим 3 (Зал) — 6×2 после апмикса (L, R, SL, SR, C, LFE);
/// −3 — линеаризация Зала (апмикс в покое) только для графика и запаса по уровню.
/// </summary>
public sealed class RxtData
{
    public sealed record Entry(int SampleRate, int Mode, int Inputs, int Length, float[] Data)
    {
        public ReadOnlySpan<float> Ir(int input, int ear) => Data.AsSpan((input * 2 + ear) * Length, Length);
    }

    private readonly Dictionary<(int, int), Entry> _entries = new();

    public static RxtData Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12 || !bytes[..4].SequenceEqual("RXTI"u8))
            throw new FormatException("не rxt_rooms.bin (нет магии RXTI)");
        int count = BitConverter.ToInt32(bytes.Slice(8, 4));
        int pos = 12;
        var d = new RxtData();
        for (int e = 0; e < count; e++)
        {
            int fs = BitConverter.ToInt32(bytes.Slice(pos, 4));
            int mode = BitConverter.ToInt32(bytes.Slice(pos + 4, 4));
            int inputs = BitConverter.ToInt32(bytes.Slice(pos + 8, 4));
            int len = BitConverter.ToInt32(bytes.Slice(pos + 12, 4));
            pos += 16;
            var data = new float[inputs * 2 * len];
            for (int i = 0; i < data.Length; i++) data[i] = BitConverter.ToSingle(bytes.Slice(pos + 4 * i, 4));
            pos += 4 * data.Length;
            d._entries[(fs, mode)] = new Entry(fs, mode, inputs, len, data);
        }
        return d;
    }

    public Entry? Get(int sampleRate, int mode) => _entries.TryGetValue((sampleRate, mode), out var e) ? e : null;
    public int Count => _entries.Count;
}

/// <summary>
/// RXT — Room eXTension, расширение комнаты: Студия / Клуб / Концертный зал — виртуальные колонки в комнате для наушников.
///
/// Студия и Клуб — свёртка 2×2 с откликами из кода Sony. Зал — сначала активный апмикс
/// `rxt_upmix` (стерео → L, R, SL, SR, C, LFE; см. <see cref="RxtUpmix"/>), затем свёртка 6×2.
/// Свёртка — равномерно-партиционная FFT (блок 512, как `rxt_main`: БПФ 1024, кольцо партиций),
/// задержка тракта 512 отсчётов. Отклики заданы для 44,1/48 кГц; на других частотах они
/// пересчитываются (полосно-ограниченная интерполяция), коэффициенты апмикса — билинейным
/// переносом аналоговых прототипов.
/// </summary>
public sealed class RxtProcessor
{
    public const int Block = 512;
    private const int FftSize = 2 * Block;

    private RxtData? _data;
    private double _sampleRate = 48_000;
    private RxtMode _mode = RxtMode.Off;

    // свёртка
    private int _inputs, _parts;
    private float[][][][] _hRe = Array.Empty<float[][][]>(), _hIm = Array.Empty<float[][][]>();   // [in][ear][part][bin]
    private float[][][] _xRe = Array.Empty<float[][]>(), _xIm = Array.Empty<float[][]>();          // [in][ring][bin]
    private float[][] _prev = Array.Empty<float[]>();                                                // [in][Block] прошлый блок
    private int _ring;
    private RxtUpmix? _upmix;

    // поблочная обёртка поотсчётного интерфейса
    private readonly float[] _inL = new float[Block], _inR = new float[Block];
    private readonly float[] _outL = new float[Block], _outR = new float[Block];
    private int _pos;

    // АЧХ для графика и запаса: линейная 2×2 на текущей частоте
    private RxtData.Entry? _response;
    private double _responseRate;

    public RxtMode Mode => _mode;
    public bool Enabled => _mode != RxtMode.Off && _parts > 0;
    public bool Loaded => _data is not null && _data.Count > 0;
    public int LatencySamples => Enabled ? Block : 0;

    public void Load(ReadOnlySpan<byte> rxtIrBin)
    {
        _data = RxtData.Parse(rxtIrBin);
        Rebuild();
    }

    public void Configure(double sampleRate)
    {
        if (Math.Abs(sampleRate - _sampleRate) < 0.5 && _parts > 0) return;
        _sampleRate = sampleRate;
        Rebuild();
    }

    public void SetMode(RxtMode mode)
    {
        if (mode == _mode) return;
        _mode = mode;
        Rebuild();
    }

    public static int BaseRate(double sampleRate)
        => Math.Abs(sampleRate / 44_100 - Math.Round(sampleRate / 44_100)) < 1e-6 ? 44_100 : 48_000;

    private void Rebuild()
    {
        _parts = 0;
        _upmix = null;
        _response = null;
        if (_data is null || _mode == RxtMode.Off) { ClearBuffers(); return; }
        int baseRate = BaseRate(_sampleRate);
        var e = _data.Get(baseRate, (int)_mode);
        if (e is null) { ClearBuffers(); return; }
        double ratio = _sampleRate / baseRate;
        _inputs = e.Inputs;
        int len = e.Length;
        var irs = new float[_inputs][][];
        for (int i = 0; i < _inputs; i++)
        {
            irs[i] = new float[2][];
            for (int ear = 0; ear < 2; ear++)
                irs[i][ear] = Math.Abs(ratio - 1) < 1e-9 ? e.Ir(i, ear).ToArray() : Resample(e.Ir(i, ear), ratio);
        }
        len = irs[0][0].Length;
        _parts = (len + Block - 1) / Block;
        _hRe = new float[_inputs][][][];
        _hIm = new float[_inputs][][][];
        var re = new float[FftSize];
        var im = new float[FftSize];
        for (int i = 0; i < _inputs; i++)
        {
            _hRe[i] = new float[2][][];
            _hIm[i] = new float[2][][];
            for (int ear = 0; ear < 2; ear++)
            {
                _hRe[i][ear] = new float[_parts][];
                _hIm[i][ear] = new float[_parts][];
                for (int p = 0; p < _parts; p++)
                {
                    Array.Clear(re); Array.Clear(im);
                    int n0 = p * Block, n = Math.Min(Block, len - n0);
                    for (int k = 0; k < n; k++) re[k] = irs[i][ear][n0 + k];
                    Fft.Complex(re, im, inverse: false);
                    _hRe[i][ear][p] = re[..(Block + 1)];
                    _hIm[i][ear][p] = im[..(Block + 1)];
                }
            }
        }
        _xRe = new float[_inputs][][];
        _xIm = new float[_inputs][][];
        _prev = new float[_inputs][];
        for (int i = 0; i < _inputs; i++)
        {
            _xRe[i] = new float[_parts][];
            _xIm[i] = new float[_parts][];
            for (int p = 0; p < _parts; p++) { _xRe[i][p] = new float[Block + 1]; _xIm[i][p] = new float[Block + 1]; }
            _prev[i] = new float[Block];
        }
        _ring = 0;
        if (_mode == RxtMode.Hall) _upmix = new RxtUpmix(_sampleRate);
        ClearBuffers();
    }

    private void ClearBuffers()
    {
        Array.Clear(_inL); Array.Clear(_inR); Array.Clear(_outL); Array.Clear(_outR);
        _pos = 0;
    }

    public void Reset()
    {
        foreach (var a in _xRe) foreach (var b in a) Array.Clear(b);
        foreach (var a in _xIm) foreach (var b in a) Array.Clear(b);
        foreach (var a in _prev) Array.Clear(a);
        _upmix?.Reset();
        ClearBuffers();
    }

    /// <summary>Полосно-ограниченная интерполяция отклика на частоту base·ratio (АЧХ сохраняется, выше base/2 — ноль).</summary>
    internal static float[] Resample(ReadOnlySpan<float> h, double ratio)
    {
        // h₁[m] = (1/ratio)·Σ h₀[n]·fc·sinc(fc·(m/ratio − n))·окно, fc = min(1, ratio):
        // АЧХ дискретного фильтра сохраняется (на понижении — с подавлением выше новой Найквиста)
        const int half = 32;
        double fc = Math.Min(1, ratio);
        double support = half / fc;
        int len = (int)Math.Ceiling(h.Length * ratio);
        var res = new float[len];
        for (int m = 0; m < len; m++)
        {
            double t = m / ratio, acc = 0;
            int n0 = Math.Max(0, (int)Math.Floor(t - support)), n1 = Math.Min(h.Length - 1, (int)Math.Ceiling(t + support));
            for (int n = n0; n <= n1; n++)
            {
                double d = t - n;
                double x = Math.PI * fc * d;
                double sinc = Math.Abs(x) < 1e-12 ? 1 : Math.Sin(x) / x;
                double w = 0.5 + 0.5 * Math.Cos(Math.PI * d / support);   // Ханн по ±support
                acc += h[n] * fc * sinc * w;
            }
            res[m] = (float)(acc / ratio);
        }
        return res;
    }

    public void Process(ref float left, ref float right)
    {
        if (!Enabled) return;
        _inL[_pos] = left;
        _inR[_pos] = right;
        left = _outL[_pos];
        right = _outR[_pos];
        if (++_pos == Block)
        {
            _pos = 0;
            ProcessBlock();
        }
    }

    private readonly float[] _accRe = new float[Block + 1], _accIm = new float[Block + 1];
    private readonly float[] _re = new float[FftSize], _im = new float[FftSize];
    private float[][] _chan = Array.Empty<float[]>();

    private void ProcessBlock()
    {
        if (_chan.Length != _inputs)
        {
            _chan = new float[_inputs][];
            for (int i = 0; i < _inputs; i++) _chan[i] = new float[Block];
        }
        if (_upmix is not null) _upmix.Process(_inL, _inR, _chan);
        else { _inL.CopyTo(_chan[0], 0); _inR.CopyTo(_chan[1], 0); }

        _ring = (_ring + 1) % _parts;
        for (int i = 0; i < _inputs; i++)
        {
            // overlap-save: [прошлый блок | текущий]
            Array.Copy(_prev[i], 0, _re, 0, Block);
            Array.Copy(_chan[i], 0, _re, Block, Block);
            Array.Clear(_im);
            Array.Copy(_chan[i], _prev[i], Block);
            Fft.Complex(_re, _im, inverse: false);
            Array.Copy(_re, _xRe[i][_ring], Block + 1);
            Array.Copy(_im, _xIm[i][_ring], Block + 1);
        }
        for (int ear = 0; ear < 2; ear++)
        {
            Array.Clear(_accRe); Array.Clear(_accIm);
            for (int i = 0; i < _inputs; i++)
                for (int p = 0; p < _parts; p++)
                {
                    int slot = (_ring - p + _parts) % _parts;
                    float[] xr = _xRe[i][slot], xi = _xIm[i][slot], hr = _hRe[i][ear][p], hi = _hIm[i][ear][p];
                    for (int k = 0; k <= Block; k++)
                    {
                        _accRe[k] += xr[k] * hr[k] - xi[k] * hi[k];
                        _accIm[k] += xr[k] * hi[k] + xi[k] * hr[k];
                    }
                }
            for (int k = 0; k <= Block; k++) { _re[k] = _accRe[k]; _im[k] = _accIm[k]; }
            for (int k = 1; k < Block; k++) { _re[FftSize - k] = _accRe[k]; _im[FftSize - k] = -_accIm[k]; }
            Fft.Complex(_re, _im, inverse: true);
            var dst = ear == 0 ? _outL : _outR;
            Array.Copy(_re, Block, dst, 0, Block);
        }
    }

    /// <summary>АЧХ при одинаковом сигнале в обоих каналах (наибольшая из двух ушей), дБ; 0 — выключено.</summary>
    public double ResponseDb(double f) => Enabled ? ResponseDbRaw(f) : 0;

    public double ResponseDbRaw(double f) => ResponseDbFor(_mode, f);

    public double ResponseDbFor(RxtMode mode, double f)
    {
        if (_data is null || mode == RxtMode.Off) return 0;
        int baseRate = BaseRate(_sampleRate);
        var e = _data.Get(baseRate, mode == RxtMode.Hall ? -3 : (int)mode);
        if (e is null) return 0;
        if (f >= baseRate / 2.0) return 0;
        double w = 2 * Math.PI * f / baseRate, best = -200;
        for (int ear = 0; ear < 2; ear++)
        {
            double re = 0, im = 0;
            for (int i = 0; i < 2; i++)
            {
                var h = e.Ir(i, ear);
                for (int n = 0; n < h.Length; n++) { re += h[n] * Math.Cos(w * n); im -= h[n] * Math.Sin(w * n); }
            }
            // одинаковый сигнал в оба входа: H = H_L→ear + H_R→ear
            best = Math.Max(best, 10 * Math.Log10((re * re + im * im) + 1e-30));
        }
        return best;
    }
}

/// <summary>
/// `rxt_upmix` Sony (@0x1b99f0, `rxt_upmix_main` @0x1ba3dc, `_before` @0x1b9de8, `_after` @0x1b9fec):
/// активный матричный декодер стерео → L, R, SL, SR, C, LFE. Блок 8 кадров:
///   before — усиления тылов и фронта по сглаженному направлению;
///   main   — матрица (Lo, C, Ro, S), огибающие (после ФВЧ+полосового), тылы через полку и
///            задержку 10 мс ×2,5, LFE = ФНЧ(0,15·(L+R));
///   after  — направление lr/cs по огибающим, две скорости сглаживания, матрица
///            M0 + lr·M1|M2 + cs·M3|M4.
/// Сверено с кодом Sony в эмуляторе: −70…−130 дБ на всех каналах (`_work/rxt/test_upmix.py`).
/// Вход — как в `rxt_main`: сигнал уже поделён на 2 (`rxt_er_main`).
/// </summary>
public sealed class RxtUpmix
{
    private static readonly double[][] M =
    {
        new[] { 0.70710677, 0.0, 0.5, 0.5, 0.0, 0.70710677, 0.70710677, -0.70710677 },
        new[] { 0.29289323, 0.0, -0.5, 0.0, 0.0, 0.0, -0.70710677, 0.20710678 },
        new[] { 0.0, 0.0, 0.0, 0.5, 0.0, -0.29289323, 0.20710678, -0.70710677 },
        new[] { -0.35355338, -0.35355338, 0.20710678, 0.20710678, -0.35355338, -0.35355338, -0.20710678, 0.20710678 },
        new[] { 0.35355338, -0.35355338, 0.0, 0.0, -0.35355338, 0.35355338, 0.0, 0.0 },
    };

    private sealed record Table(int Fs, int Delay, double[] Hp, double[] Bp, double[] Lfe, double[] Env, double[] Slow, double[] Fast);

    private static readonly Table T44 = new(44_100, 440,
        new[] { -1.959707, 0.9605029, 0.9800525, -1.960105, 0.9800525 },
        new[] { -1.4594531, 0.47500953, 0.26249525, 0.0, -0.26249525 },
        new[] { -1.9838811, 0.98400998, 3.2219999e-05, 6.4439999e-05, 3.2219999e-05 },
        new[] { 7.5300848e-03, 9.9246991e-01 }, new[] { 1.2956699e-04, 9.9987042e-01 }, new[] { 0.015003467, 0.98499656 });

    private static readonly Table T48 = new(48_000, 480,
        new[] { -1.96298, 0.96365297, 0.9816583, -1.9633166, 0.9816583 },
        new[] { -1.4961691, 0.5095255, 0.24523728, 0.0, -0.24523728 },
        new[] { -1.9851905, 0.98529947, 2.7210001e-05, 5.4429998e-05, 2.7210001e-05 },
        new[] { 6.9203880e-03, 9.9307960e-01 }, new[] { 1.1904100e-04, 9.9988097e-01 }, new[] { 0.013792883, 0.9862071 });

    private const double Eps = 0.0003976351290475577;

    private readonly double[] _hp, _bp, _lfe, _sh, _env, _slow, _fast;
    private readonly int _delay;

    private readonly double[] _mat = new double[8];
    private readonly double[] _e = new double[7];
    private readonly double[] _g = new double[5];
    private double _fLr, _fCs, _fA, _fB, _fC, _sLr, _sCs, _sA, _sB, _sC;
    private readonly double[][] _bq = { new double[4], new double[4], new double[4], new double[4] };
    private readonly double[][] _shs = { new double[4], new double[4] };
    private readonly double[] _lfes = new double[4];
    private readonly double[][] _ring;
    private readonly int[] _ri = new int[2];

    public RxtUpmix(double sampleRate)
    {
        var t = RxtProcessor.BaseRate(sampleRate) == 44_100 ? T44 : T48;
        double r = sampleRate / t.Fs;
        _hp = Rebilinear(t.Hp, t.Fs, sampleRate);
        _bp = Rebilinear(t.Bp, t.Fs, sampleRate);
        _lfe = Rebilinear(t.Lfe, t.Fs, sampleRate);
        _env = OnePole(t.Env, r);
        _slow = OnePole(t.Slow, r);
        _fast = OnePole(t.Fast, r);
        _delay = Math.Max(1, (int)Math.Round(t.Delay * r));
        _ring = new[] { new double[_delay], new double[_delay] };
        // полка тылов: `rxt_upmix_main_set` @0x1ba318, K = tan(314.159/fs)
        double k = Math.Tan(314.15927 / sampleRate);
        double d = Math.Pow(1 + 1.3335215 * k, 2);
        _sh = new[] { -2 * (1 - 1.7782794 * k * k) / d, Math.Pow(1 - 1.3335215 * k, 2) / d,
                      Math.Pow(1 + k, 2) / d, 2 * (k * k - 1) / d, Math.Pow(1 - k, 2) / d };
        Reset();
    }

    /// <summary>Однополюсное сглаживание (a, b = 1 − a) на другой частоте: b' = b^(1/r).</summary>
    private static double[] OnePole(double[] ab, double r)
    {
        if (Math.Abs(r - 1) < 1e-9) return ab;
        double b = Math.Pow(ab[1], 1 / r);
        return new[] { ab[0] / (1 - ab[1]) * (1 - b), b };
    }

    /// <summary>
    /// Биквад в форме Sony [a1, a2, b0, b1, b2] с fs0 на fs: обратная билинейная → аналоговый
    /// прототип → билинейная на новой частоте (без предыскажения: фильтры низкочастотные).
    /// </summary>
    internal static double[] Rebilinear(double[] c, double fs0, double fs)
    {
        if (Math.Abs(fs - fs0) < 0.5) return c;
        double a1 = c[0], a2 = c[1], b0 = c[2], b1 = c[3], b2 = c[4];
        double r = fs0 / fs;      // u = s/(2·fs0) = r·u'
        double n0 = b0 + b1 + b2, n1 = 2 * (b0 - b2) * r, n2 = (b0 - b1 + b2) * r * r;
        double d0 = 1 + a1 + a2, d1 = 2 * (1 - a2) * r, d2 = (1 - a1 + a2) * r * r;
        // P(u') → z: [p0+p1+p2, 2(p0−p2), p0−p1+p2]
        double B0 = n0 + n1 + n2, B1 = 2 * (n0 - n2), B2 = n0 - n1 + n2;
        double A0 = d0 + d1 + d2, A1 = 2 * (d0 - d2), A2 = d0 - d1 + d2;
        return new[] { A1 / A0, A2 / A0, B0 / A0, B1 / A0, B2 / A0 };
    }

    public void Reset()
    {
        Array.Copy(M[0], _mat, 8);
        Array.Clear(_e); Array.Clear(_g);
        _fLr = _fCs = _fA = _fB = _fC = _sLr = _sCs = _sA = _sB = _sC = 0;
        foreach (var s in _bq) Array.Clear(s);
        foreach (var s in _shs) Array.Clear(s);
        Array.Clear(_lfes);
        foreach (var s in _ring) Array.Clear(s);
        _ri[0] = _ri[1] = 0;
    }

    private static double Bq(double[] c, double[] s, double x)
    {
        double y = c[2] * x - c[0] * s[0] - c[1] * s[1] + c[3] * s[2] + c[4] * s[3];
        s[1] = s[0]; s[0] = y; s[3] = s[2]; s[2] = x;
        return y;
    }

    private static double Ratio(double a, double b) => a >= b ? 1 - b / a : a / b - 1;

    /// <summary>Блок стерео (float, ±1 = полная шкала) → 6 каналов. Длина кратна 8.</summary>
    public void Process(float[] left, float[] right, float[][] out6)
    {
        Span<double> x = stackalloc double[16];
        Span<double> xf = stackalloc double[16];
        for (int b = 0; b + 8 <= left.Length; b += 8)
        {
            Before();
            for (int n = 0; n < 8; n++)
            {
                // вход Sony: int32 >> 1 (rxt_er), затем ×2^-31·0,7071
                x[2 * n] = left[b + n] * 0.5 * 0.70710677;
                x[2 * n + 1] = right[b + n] * 0.5 * 0.70710677;
            }
            x.CopyTo(xf);
            for (int ch = 0; ch < 2; ch++)
            {
                for (int n = 0; n < 8; n++) xf[2 * n + ch] = Bq(_hp, _bq[2 * ch], xf[2 * n + ch]);
                for (int n = 0; n < 8; n++) xf[2 * n + ch] = Bq(_bp, _bq[2 * ch + 1], xf[2 * n + ch]);
            }
            double ea = _env[0], eb = _env[1];
            for (int n = 0; n < 8; n++)
            {
                double L = x[2 * n], R = x[2 * n + 1], Lf = xf[2 * n], Rf = xf[2 * n + 1];
                double lo = _mat[0] * L + _mat[1] * R;
                double c = _mat[2] * L + _mat[3] * R;
                double ro = _mat[4] * L + _mat[5] * R;
                double s = _mat[6] * L + _mat[7] * R;
                const double k = 0.70710677;
                _e[0] = _e[0] * eb + ea * Math.Abs(Lf);
                _e[1] = _e[1] * eb + ea * Math.Abs(Rf);
                _e[2] = _e[2] * eb + ea * Math.Abs(k * Lf + k * Rf);
                _e[3] = _e[3] * eb + ea * Math.Abs(k * Lf - k * Rf);
                _e[4] = _e[4] * eb + ea * Math.Abs(lo);
                _e[5] = _e[5] * eb + ea * Math.Abs(ro);
                _e[6] = _e[6] * eb + ea * Math.Abs(s);
                double yl = Bq(_sh, _shs[0], s * _g[0] + _g[2] * lo);
                double yr = Bq(_sh, _shs[1], s * _g[1] - _g[3] * ro);
                double dl = _ring[0][_ri[0]]; _ring[0][_ri[0]] = yl; _ri[0] = (_ri[0] + 1) % _delay;
                double dr = _ring[1][_ri[1]]; _ring[1][_ri[1]] = yr; _ri[1] = (_ri[1] + 1) % _delay;
                double lfe = Bq(_lfe, _lfes, (L + R) * 0.15);
                int o = b + n;
                out6[0][o] = Sat(lo * _g[4]);
                out6[1][o] = Sat(ro * _g[4]);
                out6[2][o] = Sat(dl * 2.5);
                out6[3][o] = Sat(dr * 2.5);
                out6[4][o] = Sat(c);
                out6[5][o] = Sat(lfe);
            }
            After();
        }
    }

    private static float Sat(double v) => (float)Math.Clamp(v, -1.0, 1.0);

    private void Before()
    {
        double lr = _sLr;
        double v0, v1;
        if (lr >= 0)
        {
            if (lr < 0.6) { v0 = 0.8333333 * lr; v1 = 1.6666666 * lr; }
            else { v0 = lr * 1.2500001 - 0.25000012; v1 = 1; }
        }
        else
        {
            if (lr < -0.6) { v0 = 1; v1 = lr * -1.2500001 - 0.25000012; }
            else { v0 = -1.6666666 * lr; v1 = -0.8333333 * lr; }
        }
        double r = Math.Sqrt(_fLr * _fLr + _fCs * _fCs);
        double w0 = 1 - v0 * r, w1 = 1 - v1 * r;
        double ia = 1 / (2 - Math.Abs(_sA)), ib = 1 / (2 - Math.Abs(_sB));
        double ga = _sA > 0 ? 1 - ia : ia, gb = _sB > 0 ? 1 - ib : ib;
        _g[0] = w0 * 0.2; _g[1] = w1 * 0.2;
        _g[2] = ga * w0 * 1.4; _g[3] = gb * w1 * 1.4;
        double g4 = 1, cs = _fCs;
        if (cs < 0 && (Math.Abs(_fLr) > 0.5 || Math.Abs(cs) > 0.5))
        {
            if (cs < -0.8) g4 = 0;
            else if (cs < -0.65) g4 = cs * 4.733332 + 3.0766659 + 0.71;
            else if (cs < -0.5) g4 = cs * 1.9333338 + 0.96666688 + 1.0;
        }
        _g[4] = g4;
    }

    private void After()
    {
        double e0 = _e[0] + Eps, e1 = _e[1] + Eps, e2 = _e[2] + Eps, e3 = _e[3] + Eps;
        double lr = Ratio(e0, e1), cs = Ratio(e2, e3);
        _sLr = lr * _slow[0] + _sLr * _slow[1];
        _sCs = cs * _slow[0] + _sCs * _slow[1];
        bool jump = Math.Abs(cs) > 0.495 || Math.Abs(lr) > 0.495;
        _fLr = (jump ? lr : _sLr) * _fast[0] + _fLr * _fast[1];
        _fCs = (jump ? cs : _sCs) * _fast[0] + _fCs * _fast[1];

        double e4 = _e[4] + Eps, e5 = _e[5] + Eps, e6 = _e[6] + Eps;
        double a = Ratio(e4, e6), b = Ratio(e5, e6), c = Ratio(e4, e5);
        bool w8 = Math.Abs(a) > 0.495 || Math.Abs(b) > 0.495;
        _sC = _slow[0] * c + _slow[1] * _sC;
        _sA = _slow[0] * a + _slow[1] * _sA;
        _sB = _slow[0] * b + _slow[1] * _sB;
        _fA = (w8 ? a : _sA) * _fast[0] + _fA * _fast[1];
        _fB = (w8 ? b : _sB) * _fast[0] + _fB * _fast[1];
        _fC = _fast[0] * (w8 ? c : _sC) + _fast[1] * _fC;

        var mx = _fLr < 0 ? M[2] : M[1];
        var my = _fCs >= 0 ? M[3] : M[4];
        for (int i = 0; i < 8; i++) _mat[i] = M[0][i] + _fLr * mx[i] + _fCs * my[i];
    }
}
