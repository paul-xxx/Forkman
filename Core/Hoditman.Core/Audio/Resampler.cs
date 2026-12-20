using System;
using System.Numerics;

namespace Hoditman.Core.Audio;

/// <summary>
/// Точный пересчёт частоты (стерео) — для сведения треков с разной частотой. Многофазный КИХ
/// с окном Кайзера: ровно до 20 кГц, зеркальные частоты ниже −90 дБ. Задержки нет: первый
/// отсчёт на выходе соответствует первому на входе.
/// </summary>
public sealed class Resampler
{
    private readonly int _up, _down, _taps;
    private readonly float[] _filter;                 // _up фаз по _taps отводов
    private readonly Func<float[], int, int> _source;
    private readonly float[] _read = new float[512 * 2];      // мелкими кусками: по ним считается позиция трека
    private float[] _l, _r;                           // вход с запасом нулей по краям
    private int _filled, _at, _phase;
    private long _ending = -1;                        // сколько настоящих кадров осталось после _at (−1 — вход не кончился)

    /// <summary>Вход кончился и всё отдано (иначе Read вернул мало, потому что данных ещё нет).</summary>
    public bool Ended => _ending >= 0 && _at >= _ending;

    /// <param name="source">(буфер, кадров) → сколько кадров записано с начала буфера; 0 — конец, −1 — данных ещё нет.</param>
    public Resampler(int from, int to, Func<float[], int, int> source)
    {
        _source = source;
        int g = (int)BigInteger.GreatestCommonDivisor(from, to);
        _up = to / g;
        _down = from / g;
        double narrow = Math.Min(1.0, to / (double)from);
        _taps = (int)Math.Ceiling(128 / narrow / Vector<float>.Count) * Vector<float>.Count;
        _filter = new float[_up * _taps];
        double cutoff = 0.476 * narrow, bottom = Bessel(9.5);
        for (int p = 0; p < _up; p++)
        {
            double sum = 0;
            for (int k = 0; k < _taps; k++)
            {
                double t = k - (_taps / 2 - 1) - p / (double)_up, u = t / (_taps / 2.0);
                double w = Math.Abs(u) >= 1 ? 0 : Bessel(9.5 * Math.Sqrt(1 - u * u)) / bottom;
                double h = (Math.Abs(t) < 1e-9 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * t) / (Math.PI * t)) * w;
                _filter[p * _taps + k] = (float)h;
                sum += h;
            }
            for (int k = 0; k < _taps; k++) _filter[p * _taps + k] = (float)(_filter[p * _taps + k] / sum);
        }
        _l = new float[_taps * 2 + 8192];
        _r = new float[_l.Length];
        Reset();
    }

    private static double Bessel(double x)
    {
        double sum = 1, term = 1;
        for (int k = 1; k < 60; k++)
        {
            term *= x / (2 * k) * (x / (2 * k));
            sum += term;
        }
        return sum;
    }

    /// <summary>После перемотки источника: забыть прошлое.</summary>
    public void Reset()
    {
        Array.Clear(_l);
        Array.Clear(_r);
        _filled = _taps / 2 - 1;
        _at = _phase = 0;
        _ending = -1;
    }

    /// <summary>Читает до <paramref name="frames"/> кадров с начала буфера; 0 — конец.</summary>
    public int Read(float[] target, int frames)
    {
        int n = 0;
        while (n < frames)
        {
            if (_at + _taps > _filled && !More()) break;
            if (_ending >= 0 && _at >= _ending) break;
            target[n * 2] = Dot(_l);
            target[n * 2 + 1] = Dot(_r);
            n++;
            _phase += _down;
            _at += _phase / _up;
            _phase %= _up;
        }
        return n;
    }

    private bool More()
    {
        if (_ending >= 0) return _at < _ending;
        int keep = _filled - _at;
        if (keep < 0) { keep = 0; }
        int skip = _at - (_filled - keep);             // при сильном понижении шаг может перескочить набранное
        Array.Copy(_l, _filled - keep, _l, 0, keep);
        Array.Copy(_r, _filled - keep, _r, 0, keep);
        _filled = keep;
        _at = skip;
        while (_at + _taps > _filled)
        {
            int got = _source(_read, _read.Length / 2);
            if (got < 0) return false;
            int need = _filled + Math.Max(got, _taps) + 8;
            if (need > _l.Length) { Array.Resize(ref _l, need * 2); Array.Resize(ref _r, need * 2); }
            if (got <= 0)
            {
                // конец: последние отсчёты стоят в середине фильтра, дальше — нули
                _ending = _filled - (_taps / 2 - 1);
                Array.Clear(_l, _filled, _taps);
                Array.Clear(_r, _filled, _taps);
                _filled += _taps;
                return _at < _ending;
            }
            for (int i = 0; i < got; i++)
            {
                _l[_filled + i] = _read[i * 2];
                _r[_filled + i] = _read[i * 2 + 1];
            }
            _filled += got;
        }
        return true;
    }

    private float Dot(float[] x)
    {
        var sum = Vector<float>.Zero;
        int f = _phase * _taps;
        for (int k = 0; k < _taps; k += Vector<float>.Count) sum += new Vector<float>(x, _at + k) * new Vector<float>(_filter, f + k);
        return Vector.Sum(sum);
    }
}
