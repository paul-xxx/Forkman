using System;

namespace Hoditman.Core.Sound;

/// <summary>
/// Механика плёнки для экспериментов. Рывок от сильной встряски: плёнку зажевало, она проседает,
/// плавает и глохнет, потом её отпускает. Слабая встряска только притормаживает. Катушку держат
/// пальцем: плёнка тянется медленнее, а отпущенную мотор подтягивает. Если держать долго и сильно,
/// плёнка рвётся, и звука нет, пока её не склеят. Место склейки потом проходит мимо головки ямкой.
/// Задержка начинается и кончается нулём, поэтому в покое звук проходит нетронутым.
/// </summary>
public sealed class TapeChew
{
    private const double MaxDelay = 0.14;                      // с, рывок вместе с дрожью
    private const double MaxSlack = 1.5;                       // с: сколько плёнки может набраться у придержанной катушки
    private const double SnapAfter = 1.1;                      // с: столько держать сильно, и плёнка рвётся
    /// <summary>С этой силы встряска жуёт плёнку; слабее — только притормаживает.</summary>
    public const float StrongShake = 0.7f;

    private float[] _l = new float[16384], _r = new float[16384];
    private int _write, _filled;
    private double _rate = 48_000, _at, _length, _pull, _wobble, _phase;
    private float _power, _lowL, _lowR, _lowL2, _lowR2, _dropL, _dropR, _levelL, _levelR;
    private volatile float _request;
    private volatile bool _fresh;                 // рывок от встряски, а не повтор старого дефекта
    private float _begun;
    private volatile bool _active;
    private uint _seed = 2463534242;
    private bool _idle = true;

    // палец на катушке и слабая встряска
    private volatile float _hold, _sagRequest;
    private double _speed = 1, _slack, _stress, _sagAt, _sagLength, _inertia;
    private float _sagPower;
    // обрыв и склейка
    private volatile bool _cut, _snapped, _spliceRequest;
    private double _spliceAt = -1, _spliceLength;
    private float _gain = 1;
    private double _snapAt = -1;                 // отсчёты с момента обрыва: щелчок и хлопающий конец плёнки

    /// <summary>false — Direct: чистый звук не трогаем.</summary>
    public bool Allowed { get; set; } = true;
    public bool Active => _active;
    /// <summary>У эфира плёнки нет: притормозить можно, порвать — нет.</summary>
    public bool Unbreakable { get; set; }
    /// <summary>Кассета разобрана: звука нет даже в Direct.</summary>
    public bool Apart { get; set; }
    /// <summary>Сколько раз зажевало.</summary>
    public int Count { get; private set; }
    /// <summary>Сколько раз слабая встряска притормозила плёнку.</summary>
    public int Sags { get; private set; }
    /// <summary>Насколько звук отстал от придержанной плёнки, с.</summary>
    public double SlackSeconds => _slack / _rate;
    /// <summary>Скорость плёнки сейчас: 1 — как надо.</summary>
    public double Speed => _speed;

    /// <summary>Плёнка порвана в этом месте: звука нет. Ставит движок по дефектам трека.</summary>
    public bool Cut { get => _cut; set => _cut = value; }

    public void Configure(double sampleRate)
    {
        if (sampleRate == _rate && _inertia > 0) return;
        _rate = sampleRate;
        _inertia = 1 / (0.09 * sampleRate);
        int size = 16384;
        while (size < (MaxDelay + MaxSlack + 0.05) * sampleRate) size *= 2;
        if (size != _l.Length) (_l, _r) = (new float[size], new float[size]);
        Reset();
    }

    public void Reset()
    {
        _active = false;
        _request = _sagRequest = _begun = 0;
        _filled = 0;
        _slack = _stress = 0;
        _speed = 1;
        _sagAt = _sagLength = 0;
        _spliceAt = -1;
        _snapAt = -1;
        _gain = _cut || Apart ? 0 : 1;
        _idle = true;
    }

    /// <summary>Встряска 0…1: сильная жуёт плёнку (true), слабая только притормаживает.</summary>
    public bool Shake(float power)
    {
        if (power >= StrongShake) { Shock(power); return true; }
        Sag(power);
        return false;
    }

    /// <summary>Удар, 0…1. Можно звать из любого потока; пока прошлый рывок не кончился, новый не начинается.</summary>
    public void Shock(float intensity) => Ask(intensity, fresh: true);

    /// <summary>Доехали до места, которое зажевало раньше.</summary>
    public void Replay(float power) => Ask(power, fresh: false);

    /// <summary>Слабая встряска: плёнка на миг притормозила и догнала, следа не остаётся.</summary>
    public void Sag(float power)
    {
        if (!Allowed || _active || power <= 0) return;
        _sagRequest = Math.Clamp(power, 0.2f, 1f);
    }

    /// <summary>Палец на катушке: 0 — отпустили, 1 — держат изо всех сил.</summary>
    public void Hold(float force) => _hold = Math.Clamp(force, 0f, 1f);

    /// <summary>Склейка проходит мимо головки.</summary>
    public void Splice() => _spliceRequest = true;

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

    /// <summary>Плёнка только что порвалась: запомнить место.</summary>
    public bool TakeSnapped()
    {
        if (!_snapped) return false;
        _snapped = false;
        return true;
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
        _dropL = _dropR = 0;
        _active = true;
        if (_fresh) _begun = power;
        Count++;
    }

    private static double Smooth(double x) => x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x);

    public void Process(ref float left, ref float right)
    {
        bool allowed = Allowed;
        if (!_active && _request > 0)
        {
            float power = _request;
            _request = 0;
            if (allowed) Begin(power);
        }
        if (_sagRequest > 0)
        {
            float power = _sagRequest;
            _sagRequest = 0;
            if (allowed && _sagAt >= _sagLength) { _sagPower = power; _sagAt = 0; _sagLength = (0.6 + 0.5 * power) * _rate; Sags++; }
        }
        if (_spliceRequest)
        {
            _spliceRequest = false;
            if (allowed) { _spliceAt = 0; _spliceLength = 0.11 * _rate; }
        }
        float hold = allowed ? _hold : 0;
        bool cut = allowed && _cut || Apart;

        int mask = _l.Length - 1;
        _l[_write & mask] = left;
        _r[_write & mask] = right;
        bool busy = _active || hold > 0 || _slack > 0 || _speed != 1 || _sagAt < _sagLength || _spliceAt >= 0 || cut || _gain < 1 || _snapAt >= 0;
        if (!busy)
        {
            _idle = true;
            _stress = 0;
            Step(mask);
            return;
        }
        if (_idle)
        {
            _idle = false;
            (_lowL, _lowR, _lowL2, _lowR2) = (left, right, left, right);
        }

        // ── скорость плёнки: палец тормозит, мотор подтягивает набравшуюся слабину ──
        float sag = 0;
        if (_sagAt < _sagLength)
        {
            double u = _sagAt / _sagLength;
            if (u < 0.6) sag = 0.45f * _sagPower * (float)Math.Sin(Math.PI * u / 0.6);
            _sagAt++;
        }
        double force = Math.Max(hold, sag);
        double seconds = _slack / _rate;
        double target = force > 0 ? 1 - 0.32 * force : _slack > 0 ? 1 + Math.Clamp(0.25 * seconds, 0.008, 0.05) : 1;
        _speed += (target - _speed) * _inertia;
        _slack += 1 - _speed;
        if (_slack <= 0) { _slack = 0; if (force <= 0 && _speed > 1) _speed = 1; }
        if (_slack > MaxSlack * _rate) { _slack = MaxSlack * _rate; _speed = Math.Max(_speed, 1); }
        if (force <= 0 && _slack <= 0 && Math.Abs(_speed - 1) < 1e-4) _speed = 1;

        // держат сильно и долго — плёнка рвётся
        if (hold >= 0.75f && !cut && !Unbreakable)
        {
            _stress += 1;
            if (_stress >= SnapAfter * _rate) { _stress = 0; _cut = cut = true; _snapped = true; _snapAt = 0; }
        }
        else _stress = Math.Max(0, _stress - 1);

        // ── рывок ──
        double delay = _slack, chewWet = 0, chewDull = 0, window = 0;
        if (_active)
        {
            // плёнку прихватывает быстро, отпускает дольше; края с нулевой скоростью — без щелчка
            double u = _at / _length, t = _at / _rate;
            double held = u < 0.3 ? Smooth(u / 0.3) : 1 - Smooth((u - 0.3) / 0.7);
            window = Math.Sin(Math.PI * Math.Min(1, u));
            window *= window;
            delay += _pull * held + _wobble * window * (1 + Math.Sin(2 * Math.PI * 6.3 * t + _phase) + 0.6 * (1 + Math.Sin(2 * Math.PI * 10.7 * t + 1.7 * _phase)));
            chewDull = Math.Sqrt(window) * (0.5 + 0.5 * _power);
            chewWet = Smooth(window * 2.5);
        }
        delay = Math.Clamp(delay, 0, Math.Min(_filled, mask - 4));
        float l = Tap(_l, delay, mask), r = Tap(_r, delay, mask);

        // ── склейка: короткая ямка и тихий щелчок ──
        double splice = 0;
        if (_spliceAt >= 0)
        {
            double u = _spliceAt / _spliceLength;
            splice = Math.Sin(Math.PI * u);
            splice *= splice;
            if (_spliceAt < 0.0015 * _rate)
            {
                float tick = 0.05f * (1 - (float)(_spliceAt / (0.0015 * _rate))) * (Random() - 0.5f);
                l += tick;
                r += tick;
            }
            if (++_spliceAt >= _spliceLength) _spliceAt = -1;
        }

        // медленная плёнка, прижатая плёнка и склейка глушат верха: два каскада ФНЧ
        double slow = Math.Clamp(Math.Abs(1 - _speed) * 4, 0, 1);
        double dull = Math.Max(chewDull, Math.Max(0.45 * slow, 0.5 * splice));
        double wet = Math.Max(chewWet, Math.Max(Smooth(slow * 2), splice));
        if (wet > 0 || dull > 0)
        {
            double cutoff = 14_000 * Math.Pow(0.09, dull);
            float k = 1f - (float)Math.Exp(-2 * Math.PI * cutoff / _rate);
            _lowL += k * (l - _lowL); _lowL2 += k * (_lowL - _lowL2);
            _lowR += k * (r - _lowR); _lowR2 += k * (_lowR - _lowR2);
            l += (_lowL2 - l) * (float)wet;
            r += (_lowR2 - r) * (float)wet;
        }
        else (_lowL, _lowR, _lowL2, _lowR2) = (l, r, l, r);

        // складка проходит мимо головки: короткие неровные провалы, в каналах — разные
        if (_active)
        {
            if ((_write & 1023) == 0)
            {
                _dropL = Random() < 0.55f ? Random() : 0;
                _dropR = Random() < 0.55f ? Random() : 0;
            }
            _levelL += (_dropL - _levelL) * (float)(1 / (0.006 * _rate));
            _levelR += (_dropR - _levelR) * (float)(1 / (0.006 * _rate));
            float depth = (float)window * (0.35f + 0.5f * _power);
            l *= 1f - depth * (0.25f + 0.75f * _levelL);
            r *= 1f - depth * (0.25f + 0.75f * _levelR);
            if (++_at >= _length) _active = false;
        }

        // порванная плёнка: звук уходит за 12 мс; натяжения больше нет
        _gain += ((cut ? 0f : 1f) - _gain) * (float)(1 / (0.012 * _rate));
        if (!cut && _gain > 0.9995f) _gain = 1;
        if (cut && _gain < 1e-4f) { _gain = 0; _slack = 0; _speed = 1; }
        float g = _gain * (float)(1 - 0.6 * splice);
        left = l * g;
        right = r * g;
        if (_snapAt >= 0) Snap(ref left, ref right);
        Step(mask);
    }

    // хлопки конца плёнки о катушку: всё реже и тише
    private static readonly double[] Flaps = { 0.07, 0.15, 0.24, 0.35, 0.48 };

    /// <summary>Плёнка лопнула: резкий треск, потом свободный конец хлопает о вращающуюся катушку.</summary>
    private void Snap(ref float left, ref float right)
    {
        double t = _snapAt / _rate;
        float s = 0;
        if (t < 0.04) s += 0.45f * (float)Math.Exp(-t / 0.007) * (Random() * 2 - 1);
        for (int i = 0; i < Flaps.Length; i++)
        {
            double d = t - Flaps[i];
            if (d is >= 0 and < 0.004) s += (float)(0.16 * Math.Pow(0.72, i) * Math.Exp(-d / 0.0012)) * (Random() * 2 - 1);
        }
        left += s;
        right += s * 0.9f;
        if (++_snapAt > 0.55 * _rate) _snapAt = -1;
    }

    private void Step(int mask)
    {
        _write++;
        if (_filled < mask) _filled++;
    }

    /// <summary>Отсчёт <paramref name="delay"/> назад, кубическая интерполяция.</summary>
    private float Tap(float[] x, double delay, int mask)
    {
        int whole = (int)delay;
        float t = (float)(delay - whole);
        int i = _write - whole;
        float b = x[i & mask];
        if (t == 0) return b;
        float a = x[(whole > 0 ? i + 1 : i) & mask], c = whole + 1 <= _filled ? x[(i - 1) & mask] : b, d = whole + 2 <= _filled ? x[(i - 2) & mask] : c;
        float m1 = (c - a) * 0.5f, m2 = (d - b) * 0.5f, t2 = t * t, t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * b + (t3 - 2 * t2 + t) * m1 + (-2 * t3 + 3 * t2) * c + (t3 - t2) * m2;
    }
}
