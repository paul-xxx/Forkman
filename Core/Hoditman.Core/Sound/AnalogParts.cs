using System;

namespace Hoditman.Core.Sound;

/// <summary>Кривая нелинейности. Структура — чтобы JIT встроил её прямо в цикл.</summary>
internal interface ICurve { float Shape(float x); }

/// <summary>
/// Нелинейность с двойной частотой дискретизации. Насыщение рождает гармоники выше половины
/// частоты, и без этого они отражаются вниз грязным призвуком — как раз там, где нужна мягкость.
/// Через фильтры идёт только добавка кривой (f(x) − x), сам сигнал проходит нетронутым, просто
/// с той же задержкой. На 88,2 кГц и выше запаса хватает и так.
/// </summary>
internal sealed class SoftShaper
{
    private const int Half = 24;                     // полуполосный КИХ на 47 отводов, центр — 23
    private static readonly float[] H = Design();
    private readonly float[] _x = new float[2 * Half], _even = new float[2 * Half], _odd = new float[2 * Half];
    private int _pos;
    public bool Oversample { get; set; } = true;

    /// <summary>Чётные отводы фильтра; нечётные — нули, кроме центрального 0,5.</summary>
    private static float[] Design()
    {
        var h = new float[Half];
        double sum = 0;
        for (int j = 0; j < Half; j++)
        {
            double t = 2 * j - 23, u = t / 23.5;
            double w = 0.42 + 0.5 * Math.Cos(Math.PI * u) + 0.08 * Math.Cos(2 * Math.PI * u);
            h[j] = (float)(Math.Sin(Math.PI * t / 2) / (Math.PI * t) * w);
            sum += h[j];
        }
        for (int j = 0; j < Half; j++) h[j] *= (float)(0.5 / sum);
        return h;
    }

    public void Reset()
    {
        Array.Clear(_x);
        Array.Clear(_even);
        Array.Clear(_odd);
        _pos = 0;
    }

    public float Process<T>(float x, T curve) where T : struct, ICurve
    {
        if (!Oversample) return curve.Shape(x);
        _pos = _pos == 0 ? Half - 1 : _pos - 1;
        _x[_pos] = _x[_pos + Half] = x;                    // [_pos + k] — отсчёт k назад
        var h = H;
        float e = 0;
        for (int j = 0; j < Half; j++) e += h[j] * _x[_pos + j];
        e *= 2f;
        float o = _x[_pos + 11];
        _even[_pos] = _even[_pos + Half] = curve.Shape(e) - e;
        _odd[_pos] = _odd[_pos + Half] = curve.Shape(o) - o;
        float y = 0.5f * _odd[_pos + 12];
        for (int j = 0; j < Half; j++) y += h[j] * _even[_pos + j];
        return _x[_pos + 23] + y;
    }
}

/// <summary>
/// Включение и выключение без щелчка: звук за 8 мс уходит в тишину, эффект переключается,
/// ждёт, пока наполнится его линия задержки, и звук возвращается. Плавно смешать нельзя — у эффекта своя задержка.
/// </summary>
internal sealed class SoftSwitch
{
    private float _gain = 1f, _step = 0.003f;
    private int _hold, _settle = 480;
    /// <summary>Эффект сейчас в тракте.</summary>
    public bool Active { get; private set; }
    /// <summary>Эффект только что включился: его память надо очистить.</summary>
    public bool JustStarted { get; private set; }

    public void Configure(double sampleRate)
    {
        _step = (float)(1 / (sampleRate * 0.008));
        _settle = (int)(sampleRate * 0.010);
    }

    public void Snap(bool want)
    {
        Active = want;
        _gain = 1f;
        _hold = 0;
    }

    public float Next(bool want)
    {
        JustStarted = false;
        if (want != Active)
        {
            _gain -= _step;
            if (_gain > 0f) return _gain;
            _gain = 0f;
            Active = want;
            JustStarted = want;
            _hold = want ? _settle : 0;
            return 0f;
        }
        if (_hold > 0)
        {
            _hold--;
            return 0f;
        }
        if (_gain < 1f) _gain = Math.Min(1f, _gain + _step);
        return _gain;
    }

    /// <summary>Эффект выключен и звук уже вернулся — можно не считать вовсе.</summary>
    public bool Idle => !Active && _gain >= 1f;
}

/// <summary>Быстрый генератор случайных чисел (xorshift) — без выделений памяти в звуковом потоке.</summary>
internal struct FastRandom
{
    private uint _s;
    public FastRandom(uint seed) { _s = seed == 0 ? 1u : seed; }
    private uint Raw() { _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5; return _s; }
    /// <summary>0…1</summary>
    public float Unit() => Raw() * (1f / 4294967296f);
    /// <summary>−1…1</summary>
    public float Signed() => Raw() * (1f / 2147483648f) - 1f;
}
