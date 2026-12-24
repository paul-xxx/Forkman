using System;

namespace Hoditman.Core.Audio;

/// <summary>Лента идёт мимо головки быстрее: звук тараторит и пищит, как на деке. Разгон и торможение плавные.</summary>
public sealed class FastWind
{
    private const double Top = 2.6;
    private float[] _in = new float[8192 * 2];
    private readonly float[] _part = new float[1024 * 2];
    private int _filled, _at;
    private double _frac, _speed = 1;

    public bool On { get; set; }
    public double Speed => _speed;

    /// <summary>Перемотали или открыли другой трек: набранное больше не нужно.</summary>
    public void Reset() { _filled = _at = 0; _frac = 0; _speed = 1; }

    /// <param name="pull">(буфер, кадров) → сколько прочитано с начала буфера; 0 — конец, −1 — данных ещё нет.</param>
    public int Read(float[] block, int frames, int rate, Func<float[], int, int> pull)
    {
        if (!On && _speed == 1 && _filled == _at) return pull(block, frames);
        double ease = 1 / (0.12 * rate);
        for (int made = 0; made < frames; made++)
        {
            _speed += ((On ? Top : 1) - _speed) * ease;
            if (!On && _speed < 1.002) { _speed = 1; _frac = 0; }
            int need = (int)(_frac + _speed) + 2;
            while (_filled - _at < need)
            {
                if (_speed == 1 && !On && _filled - _at > 0) break;             // дальше обычный ход: остаток отдаём как есть
                if (_at > 0) { Array.Copy(_in, _at * 2, _in, 0, (_filled - _at) * 2); _filled -= _at; _at = 0; }
                if (_speed == 1 && !On) return made > 0 ? made : pull(block, frames);
                int n = pull(_part, _part.Length / 2);
                if (n <= 0) return made > 0 ? made : n;
                Array.Copy(_part, 0, _in, _filled * 2, n * 2);
                _filled += n;
            }
            if (_speed == 1)
            {
                block[made * 2] = _in[_at * 2];
                block[made * 2 + 1] = _in[_at * 2 + 1];
                _at++;
                continue;
            }
            // среднее по пройденному куску: без него верха превратились бы в звон
            int points = Math.Max(1, (int)Math.Round(_speed));
            float l = 0, r = 0;
            for (int j = 0; j < points; j++)
            {
                double x = _frac + j * _speed / points;
                int i = (_at + (int)x) * 2;
                float t = (float)(x - (int)x);
                l += _in[i] + (_in[i + 2] - _in[i]) * t;
                r += _in[i + 1] + (_in[i + 3] - _in[i + 1]) * t;
            }
            block[made * 2] = l / points;
            block[made * 2 + 1] = r / points;
            _frac += _speed;
            _at += (int)_frac;
            _frac -= (int)_frac;
        }
        return frames;
    }
}
