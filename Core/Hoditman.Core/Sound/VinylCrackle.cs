using System;

namespace Hoditman.Core.Sound;

/// <summary>
/// Живой треск пластинки — своё дополнение к <see cref="VinylProcessor"/>. В таблице щелчок один,
/// ровно раз за период и тише шума поверхности, поэтому его не слышно. Здесь события случайны:
/// частые мелкие щелчки пыли, редкие громкие удары царапин и — на заезженной пластинке —
/// царапина, которая возвращается каждый оборот (33⅓ об/мин). Игла читает две стенки канавки,
/// поэтому у каждого щелчка своё соотношение левого и правого каналов.
/// </summary>
public sealed class VinylCrackle
{
    private const int Voices = 24;
    private const double Revolution = 1.8;       // секунд на оборот

    private struct Voice
    {
        public float Y1, Y2, A1, A2, Left, Right, Noise;
        public int Life;
    }

    private readonly Voice[] _voices = new Voice[Voices];
    private FastRandom _rnd = new(0x5EED1234);
    private double _sampleRate = 48_000;
    private int _toDust = -1, _toPop = -1, _toScratch = -1;

    /// <summary>0 — новая пластинка (тишина), 1 — заезженная.</summary>
    public double Amount { get; private set; } = 0.45;
    /// <summary>Сколько щелчков прозвучало (для тестов).</summary>
    public long Events { get; private set; }

    public void Configure(double sampleRate)
    {
        _sampleRate = sampleRate;
        Reset();
    }

    public void SetAmount(double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        if (Math.Abs(amount - Amount) < 1e-6) return;
        Amount = amount;
        _toDust = _toPop = _toScratch = -1;       // следующие события — уже с новой частотой
    }

    public void Reset()
    {
        Array.Clear(_voices);
        _toDust = _toPop = _toScratch = -1;
    }

    private int Wait(double perSecond)
        => (int)Math.Min(int.MaxValue / 2, -Math.Log(1 - 0.999999 * _rnd.Unit()) / perSecond * _sampleRate) + 1;

    public void Process(ref float l, ref float r)
    {
        if (Amount > 0) Schedule();
        for (int i = 0; i < Voices; i++)
        {
            ref var v = ref _voices[i];
            if (v.Life <= 0) continue;
            v.Life--;
            float y = v.A1 * v.Y1 - v.A2 * v.Y2;
            v.Y2 = v.Y1;
            v.Y1 = y;
            float s = y * (1f + v.Noise * _rnd.Signed());
            l += s * v.Left;
            r += s * v.Right;
        }
    }

    private void Schedule()
    {
        double a = Amount;
        if (_toDust < 0) _toDust = Wait(0.6 + 15 * a * a);
        if (_toPop < 0) _toPop = Wait(0.03 + 0.6 * a * a);
        if (_toScratch < 0) _toScratch = (int)(Revolution * _sampleRate);
        if (--_toDust <= 0)
        {
            // громкость: в основном мелочь, изредка — заметно громче
            double db = -43 + 15 * a + Math.Min(17, -5.5 * Math.Log(1 - 0.999999 * _rnd.Unit()));
            Strike(db, 1400 + 5200 * _rnd.Unit(), 0.00012 + 0.0005 * _rnd.Unit(), 0.25f);
            _toDust = -1;
        }
        if (--_toPop <= 0)
        {
            double db = -25 + 10 * a + 7 * _rnd.Unit();
            Strike(db, 260 + 800 * _rnd.Unit(), 0.0012 + 0.003 * _rnd.Unit(), 0.35f);
            Strike(db - 5, 2200 + 2500 * _rnd.Unit(), 0.0004, 0.5f);
            _toPop = -1;
        }
        if (--_toScratch <= 0)
        {
            _toScratch = (int)((Revolution + 0.004 * _rnd.Signed()) * _sampleRate);
            if (a > 0.6) Strike(-34 + 14 * (a - 0.6) / 0.4 + 4 * _rnd.Unit(), 900 + 500 * _rnd.Unit(), 0.0011, 0.4f);
        }
    }

    /// <summary>Один щелчок — затухающий звон: частота — «размер» пылинки, время — мягкость.</summary>
    private void Strike(double db, double hz, double decay, float noise)
    {
        int slot = 0;
        for (int i = 0; i < Voices; i++)
        {
            if (_voices[i].Life <= 0) { slot = i; break; }
            if (_voices[i].Life < _voices[slot].Life) slot = i;
        }
        double w = 2 * Math.PI * Math.Min(hz, _sampleRate * 0.4) / _sampleRate, q = Math.Exp(-1 / (decay * _sampleRate));
        double phase = 0.6 + 0.9 * _rnd.Unit();
        float level = (float)Math.Pow(10, db / 20) * (_rnd.Unit() < 0.5f ? -1f : 1f), side = _rnd.Signed();
        ref var v = ref _voices[slot];
        v.A1 = (float)(2 * q * Math.Cos(w));
        v.A2 = (float)(q * q);
        v.Y1 = (float)(Math.Sin(phase) / q);      // следующий отсчёт — sin(phase + w)
        v.Y2 = (float)(Math.Sin(phase - w) / (q * q));
        v.Left = level * Math.Min(1f, 1f - side);
        v.Right = level * Math.Min(1f, 1f + side) * (_rnd.Unit() < 0.35f ? -1f : 1f);
        v.Noise = noise;
        v.Life = (int)(decay * _sampleRate * 9) + 8;
        Events++;
    }
}
