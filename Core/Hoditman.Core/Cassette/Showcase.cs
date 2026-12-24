using System;

namespace Hoditman.Core.Cassette;

/// <summary>
/// Витрина в «Темах»: одна кассета крупно, по соседке с боков, дальние не видны. Здесь только движение
/// (палец, бросок, доводка до целой кассеты) и перспектива; рисует каждая система сама.
/// </summary>
public sealed class Showcase
{
    /// <summary>Кусок картинки 720×1280 без чёрных полей, кассета лёжа: слева 28, сверху 2.</summary>
    public const double PictureWidth = 1148, PictureHeight = 716, PictureLeft = 28, PictureTop = 2;
    /// <summary>На сколько ширин кассеты нужно протащить палец, чтобы сменилась одна.</summary>
    public const double Stride = 0.527;

    private const double Depth = 0.573, Eye = 3.435, Tilt = 38 * Math.PI / 180, Spring = 14, Rubber = 0.35;

    private double _pull, _speed;
    private int? _goal;

    public int Count { get; private set; }
    /// <summary>Место витрины: 2.0 — ровно третья кассета, 2.5 — между третьей и четвёртой.</summary>
    public double At { get; private set; }
    /// <summary>Кассета, которая сейчас впереди (или к которой едем).</summary>
    public int Front => _goal ?? Whole(At);

    private int Whole(double at) => Math.Clamp((int)Math.Round(at), 0, Math.Max(0, Count - 1));

    public void Reset(int count, int front)
    {
        Count = count;
        _goal = null;
        _speed = 0;
        At = _pull = Whole(front);
    }

    /// <summary>Палец лёг: витрина замирает под ним.</summary>
    public void Grab()
    {
        _goal = null;
        _speed = 0;
        _pull = At;
    }

    /// <summary>Протащили на столько кассет (вперёд — плюс). За краем тянется туго.</summary>
    public void Drag(double cards)
    {
        _pull += cards;
        double last = Math.Max(0, Count - 1), inside = Math.Clamp(_pull, 0, last);
        At = inside + (_pull - inside) * Rubber;
    }

    /// <summary>Отпустили: доводка до ближайшей с учётом броска, за раз не дальше трёх.</summary>
    public void Release(double cardsPerSecond)
    {
        int near = Whole(At);
        _speed = cardsPerSecond;
        _goal = Math.Clamp(Whole(At + cardsPerSecond * 0.16), near - 3, near + 3);
    }

    public void Go(int index) => _goal = Whole(index);

    /// <summary>Шаг доводки (пружина без перелёта). false — стоим.</summary>
    public bool Step(double seconds)
    {
        if (_goal is not { } goal) return false;
        double off = At - goal, push = _speed + Spring * off, fade = Math.Exp(-Spring * seconds);
        At = goal + (off + push * seconds) * fade;
        _speed = (_speed - push * Spring * seconds) * fade;
        if (Math.Abs(At - goal) > 0.0008 || Math.Abs(_speed) > 0.01) return true;
        At = goal;
        _speed = 0;
        _goal = null;
        return false;
    }

    public readonly record struct Corner(double X, double Y, double Z);

    /// <summary>Углы (слева сверху и дальше по часовой) от середины витрины, y вниз; насколько видна и насколько освещена.</summary>
    public readonly record struct Card(Corner[] Corners, double Opacity, double Light);

    /// <summary>Расстояние от глаза до витрины при ширине кассеты <paramref name="width"/>.</summary>
    public static double EyeDistance(double width) => Eye * width;

    /// <param name="width">Ширина передней кассеты.</param>
    /// <param name="margin">Поле вокруг картинки (там тень).</param>
    public Card Place(int index, double width, double margin)
    {
        double d = index - At, far = Math.Abs(d), near = Math.Clamp(d, -1, 1);
        double x = Math.Clamp(d, -2, 2) * Stride * width, z = -far * Depth * width;
        double cos = Math.Cos(near * Tilt), sin = Math.Sin(near * Tilt);
        double w = width / 2 + margin, h = width * PictureHeight / PictureWidth / 2 + margin;
        Corner At3(double cx, double cy) => new(x + cx * cos, cy, z + cx * sin);
        return new(new[] { At3(-w, -h), At3(w, -h), At3(w, h), At3(-w, h) }, Math.Clamp(1 - (far - 1) / 0.6, 0, 1), 1 - 0.45 * Math.Min(far, 1));
    }

    /// <summary>Куда угол попадает на плоском экране.</summary>
    public static (double X, double Y) Project(Corner c, double width)
    {
        double k = Eye * width / (Eye * width - c.Z);
        return (c.X * k, c.Y * k);
    }

    /// <summary>Кого рисовать, от дальних к передней.</summary>
    public int[] Order()
    {
        var all = new System.Collections.Generic.List<int>();
        for (int i = 0; i < Count; i++) if (Math.Abs(i - At) < 1.6) all.Add(i);
        all.Sort((a, b) => Math.Abs(b - At).CompareTo(Math.Abs(a - At)));
        return all.ToArray();
    }
}
