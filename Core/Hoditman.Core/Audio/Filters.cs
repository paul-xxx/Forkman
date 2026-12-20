using System;

namespace Hoditman.Core.Audio;

/// <summary>Р‘РёРєРІР°РґСЂР°С‚РЅС‹Р№ С„РёР»СЊС‚СЂ (Direct Form I) вЂ” Р±Р°Р·РѕРІС‹Р№ РєРёСЂРїРёС‡ РІСЃРµС… СЌС„С„РµРєС‚РѕРІ.</summary>
public sealed class Biquad
{
    public float B0, B1, B2, A1, A2;

    private float _x1, _x2, _y1, _y2;

    public Biquad() { B0 = 1f; }

    public Biquad(float b0, float b1, float b2, float a0, float a1, float a2)
        => Set(b0, b1, b2, a0, a1, a2);

    public void Set(float b0, float b1, float b2, float a0, float a1, float a2)
    {
        if (Math.Abs(a0) < 1e-12f) a0 = 1f;
        float inv = 1f / a0;
        B0 = b0 * inv; B1 = b1 * inv; B2 = b2 * inv; A1 = a1 * inv; A2 = a2 * inv;
    }

    public void Reset() => _x1 = _x2 = _y1 = _y2 = 0f;

    /// <summary>
    /// Взять коэффициенты другого фильтра, сохранив своё состояние: настройка меняется на ходу
    /// без щелчка (раньше фильтр пересоздавался и его память обнулялась).
    /// </summary>
    public void CopyFrom(Biquad other)
    {
        B0 = other.B0; B1 = other.B1; B2 = other.B2; A1 = other.A1; A2 = other.A2;
    }

    public float Process(float x)
    {
        float y = B0 * x + B1 * _x1 + B2 * _x2 - A1 * _y1 - A2 * _y2;
        _x2 = _x1; _x1 = x;
        _y2 = _y1; _y1 = y;
        return y;
    }

    public double MagnitudeAt(double frequency, double sampleRate)
    {
        double w = 2 * Math.PI * frequency / sampleRate;
        double cos1 = Math.Cos(w), cos2 = Math.Cos(2 * w);
        double sin1 = Math.Sin(w), sin2 = Math.Sin(2 * w);
        double numRe = B0 + B1 * cos1 + B2 * cos2;
        double numIm = -(B1 * sin1 + B2 * sin2);
        double denRe = 1 + A1 * cos1 + A2 * cos2;
        double denIm = -(A1 * sin1 + A2 * sin2);
        double num = Math.Sqrt(numRe * numRe + numIm * numIm);
        double den = Math.Sqrt(denRe * denRe + denIm * denIm);
        return den < 1e-15 ? 0 : num / den;
    }
}

/// <summary>Р Р°СЃС‡С‘С‚ РєРѕСЌС„С„РёС†РёРµРЅС‚РѕРІ РїРѕ RBJ Audio EQ Cookbook.</summary>
public static class FilterDesign
{
    /// <summary>Полосовой фильтр с усилением 0 дБ на f0 (RBJ, constant 0 dB peak gain).</summary>
    public static Biquad BandPass(double sr, double f0, double q)
    {
        double w0 = 2 * Math.PI * f0 / sr;
        double alpha = Math.Sin(w0) / (2 * q);
        double cosw = Math.Cos(w0);
        return new Biquad(
            (float)alpha, 0f, (float)(-alpha),
            (float)(1 + alpha), (float)(-2 * cosw), (float)(1 - alpha));
    }

    public static Biquad Peaking(double sr, double f0, double q, double gainDb)
    {
        double A = Math.Pow(10, gainDb / 40.0);
        double w0 = 2 * Math.PI * f0 / sr;
        double alpha = Math.Sin(w0) / (2 * q);
        double cosw = Math.Cos(w0);
        return new Biquad(
            (float)(1 + alpha * A), (float)(-2 * cosw), (float)(1 - alpha * A),
            (float)(1 + alpha / A), (float)(-2 * cosw), (float)(1 - alpha / A));
    }

    public static Biquad LowShelf(double sr, double f0, double q, double gainDb)
    {
        double A = Math.Pow(10, gainDb / 40.0);
        double w0 = 2 * Math.PI * f0 / sr;
        double cosw = Math.Cos(w0);
        double alpha = Math.Sin(w0) / (2 * q);
        double sq = 2 * Math.Sqrt(A) * alpha;
        return new Biquad(
            (float)(A * ((A + 1) - (A - 1) * cosw + sq)),
            (float)(2 * A * ((A - 1) - (A + 1) * cosw)),
            (float)(A * ((A + 1) - (A - 1) * cosw - sq)),
            (float)((A + 1) + (A - 1) * cosw + sq),
            (float)(-2 * ((A - 1) + (A + 1) * cosw)),
            (float)((A + 1) + (A - 1) * cosw - sq));
    }

    public static Biquad HighShelf(double sr, double f0, double q, double gainDb)
    {
        double A = Math.Pow(10, gainDb / 40.0);
        double w0 = 2 * Math.PI * f0 / sr;
        double cosw = Math.Cos(w0);
        double alpha = Math.Sin(w0) / (2 * q);
        double sq = 2 * Math.Sqrt(A) * alpha;
        return new Biquad(
            (float)(A * ((A + 1) + (A - 1) * cosw + sq)),
            (float)(-2 * A * ((A - 1) + (A + 1) * cosw)),
            (float)(A * ((A + 1) + (A - 1) * cosw - sq)),
            (float)((A + 1) - (A - 1) * cosw + sq),
            (float)(2 * ((A - 1) - (A + 1) * cosw)),
            (float)((A + 1) - (A - 1) * cosw - sq));
    }

    public static Biquad HighPass(double sr, double f0, double q)
    {
        double w0 = 2 * Math.PI * f0 / sr;
        double cosw = Math.Cos(w0);
        double alpha = Math.Sin(w0) / (2 * q);
        return new Biquad(
            (float)((1 + cosw) / 2), (float)(-(1 + cosw)), (float)((1 + cosw) / 2),
            (float)(1 + alpha), (float)(-2 * cosw), (float)(1 - alpha));
    }

    public static Biquad LowPass(double sr, double f0, double q)
    {
        double w0 = 2 * Math.PI * f0 / sr;
        double cosw = Math.Cos(w0);
        double alpha = Math.Sin(w0) / (2 * q);
        return new Biquad(
            (float)((1 - cosw) / 2), (float)(1 - cosw), (float)((1 - cosw) / 2),
            (float)(1 + alpha), (float)(-2 * cosw), (float)(1 - alpha));
    }

    public static Biquad AllPass(double sr, double f0, double q)
    {
        double w0 = 2 * Math.PI * f0 / sr;
        double cosw = Math.Cos(w0);
        double alpha = Math.Sin(w0) / (2 * q);
        return new Biquad(
            (float)(1 - alpha), (float)(-2 * cosw), (float)(1 + alpha),
            (float)(1 + alpha), (float)(-2 * cosw), (float)(1 - alpha));
    }

    /// <summary>
    /// Секция из vinyl_types.csv. Коды типов: 1002/1007/1008/1009/1010 — полка НЧ / пик / полка ВЧ /
    /// ФВЧ / ФНЧ; в блоках stylus и surface_noise те же типы записаны без 1000 (2, 7…),
    /// у картриджа тип 0 — пиковые секции (заданы усиление и добротность). order 0 — сквозная.
    /// </summary>
    public static Biquad FromVinylType(double sr, int typeCode, int order, double fc, double gainDb, double q)
    {
        if (order <= 0) return new Biquad();
        if (fc <= 0 || fc >= sr * 0.499) return new Biquad();
        if (q <= 0) q = 0.707;
        return (typeCode % 1000) switch
        {
            2 => LowShelf(sr, fc, q, gainDb),
            7 => Peaking(sr, fc, q, gainDb),
            8 => HighShelf(sr, fc, q, gainDb),
            9 => HighPass(sr, fc, q),
            10 => LowPass(sr, fc, q),
            _ => Peaking(sr, fc, q, gainDb),
        };
    }
}

