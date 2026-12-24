using System;
using System.Collections.Generic;

namespace Hoditman.Core.Cassette;

/// <summary>
/// Кассета с прозрачным окном: видны мотки плёнки, катушки и сама лента. Экран рисует её слоями: задний пластик,
/// мотки, лента, катушки, корпус с вырезом и надписями. Здесь — геометрия (холст 720×1280, кассета стоит на боку)
/// и движение: моток убывает слева и растёт справа, скорость ленты постоянна, поэтому полный моток крутится
/// медленнее пустого. Придержали катушку — с одной стороны лента натягивается, с другой собирается петлями.
/// </summary>
public sealed class OpenReels
{
    /// <summary>Середины катушек: подающая (слева у лежачей кассеты, внизу у стоячей) и приёмная.</summary>
    public const double CenterX = 321, SupplyY = 1280 - 360, TakeUpY = 1280 - 834;
    public const double HubRadius = 122;
    /// <summary>Картинка мотка шире самого мотка: вокруг мягкая тень.</summary>
    public const double PackSpread = 1.07;

    /// <summary>Чем отличаются прозрачные кассеты: радиус полного мотка, катушки (подающая и приёмная), размер их картинки, лента.</summary>
    private sealed record Look(double Full, string Supply, string TakeUp, double Size = 288, string Pack = "samsung_pack");

    private static Look? Of(CassetteKind kind) => kind switch
    {
        CassetteKind.EcpExtra => new(240, "ecp_hub", "ecp_hub", Pack: "ecp_pack"),
        CassetteKind.EcpUf => new(262, "ecp_hub_red", "ecp_hub_red", Pack: "ecp_pack"),
        CassetteKind.EcpGreen => new(262, "ecp_hub", "ecp_hub", Pack: "ecp_pack"),
        CassetteKind.EcpUltra => new(218, "ecp_hub", "ecp_hub", Pack: "ecp_pack"),
        CassetteKind.SamsungSuper or CassetteKind.SamsungMd or CassetteKind.SamsungSqx => new(262, "ecp_hub", "ecp_hub"),
        CassetteKind.BasfN4 => new(262, "hub_n4", "hub_n4"),
        CassetteKind.BasfFutura => new(250, "hub_yellow", "hub_blue"),
        CassetteKind.BasfMaster => new(216, "reel_metal", "reel_metal", 512),            // металлические бобины
        CassetteKind.KenwoodC50 => new(216, "reel_kenwood", "reel_kenwood", 512),
        _ => null
    };

    public static bool Has(CassetteKind kind) => Of(kind) is not null;

    // Слой — пара файлов: имя + «.jpg» (цвет) и имя + «_a.png» (прозрачность).
    public static string Back(CassetteKind kind) => "cassette/layers/" + CassetteChoice.FileName(kind) + "_back";
    public static string Front(CassetteKind kind) => "cassette/layers/" + CassetteChoice.FileName(kind) + "_front";
    public static string Hub(CassetteKind kind, bool takeUp) => "cassette/layers/" + (takeUp ? Of(kind)?.TakeUp : Of(kind)?.Supply);
    /// <summary>Обычное железо — коричневая лента, хром и металл — почти чёрная.</summary>
    public static string Pack(CassetteKind kind) => "cassette/layers/" + (Of(kind)?.Pack ?? (Brown(kind) ? "ecp_pack" : "samsung_pack"));
    public static double HubSize(CassetteKind kind) => Of(kind)?.Size ?? 288;
    public static double FullRadius(CassetteKind kind) => Of(kind)?.Full ?? 262;

    /// <summary>
    /// Закрытая кассета: мотки видны только в окошке между катушками. Прямоугольник окошка на холсте и скругление его углов;
    /// слои «window_…»: сетка за плёнкой и стекло со шкалой.
    /// </summary>
    public static (RectI Frame, double Corner, string Back, string Front) Window(CassetteKind kind)
    {
        string style = CassetteChoice.ReelStyle(kind), name = "cassette/layers/window_" + style;
        var (frame, corner) = style switch
        {
            "chf" => (new RectI(257, 538, 396, 825), 0.0),
            "metal_master" => (new RectI(303, 548, 350, 813), 23.5),
            _ => (new RectI(258, 545, 397, 819), 0.0)
        };
        return (frame, corner, name + "_back", name + "_front");
    }

    private static bool Brown(CassetteKind kind) => kind is CassetteKind.Chf or CassetteKind.Bhf or CassetteKind.Ahf or CassetteKind.Jhf
        or CassetteKind.PioneerN1a or CassetteKind.PioneerN2a or CassetteKind.PioneerN3a or CassetteKind.KenwoodNd or CassetteKind.KenwoodN;

    /// <summary>Радиусы мотков, когда сыграна доля <paramref name="played"/> (0…1). Площадь плёнки постоянна.</summary>
    public static (double Supply, double TakeUp) Packs(CassetteKind kind, double played)
    {
        double p = double.IsFinite(played) ? Math.Clamp(played, 0, 1) : 0, hub = HubRadius * HubRadius, full = FullRadius(kind) * FullRadius(kind);
        return (Math.Sqrt(full - p * (full - hub)), Math.Sqrt(hub + p * (full - hub)));
    }

    /// <summary>Какая катушка под точкой холста: true — приёмная, false — подающая, null — мимо.</summary>
    public static bool? At(CassetteKind kind, double x, double y)
    {
        double reach = Math.Max(HubRadius + 30, HubSize(kind) / 2 - 20);
        double Far(double center) => Math.Sqrt((x - CenterX) * (x - CenterX) + (y - center) * (y - center));
        double take = Far(TakeUpY), supply = Far(SupplyY);
        return Math.Min(take, supply) > reach ? null : take < supply;
    }

    // ─── движение ────────────────────────────────────────────────────────────
    /// <summary>Сколько оборотов делает наполовину намотанный моток, если провести ползунок через весь трек.</summary>
    public const double ScrubTurns = 16;

    private double _last = double.NaN, _clock, _speed = 1, _lag, _scrubSpeed;
    private bool _chewing, _held, _heldTakeUp;
    // 0…1: насколько лента с каждой стороны провисла и насколько натянута
    private double _slackSupply, _slackTakeUp, _tightSupply, _tightTakeUp;

    /// <summary>Углы катушек, градусы, против часовой стрелки.</summary>
    public double SupplyAngle { get; private set; } = 20;
    public double TakeUpAngle { get; private set; } = 65;
    public double Slack => Math.Max(_slackSupply, _slackTakeUp);

    /// <summary>Что сейчас с лентой, перед каждым кадром.</summary>
    /// <param name="speed">Скорость ленты: 1 — как надо.</param>
    /// <param name="lag">Сколько секунд ленты набралось у придержанной катушки.</param>
    /// <param name="heldTakeUp">Какую катушку держат: приёмную, подающую или никакую.</param>
    public void Sense(double speed, double lag, bool chewing, bool? heldTakeUp)
    {
        (_speed, _lag, _chewing, _held) = (speed, Math.Max(0, lag), chewing, heldTakeUp is not null);
        if (heldTakeUp is { } side) _heldTakeUp = side;
    }

    /// <summary>Сдвинуть катушки на прошедшее время. Порванная плёнка: подающая стоит, приёмная крутится вхолостую.</summary>
    public void Advance(double nowMillis, ReelAnimator animator, CassetteKind kind, double played, bool torn)
    {
        double passed = Tick(nowMillis);
        if (!animator.IsRunning || animator.DurationMillisPerFrame <= 0) return;
        // катушка под пальцем почти встаёт, вторая идёт за лентой
        double held = _speed < 1 ? Math.Max(0, 1 - (1 - _speed) * 3) : Math.Max(1 + (_speed - 1) * 4, animator.Rate), free = _speed < 1 ? 1 - (1 - _speed) * 1.2 : held;
        double supplyRate = _held && _heldTakeUp ? free : held, takeUpRate = torn ? 1 : _held && !_heldTakeUp ? free : held;
        double turn = 360 * passed / animator.DurationMillisPerTurn * (animator.IsReversed ? -1 : 1), middle = Packs(kind, 0.5).Supply;
        var (supply, takeUp) = Packs(kind, played);
        if (!torn) SupplyAngle = (SupplyAngle + turn * supplyRate * middle / supply) % 360;
        TakeUpAngle = (TakeUpAngle + turn * takeUpRate * middle / takeUp) % 360;
    }

    /// <summary>Ползунок перемотки: катушки повёрнуты строго по нему, вперёд и назад.</summary>
    public void Scrub(double nowMillis, CassetteKind kind, double from, double to)
    {
        double passed = Math.Max(1, Tick(nowMillis));
        var (a, b) = (Turned(kind, from), Turned(kind, to));
        SupplyAngle = (SupplyAngle + b.Supply - a.Supply) % 360;
        TakeUpAngle = (TakeUpAngle + b.TakeUp - a.TakeUp) % 360;
        // тянет та катушка, на которую мотают; резко дёрнули обратно — лента успевает провиснуть
        double speed = (to - from) / passed * 1000, jerk = speed - _scrubSpeed;
        _scrubSpeed = speed;
        _tightSupply = Math.Max(_tightSupply, Math.Clamp(speed * 1.5, 0, 1));
        _tightTakeUp = Math.Max(_tightTakeUp, Math.Clamp(-speed * 1.5, 0, 1));
        _slackSupply = Math.Clamp(_slackSupply + Math.Max(0, -jerk) * 0.35, 0, 0.8);
        _slackTakeUp = Math.Clamp(_slackTakeUp + Math.Max(0, jerk) * 0.35, 0, 0.8);
    }

    /// <summary>Угол поворота катушек от начала трека до доли <paramref name="played"/>: интеграл скорости ленты по меняющемуся радиусу.</summary>
    public static (double Supply, double TakeUp) Turned(CassetteKind kind, double played)
    {
        double full = FullRadius(kind), middle = Packs(kind, 0.5).Supply;
        double k = 360 * ScrubTurns * middle * 2 / (full * full - HubRadius * HubRadius);
        var (supply, takeUp) = Packs(kind, played);
        return (k * (full - supply), k * (takeUp - HubRadius));
    }

    /// <summary>Ползунок держат на месте: катушки стоят, лента успокаивается.</summary>
    public void Settle(double nowMillis)
    {
        Tick(nowMillis);
        _scrubSpeed = 0;
    }

    private double Tick(double nowMillis)
    {
        double passed = double.IsNaN(_last) ? 0 : Math.Clamp(nowMillis - _last, 0, 100);
        _last = nowMillis;
        _clock += passed / 1000;
        double pull = Math.Clamp((1 - _speed) / 0.32, 0, 1), gathered = Math.Min(1, 1 - Math.Exp(-4 * _lag));
        if (_chewing) gathered = Math.Max(gathered, 0.75);
        bool supplyHeld = _held && !_heldTakeUp;
        // держат приёмную: вал подаёт ленту, а мотать её некому. Держат подающую: лента тянется, вытянутое собирается справа
        Follow(ref _tightSupply, supplyHeld ? pull : pull * 0.8, passed, 90);
        Follow(ref _slackTakeUp, gathered * (supplyHeld ? 0.55 : 1), passed, 120);
        Follow(ref _slackSupply, 0, passed, 160);
        Follow(ref _tightTakeUp, 0, passed, 120);
        return passed;
    }

    private static void Follow(ref double value, double target, double passed, double millis)
        => value += (target - value) * (1 - Math.Exp(-passed / millis));

    // ─── лента ───────────────────────────────────────────────────────────────
    /// <summary>Толщина ленты с ребра, в точках холста: волосок.</summary>
    public const float TapeWidth = 1.05f;
    public static uint TapeColor(CassetteKind kind) => Of(kind)?.Pack == "ecp_pack" ? 0xFF60483E : 0xFF4A4A52;

    // направляющие ролики по нижним углам лежачей кассеты
    private const double RollerSupplyY = 1280 - 112, RollerTakeUpY = 1280 - 1092, RollerX = 640, RollerRadius = 43;

    /// <summary>
    /// Лента точками: плавно сходит с подающего мотка, огибает ролик, идёт вдоль головок ко второму и ложится на
    /// приёмный моток. У порванной — два хвоста: один висит, другой хлопает на крутящейся катушке.
    /// </summary>
    public List<(double X, double Y)[]> Strands(CassetteKind kind, double played, bool torn)
    {
        var (supply, takeUp) = Packs(kind, played);
        if (torn) return new() { Tail(supply), Flap(takeUp) };
        var down = Side(SupplyY, supply, RollerSupplyY, 1, _slackSupply, _tightSupply, 0);
        var up = Side(TakeUpY, takeUp, RollerTakeUpY, -1, _slackTakeUp, _tightTakeUp, 1.9);
        up.Reverse();
        down.AddRange(up);
        return new() { down.ToArray() };
    }

    /// <summary>Одна сторона: последний виток мотка, свободный отрезок, дуга по ролику до самого низа.</summary>
    /// <param name="outward">Куда по Y наружу от середины кассеты: +1 у подающей стороны, −1 у приёмной.</param>
    private List<(double X, double Y)> Side(double y, double radius, double rollerY, int outward, double slack, double tight, double phase)
    {
        double dx = RollerX - CenterX, dy = (rollerY - y) * outward;
        // нормаль внешней касательной: обе окружности лежат по одну сторону от ленты
        double normal = Math.Atan2(dy, dx) + Math.Acos((radius - RollerRadius) / Math.Sqrt(dx * dx + dy * dy)), nx = Math.Cos(normal), ny = Math.Sin(normal);
        var points = new List<(double X, double Y)>(120);
        for (int i = 14; i > 0; i--)
        {
            double a = normal + 1.4 * i / 14;                      // лента ещё лежит на мотке: сходит с него без угла
            points.Add((CenterX + radius * Math.Cos(a), y + outward * radius * Math.Sin(a)));
        }
        double ax = radius * nx, ay = radius * ny, bx = dx + RollerRadius * nx, by = dy + RollerRadius * ny, length = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        double ux = (bx - ax) / length, uy = (by - ay) / length;
        // лишняя лента: кубическая кривая, рычаги которой растут вместе с провисом; когда они перекрещиваются, выходит круглая петля
        double reach = 1.0 / 3 + 0.5 * slack + 1.35 * slack * slack * slack, deep = 128 * slack, sway = 0.12 * Math.Sin(_clock * 1.7 + phase);
        const int steps = 72;
        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps, hump = Math.Sin(Math.PI * t), ease = hump * hump;
            // спокойная лента чуть прогнута и дышит, натянутая — струна и дрожит, лишняя собирается волнами и петлями
            double inward = 2.4 * hump * (1 - tight) * (0.8 + 0.2 * Math.Sin(_clock * 4.1 + phase)) + tight * 0.8 * Math.Sin(3 * Math.PI * t) * Math.Sin(_clock * 71 + phase);
            double s = 1 - t, first = 3 * s * s * t, second = 3 * s * t * t;
            inward += first * deep * (1 + sway) + second * deep * (1 - sway);
            double along = length * (first * reach + second * (1 - reach) + t * t * t - t);
            points.Add((CenterX + ax + ux * (length * t + along) - nx * inward, y + outward * (ay + uy * (length * t + along) - ny * inward)));
        }
        for (int i = 1; i <= 8; i++)
        {
            double a = normal * (8 - i) / 8;
            points.Add((RollerX + RollerRadius * Math.Cos(a), rollerY + outward * RollerRadius * Math.Sin(a)));
        }
        return points;
    }

    /// <summary>Оборванный конец подающей стороны свисает с мотка и покачивается.</summary>
    private (double X, double Y)[] Tail(double radius)
    {
        var points = new (double X, double Y)[34];
        const double normal = 1.75;
        for (int i = 0; i < 12; i++) { double a = normal + 1.2 * (12 - i) / 12; points[i] = (CenterX + radius * Math.Cos(a), SupplyY + radius * Math.Sin(a)); }
        for (int i = 12; i < points.Length; i++)
        {
            double t = (i - 12) / 21.0, s = 150 * t, bend = 34 * t * t * Math.Sin(2.6 * t + 0.25 * Math.Sin(_clock * 1.9)) + 5 * t * Math.Sin(_clock * 2.4 + 3 * t);
            points[i] = (CenterX + radius * Math.Cos(normal) + s * Math.Sin(normal) - bend * Math.Cos(normal), SupplyY + radius * Math.Sin(normal) - s * Math.Cos(normal) - bend * Math.Sin(normal));
        }
        return points;
    }

    /// <summary>Конец на приёмной катушке: торчит назад по ходу вращения и хлопает.</summary>
    private (double X, double Y)[] Flap(double radius)
    {
        var points = new (double X, double Y)[24];
        for (int i = 0; i < points.Length; i++)
        {
            double t = (double)i / (points.Length - 1), a = (-TakeUpAngle + 62 * t) * Math.PI / 180, r = radius + 30 * t * t * (1 + 0.35 * Math.Sin(_clock * 17));
            points[i] = (CenterX + r * Math.Cos(a), TakeUpY + r * Math.Sin(a));
        }
        return points;
    }
}
