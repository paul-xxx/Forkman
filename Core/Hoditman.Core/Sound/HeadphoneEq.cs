using System;

namespace Hoditman.Core.Sound;

/// <summary>
/// Коррекция АЧХ под выбранные наушники: параметрический эквалайзер из профиля OPRA.
/// Считается в double: у полос на 20 Гц при 192 кГц коэффициентам float не хватает точности.
/// Профиль меняют из интерфейса, звук идёт в своём потоке: новый фильтр подставляется целиком
/// и 20 мс звучит вместе со старым, поэтому переключение не щёлкает.
/// </summary>
public sealed class HeadphoneEq
{
    private sealed class Cascade
    {
        public readonly HeadphoneProfile? Profile;
        public readonly double SampleRate, Gain;
        private readonly double[] _c;        // b0 b1 b2 a1 a2 на полосу
        private readonly double[] _l, _r;    // по два числа памяти на полосу

        public Cascade(HeadphoneProfile? profile, double sampleRate)
        {
            Profile = profile;
            SampleRate = sampleRate;
            Gain = 1;
            var bands = profile is null ? Array.Empty<HeadphoneBand>()
                : Array.FindAll(profile.Bands, b => b.Frequency > 0 && b.Frequency < sampleRate * 0.49 && b.Q > 0);
            _c = new double[bands.Length * 5];
            _l = new double[bands.Length * 2];
            _r = new double[bands.Length * 2];
            for (int i = 0; i < bands.Length; i++) Design(bands[i], sampleRate, _c.AsSpan(i * 5, 5));
            if (profile is null) return;
            // Запас из профиля, но не меньше нужного: после коррекции ни одна частота не громче исходной.
            double max = 0;
            for (double f = 10; f < Math.Min(22_000, sampleRate * 0.49); f *= 1.01) max = Math.Max(max, ShapeDb(f));
            Gain = Math.Pow(10, Math.Min(profile.GainDb, -max) / 20);
        }

        /// <summary>RBJ Audio EQ Cookbook — эти же формулы подразумевают профили OPRA и AutoEq.</summary>
        private static void Design(HeadphoneBand band, double sr, Span<double> c)
        {
            double A = Math.Pow(10, band.GainDb / 40), w = 2 * Math.PI * band.Frequency / sr;
            double cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * band.Q), sq = 2 * Math.Sqrt(A) * alpha;
            double b0, b1, b2, a0, a1, a2;
            switch (band.Type)
            {
                case HeadphoneBandType.LowShelf:
                    b0 = A * (A + 1 - (A - 1) * cos + sq); b1 = 2 * A * (A - 1 - (A + 1) * cos); b2 = A * (A + 1 - (A - 1) * cos - sq);
                    a0 = A + 1 + (A - 1) * cos + sq; a1 = -2 * (A - 1 + (A + 1) * cos); a2 = A + 1 + (A - 1) * cos - sq;
                    break;
                case HeadphoneBandType.HighShelf:
                    b0 = A * (A + 1 + (A - 1) * cos + sq); b1 = -2 * A * (A - 1 + (A + 1) * cos); b2 = A * (A + 1 + (A - 1) * cos - sq);
                    a0 = A + 1 - (A - 1) * cos + sq; a1 = 2 * (A - 1 - (A + 1) * cos); a2 = A + 1 - (A - 1) * cos - sq;
                    break;
                case HeadphoneBandType.LowPass:
                    b0 = (1 - cos) / 2; b1 = 1 - cos; b2 = b0;
                    a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha;
                    break;
                default:
                    b0 = 1 + alpha * A; b1 = -2 * cos; b2 = 1 - alpha * A;
                    a0 = 1 + alpha / A; a1 = -2 * cos; a2 = 1 - alpha / A;
                    break;
            }
            c[0] = b0 / a0; c[1] = b1 / a0; c[2] = b2 / a0; c[3] = a1 / a0; c[4] = a2 / a0;
        }

        public void Reset()
        {
            Array.Clear(_l);
            Array.Clear(_r);
        }

        public void Process(ref double l, ref double r)
        {
            l *= Gain;
            r *= Gain;
            for (int i = 0, k = 0; i < _c.Length; i += 5, k += 2)
            {
                double b0 = _c[i], b1 = _c[i + 1], b2 = _c[i + 2], a1 = _c[i + 3], a2 = _c[i + 4];
                double y = b0 * l + _l[k];
                _l[k] = b1 * l - a1 * y + _l[k + 1];
                _l[k + 1] = b2 * l - a2 * y;
                l = y;
                y = b0 * r + _r[k];
                _r[k] = b1 * r - a1 * y + _r[k + 1];
                _r[k + 1] = b2 * r - a2 * y;
                r = y;
            }
        }

        public double ShapeDb(double f)
        {
            double w = 2 * Math.PI * f / SampleRate, sum = 0;
            double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
            for (int i = 0; i < _c.Length; i += 5)
            {
                double nr = _c[i] + _c[i + 1] * c1 + _c[i + 2] * c2, ni = _c[i + 1] * s1 + _c[i + 2] * s2;
                double dr = 1 + _c[i + 3] * c1 + _c[i + 4] * c2, di = _c[i + 3] * s1 + _c[i + 4] * s2;
                sum += 10 * Math.Log10((nr * nr + ni * ni + 1e-30) / (dr * dr + di * di + 1e-30));
            }
            return sum;
        }
    }

    private volatile Cascade _target = new(null, 48_000);   // пишет интерфейс
    private Cascade _current, _old;                        // живут в звуковом потоке
    private double _mix = 1, _step = 1 / 960.0;

    public HeadphoneEq() => _current = _old = _target;

    public bool Enabled => _target.Profile is not null;
    /// <summary>Меняется вместе с фильтром — по нему цепочка понимает, что запас надо пересчитать.</summary>
    internal object Version => _target;
    /// <summary>На сколько тише становится звук, чтобы коррекция не перегружала, дБ (≤ 0).</summary>
    public double PreampDb => 20 * Math.Log10(_target.Gain);

    public void Configure(double sampleRate)
    {
        _step = 1 / (0.020 * sampleRate);
        var t = _target;
        if (t.SampleRate != sampleRate) _target = new Cascade(t.Profile, sampleRate);
    }

    /// <summary>null — без коррекции.</summary>
    public void SetProfile(HeadphoneProfile? profile)
    {
        var t = _target;
        if (!ReferenceEquals(t.Profile, profile)) _target = new Cascade(profile, t.SampleRate);
    }

    public void Reset()
    {
        _current = _old = _target;
        _current.Reset();
        _mix = 1;
    }

    /// <summary>Итоговая АЧХ вместе с запасом, дБ.</summary>
    public double ResponseDb(double f) => _target.ShapeDb(f) + PreampDb;

    /// <summary>Форма коррекции без общего снижения уровня — для графика.</summary>
    public static double[] Shape(HeadphoneProfile profile, double[] frequencies)
        => Array.ConvertAll(frequencies, new Cascade(profile, 48_000).ShapeDb);

    /// <summary>На сколько децибел профиль убавит общий уровень (≥ 0).</summary>
    public static double Preamp(HeadphoneProfile profile) => Math.Max(0, -20 * Math.Log10(new Cascade(profile, 48_000).Gain));

    public void Process(ref float left, ref float right)
    {
        if (_mix >= 1)
        {
            var t = _target;
            if (!ReferenceEquals(t, _current)) { _old = _current; _current = t; _mix = 0; }
            else if (t.Profile is null) return;
        }
        double l = left, r = right;
        _current.Process(ref l, ref r);
        if (_mix < 1)
        {
            double ol = left, or = right;
            _old.Process(ref ol, ref or);
            l = ol + (l - ol) * _mix;
            r = or + (r - or) * _mix;
            _mix += _step;
        }
        left = (float)l;
        right = (float)r;
    }
}
