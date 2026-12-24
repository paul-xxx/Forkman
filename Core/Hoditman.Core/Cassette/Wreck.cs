using System;
using System.Collections.Generic;

namespace Hoditman.Core.Cassette;

/// <summary>Винты корпуса: какие уже выкрутили. Порядок не важен; отвлеклись надолго — закручены снова.</summary>
public sealed class Screws
{
    private const double Reach = 62, Forget = 12_000;
    private readonly HashSet<int> _out = new();
    private CassetteKind _kind;
    private double _last;

    /// <summary>Места на холсте 720×1280. Лёжа — четыре угла и один посередине внизу.</summary>
    public static (double X, double Y)[] Places(CassetteKind kind)
    {
        var all = new List<(double, double)> { (31, 1219), (31, 142), (686, 1219), (686, 142) };
        if (kind != CassetteKind.BasfMaster) all.Add((kind == CassetteKind.BasfFutura ? 640 : 600, 683));      // у него на этом месте наклейка
        return all.ToArray();
    }

    public IReadOnlyCollection<int> Out => _out;

    /// <summary>Нажали в точке холста: null — мимо винтов, false — винт выкручен, true — это был последний.</summary>
    public bool? Tap(CassetteKind kind, double x, double y, double now)
    {
        Expire(kind, now);
        var places = Places(kind);
        for (int i = 0; i < places.Length; i++)
        {
            if (Math.Abs(x - places[i].X) > Reach || Math.Abs(y - places[i].Y) > Reach) continue;
            _out.Add(i);
            _last = now;
            if (_out.Count < places.Length) return false;
            _out.Clear();
            return true;
        }
        return null;
    }

    /// <summary>true — винты только что вернулись на место.</summary>
    public bool Expire(CassetteKind kind, double now)
    {
        if (_out.Count == 0 || (kind == _kind && now - _last < Forget)) { _kind = kind; return false; }
        _kind = kind;
        _out.Clear();
        return true;
    }
}

/// <summary>
/// Кассета развалилась: передняя половина уезжает вниз, катушки выпадают, подпрыгивают и ложатся на дно.
/// Всё — функция времени, поэтому сборка назад — тот же полёт задом наперёд.
/// </summary>
public static class Wreck
{
    public const double Length = 2.4;
    /// <summary>Середина на холсте и поворот в градусах.</summary>
    public readonly record struct Piece(double X, double Y, double Angle);

    private const double Gravity = 3400;

    /// <summary>Сколько пролетело тело, которому до дна <paramref name="far"/>: падает и дважды подпрыгивает.</summary>
    public static double Fall(double time, double far)
    {
        if (time <= 0 || far <= 0) return 0;
        double hit = Math.Sqrt(2 * far / Gravity);
        if (time < hit) return Gravity * time * time / 2;
        time -= hit;
        double speed = Gravity * hit;
        for (int i = 0; i < 3; i++)
        {
            speed *= 0.36;
            double air = 2 * speed / Gravity;
            if (time < air) return far - (speed * time - Gravity * time * time / 2);
            time -= air;
        }
        return far;
    }

    private static double Ease(double x) => (x = Math.Clamp(x, 0, 1)) * x * (3 - 2 * x);

    /// <param name="side">Кассета лежит на боку экрана: низ экрана — там, где у холста правый край.</param>
    public static Piece Front(double time, bool side)
    {
        double way = 0.5 * Gravity * 0.55 * time * time, turn = 26 * time * time;
        return side ? new(360 + way, 640, turn) : new(360, 640 + way, -turn);
    }

    /// <summary>Задняя половина остаётся, но слегка перекашивается.</summary>
    public static double Tilt(double time) => 2.2 * Ease(time / 0.5);

    public static (Piece Supply, Piece TakeUp) Reels(double time, bool side, double supply, double takeUp)
    {
        double t1 = time - 0.35, t2 = time - 0.5;
        if (side)
        {
            Piece One(double t, double y, double r, double shift)
            {
                double rolled = shift * Ease(t / 1.6);
                return new(OpenReels.CenterX + Fall(t, 712 - r - OpenReels.CenterX), y + rolled, rolled / r * 180 / Math.PI);
            }
            return (One(t1, OpenReels.SupplyY, supply, 46), One(t2, OpenReels.TakeUpY, takeUp, -70));
        }
        // стоя катушки одна над другой: нижняя ложится на дно, верхняя скатывается на неё сбоку
        double x1 = OpenReels.CenterX + (supply + 8 - OpenReels.CenterX) * Ease(t1 / 1.2), x2 = OpenReels.CenterX + (712 - takeUp - OpenReels.CenterX) * Ease(t2 / 1.2);
        double floor1 = 1244 - supply, apart = 712 - takeUp - supply - 8, sum = supply + takeUp;
        double floor2 = Math.Min(1244 - takeUp, apart >= sum ? 1244 - takeUp : floor1 - Math.Sqrt(sum * sum - apart * apart));
        return (new(x1, OpenReels.SupplyY + Fall(t1, floor1 - OpenReels.SupplyY), (x1 - OpenReels.CenterX) / supply * 180 / Math.PI),
                new(x2, OpenReels.TakeUpY + Fall(t2, floor2 - OpenReels.TakeUpY), (x2 - OpenReels.CenterX) / takeUp * 180 / Math.PI));
    }

    /// <summary>Размотавшаяся лента между катушками.</summary>
    public static (double X, double Y)[] Tape(double time, Piece from, Piece to, double supply, double takeUp)
    {
        double loose = Ease((time - 0.4) / 1.4);
        var points = new (double, double)[90];
        double dx = to.X - from.X, dy = to.Y - from.Y, length = Math.Max(1, Math.Sqrt(dx * dx + dy * dy)), nx = -dy / length, ny = dx / length;
        for (int i = 0; i < points.Length; i++)
        {
            double u = i / (points.Length - 1.0), hold = Math.Sin(Math.PI * u);
            double across = (supply + (takeUp - supply) * u) * 0.98 * (1 - 0.45 * loose * hold) + loose * hold * 74 * Math.Sin(u * 19), along = loose * hold * 58 * Math.Cos(u * 19);
            points[i] = (Math.Clamp(from.X + dx * u - nx * across + dx / length * along, 6, 714), Math.Clamp(from.Y + dy * u - ny * across + dy / length * along, 108, 1248));
        }
        return points;
    }
}
