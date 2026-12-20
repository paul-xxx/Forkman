using System;

namespace Hoditman.Core.Sound;

/// <summary>
/// «Тряхнул — плёнку зажевало»: один заедающий рывок. Плёнка проседает, плавает и глохнет, потом её
/// отпускает, и она догоняет своё место. Задержка начинается и кончается нулём, поэтому между
/// рывками звук проходит нетронутым, а музыка не отстаёт, сколько ни тряси.
/// </summary>
public sealed class TapeChew
{
    private const double MaxDelay = 0.14;                      // с, вместе с дрожью
    private float[] _l = new float[16384], _r = new float[16384];
    private int _write;
    private double _rate = 48_000, _at, _length, _pull, _wobble, _phase;
    private float _power, _lowL, _lowR, _lowL2, _lowR2, _dropL, _dropR;
    private volatile float _request;
    private volatile bool _fresh;                 // рывок от встряски, а не повтор старого дефекта
    private float _begun;
    private volatile bool _active;
    private uint _seed = 2463534242;

    /// <summary>false — Direct: чистый звук не трогаем.</summary>
    public bool Allowed { get; set; } = true;
    public bool Active => _active;
    /// <summary>Сколько раз зажевало.</summary>
    public int Count { get; private set; }

    public void Configure(double sampleRate)
    {
        if (sampleRate == _rate) return;
        _rate = sampleRate;
        int size = 16384;
        while (size < (MaxDelay + 0.02) * sampleRate) size *= 2;
        if (size != _l.Length) (_l, _r) = (new float[size], new float[size]);
        Reset();
    }

    public void Reset()
    {
        _active = false;
        _request = _begun = 0;
    }

    /// <summary>Удар, 0…1. Можно звать из любого потока; пока прошлый рывок не кончился, новый не начинается.</summary>
    public void Shock(float intensity) => Ask(intensity, fresh: true);

    /// <summary>Доехали до места, которое зажевало раньше.</summary>
    public void Replay(float power) => Ask(power, fresh: false);

    private void Ask(float power, bool fresh)
    {
        if (!Allowed || _active || _request > 0 || power <= 0) return;
        _fresh = fresh;
        _request = Math.Clamp(power, 0.2f, 1f);
    }

    /// <summary>Сила рывка, который только что начался от встряски (0 — такого не было): запомнить как дефект.</summary>
    public float TakeBegun()
    {
        float power = _begun;
        _begun = 0;
        return power;
    }

    private float Random()
    {
        _seed ^= _seed << 13; _seed ^= _seed >> 17; _seed ^= _seed << 5;
        return _seed * (1f / uint.MaxValue);
    }

    private void Begin(float power)
    {
        _power = power;
        _at = 0;
        _length = (0.9 + 0.6 * power) * _rate;
        _pull = (0.045 + 0.075 * power) * _rate;
        _wobble = (0.0007 + 0.0011 * power) * _rate;
        _phase = Random() * 6.28;
        _write = 0;
        Array.Clear(_l);
        Array.Clear(_r);
        _dropL = _dropR = 0;
        _active = true;
        if (_fresh) _begun = power;
        Count++;
    }

    private static double Smooth(double x) => x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x);

    public void Process(ref float left, ref float right)
    {
        if (!_active)
        {
            if (_request <= 0) return;
            float power = _request;
            _request = 0;
            if (!Allowed) return;
            Begin(power);
            (_lowL, _lowR, _lowL2, _lowR2) = (left, right, left, right);
        }
        int mask = _l.Length - 1;
        _l[_write & mask] = left;
        _r[_write & mask] = right;

        // плёнку прихватывает быстро, отпускает дольше; края с нулевой скоростью — без щелчка
        double u = _at / _length, seconds = _at / _rate;
        double held = u < 0.3 ? Smooth(u / 0.3) : 1 - Smooth((u - 0.3) / 0.7);
        double window = Math.Sin(Math.PI * Math.Min(1, u));
        window *= window;
        double delay = _pull * held + _wobble * window * (1 + Math.Sin(2 * Math.PI * 6.3 * seconds + _phase) + 0.6 * (1 + Math.Sin(2 * Math.PI * 10.7 * seconds + 1.7 * _phase)));
        delay = Math.Clamp(delay, 0, Math.Min(_write, mask - 4));
        float l = Tap(_l, delay, mask), r = Tap(_r, delay, mask);

        // прижатая плёнка глохнет: два каскада ФНЧ, подмешиваются вместе с рывком
        float dull = (float)Math.Sqrt(window);
        double cutoff = 14_000 * Math.Pow(0.09, dull * (0.5 + 0.5 * _power));
        float k = 1f - (float)Math.Exp(-2 * Math.PI * cutoff / _rate);
        _lowL += k * (l - _lowL); _lowL2 += k * (_lowL - _lowL2);
        _lowR += k * (r - _lowR); _lowR2 += k * (_lowR - _lowR2);
        float wet = (float)Smooth(window * 2.5);
        l += (_lowL2 - l) * wet;
        r += (_lowR2 - r) * wet;

        // складка проходит мимо головки: короткие неровные провалы, в каналах — разные
        if ((_write & 1023) == 0)
        {
            _dropL = Random() < 0.55f ? Random() : 0;
            _dropR = Random() < 0.55f ? Random() : 0;
        }
        _levelL += (_dropL - _levelL) * (float)(1 / (0.006 * _rate));
        _levelR += (_dropR - _levelR) * (float)(1 / (0.006 * _rate));
        float depth = (float)window * (0.35f + 0.5f * _power);
        left = l * (1f - depth * (0.25f + 0.75f * _levelL));
        right = r * (1f - depth * (0.25f + 0.75f * _levelR));

        _write++;
        if (++_at >= _length) _active = false;
    }

    private float _levelL, _levelR;

    /// <summary>Отсчёт <paramref name="delay"/> назад, кубическая интерполяция.</summary>
    private float Tap(float[] x, double delay, int mask)
    {
        int whole = (int)delay;
        float t = (float)(delay - whole);
        int i = _write - whole;
        float b = x[i & mask];
        if (t == 0) return b;
        float a = x[Math.Min(_write, i + 1) & mask], c = i >= 1 ? x[(i - 1) & mask] : b, d = i >= 2 ? x[(i - 2) & mask] : c;
        float m1 = (c - a) * 0.5f, m2 = (d - b) * 0.5f, t2 = t * t, t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * b + (t3 - 2 * t2 + t) * m1 + (-2 * t3 + 3 * t2) * c + (t3 - t2) * m2;
    }
}
