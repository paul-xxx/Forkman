using System;

namespace Hoditman.Core.Sound;

/// <summary>
/// Тряхнули телефон. Считается рывок, а не наклон и не шаг: ускорение без силы тяжести должно
/// продержаться выше порога хотя бы несколько отсчётов датчика. Щелчок по корпусу короче, шаги слабее.
/// </summary>
public sealed class ShakeDetector
{
    public const double Threshold = 17;               // м/с²: ниже — телефон просто несут или кладут
    private const double Cooldown = 1.5;              // с: серия встряхиваний — не пулемёт
    private const int Needed = 3;
    private readonly bool _removeGravity;
    private double _gx, _gy, _gz, _first, _last = double.NegativeInfinity, _fired = double.NegativeInfinity, _peak;
    private int _over;
    private bool _started;

    /// <param name="removeGravity">Датчик отдаёт ускорение вместе с силой тяжести.</param>
    public ShakeDetector(bool removeGravity = false) => _removeGravity = removeGravity;

    /// <summary>Отсчёт датчика (м/с², секунды). Больше нуля — тряхнули: сила от 0,35 до 1 (с 0,7 — сильно).</summary>
    public float Feed(double x, double y, double z, double seconds)
    {
        if (_removeGravity)
        {
            if (!_started) (_gx, _gy, _gz, _started) = (x, y, z, true);
            _gx += 0.1 * (x - _gx); _gy += 0.1 * (y - _gy); _gz += 0.1 * (z - _gz);
            x -= _gx; y -= _gy; z -= _gz;
        }
        double a = Math.Sqrt(x * x + y * y + z * z);
        if (!(a > Threshold)) return 0;
        if (seconds - _last > 0.12 || seconds - _first > 0.4) (_over, _peak, _first) = (0, 0, seconds);
        _last = seconds;
        _over++;
        _peak = Math.Max(_peak, a);
        if (_over < Needed || seconds - _fired < Cooldown) return 0;
        _fired = seconds;
        _over = 0;
        return (float)Math.Clamp(0.35 + (_peak - Threshold) / 30, 0.35, 1);     // 0,7 — с 27,5 м/с²
    }
}

/// <summary>То же мышью: схватил обложку или кассету и быстро потряс из стороны в сторону.</summary>
public sealed class MouseShake
{
    private const double Swing = 24, Window = 0.8, Cooldown = 1.5;       // px, с, с
    private readonly double[] _turns = new double[3];
    private double _edge, _fired = double.NegativeInfinity;
    private int _way, _count;

    /// <summary>Взялись за обложку.</summary>
    public void Begin(double x)
    {
        _edge = x;
        _way = _count = 0;
    }

    public bool Feed(double x, double seconds)
    {
        if (_way == 0)
        {
            if (Math.Abs(x - _edge) < Swing) return false;
            _way = Math.Sign(x - _edge);
            _edge = x;
            return false;
        }
        if ((x - _edge) * _way > 0) { _edge = x; return false; }
        if (Math.Abs(x - _edge) < Swing) return false;
        _way = -_way;
        _edge = x;
        _turns[_count++ % 3] = seconds;
        if (_count < 3 || seconds - _turns[_count % 3] > Window || seconds - _fired < Cooldown) return false;
        _fired = seconds;
        _count = 0;
        return true;
    }
}
