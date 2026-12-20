using System;
using Hoditman.Core.Audio;

namespace Hoditman.Core.Sound;

/// <summary>
/// Ламповый усилитель, тёплый триод — эффект порта.
///  * Бас рисуют гармоники: из низа (до ~150 Гц) строятся 2-я и 3-я гармоники. Ухо по ним
///    достраивает основной тон, и бас слышен даже там, где наушники его не играют.
///  * Триод: кривая несимметрична, поэтому преобладают чётные гармоники, а пики скругляются.
///  * Выходной трансформатор: верх чуть мягче.
/// </summary>
public sealed class TubeAmp
{
    private readonly struct Curve : ICurve
    {
        private readonly float _d, _b, _t, _k;

        public Curve(float drive, float bias)
        {
            _d = drive;
            _b = bias;
            _t = MathF.Tanh(bias);
            _k = 1f / (drive * (1f - _t * _t));          // малый сигнал — без изменения громкости
        }

        public float Shape(float x) => (MathF.Tanh(x * _d + _b) - _t) * _k;
    }

    private sealed class Side
    {
        public readonly Biquad Low = new(), Low2 = new(), HarmHigh = new(), HarmLow = new(), Air = new();
        public readonly SoftShaper Shaper = new();
        public float Envelope, DcX, DcY;

        public void Reset()
        {
            Low.Reset();
            Low2.Reset();
            HarmHigh.Reset();
            HarmLow.Reset();
            Air.Reset();
            Shaper.Reset();
            Envelope = DcX = DcY = 0;
        }
    }

    private readonly Side _l = new(), _r = new();
    private readonly SoftSwitch _switch = new();
    private double _sampleRate = 48_000;
    private float _heat, _designed = -1, _attack, _release, _dcPole = 0.999f, _bass, _makeup = 1;
    private int _tick;
    private Curve _curve = new(0.5f, 0.3f);

    public TubeAmp() => Configure(48_000);

    public bool Enabled { get; private set; }
    /// <summary>Накал 0…1.</summary>
    public double Amount { get; private set; } = 0.5;

    public void Configure(double sampleRate)
    {
        _sampleRate = sampleRate;
        _attack = (float)(1 - Math.Exp(-1 / (sampleRate * 0.004)));
        _release = (float)(1 - Math.Exp(-1 / (sampleRate * 0.090)));
        _dcPole = (float)Math.Exp(-2 * Math.PI * 7 / sampleRate);
        _l.Shaper.Oversample = _r.Shaper.Oversample = sampleRate < 88_000;
        _switch.Configure(sampleRate);
        Snap();
    }

    public void SetEnabled(bool enabled) => Enabled = enabled;
    public void SetAmount(double amount) => Amount = Math.Clamp(amount, 0, 1);

    public void Reset()
    {
        _l.Reset();
        _r.Reset();
        Snap();
    }

    private void Snap()
    {
        _switch.Snap(Enabled);
        _heat = (float)Amount;
        Design();
    }

    private void Design()
    {
        _designed = _heat;
        double a = _heat;
        _curve = new Curve((float)(0.30 + 0.75 * a), (float)(0.22 + 0.30 * a));
        _bass = (float)(0.85 * a);
        _makeup = (float)(1 + 0.22 * a);
        var low = FilterDesign.LowPass(_sampleRate, 150, 0.707);
        var harmHigh = FilterDesign.HighPass(_sampleRate, 70, 0.707);
        var harmLow = FilterDesign.LowPass(_sampleRate, 650, 0.6);
        var air = FilterDesign.HighShelf(_sampleRate, 9000, 0.6, -3 * a);
        Set(_l);
        Set(_r);

        void Set(Side s)
        {
            s.Low.CopyFrom(low);
            s.Low2.CopyFrom(low);
            s.HarmHigh.CopyFrom(harmHigh);
            s.HarmLow.CopyFrom(harmLow);
            s.Air.CopyFrom(air);
        }
    }

    public void Process(ref float l, ref float r)
    {
        if (!Enabled && _switch.Idle) return;
        float gain = _switch.Next(Enabled);
        if (_switch.JustStarted)
        {
            _l.Reset();
            _r.Reset();
        }
        if (_switch.Active)
        {
            if ((_tick++ & 31) == 0)
            {
                _heat += ((float)Amount - _heat) * 0.02f;
                if (Math.Abs(_heat - _designed) > 0.004f) Design();
            }
            l = Run(_l, l);
            r = Run(_r, r);
        }
        l *= gain;
        r *= gain;
    }

    private float Run(Side s, float x)
    {
        // бас: полиномы Чебышёва превращают cos(ωt) ровно в cos(2ωt) и cos(3ωt) при любой громкости
        float low = s.Low2.Process(s.Low.Process(x)), abs = Math.Abs(low);
        s.Envelope += (abs - s.Envelope) * (abs > s.Envelope ? _attack : _release);
        float u = Math.Clamp(low / (s.Envelope * 1.15f + 1e-5f), -1f, 1f);
        float harmonics = s.Envelope * (0.55f * (2 * u * u - 1) + 0.28f * (4 * u * u - 3) * u);
        harmonics = s.HarmLow.Process(s.HarmHigh.Process(harmonics));

        float y = s.Shaper.Process(x + _bass * harmonics, _curve);
        // несимметричная кривая даёт постоянную составляющую — в наушниках ей не место
        float dc = y - s.DcX + _dcPole * s.DcY;
        s.DcX = y;
        s.DcY = dc;
        return s.Air.Process(dc) * _makeup;
    }
}
