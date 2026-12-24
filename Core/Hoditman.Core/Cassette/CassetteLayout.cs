using System;

namespace Hoditman.Core.Cassette;

/// <summary>Прямоугольник в системе координат экрана кассеты (720×1280).</summary>
public readonly record struct RectI(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>Куда и каким кеглем писать текст на наклейке (порт CassetteTapeTitle*DataParts).</summary>
public sealed record CassetteTextModel(RectI Frame, int? TitleBaseline, int? ArtistBaseline, float TextSize)
{
    /// <summary>Цвет надписи, ARGB: на светлой наклейке почти чёрный, на тёмной — светлый.</summary>
    public uint Color { get; init; } = 0xFF141414;
}

/// <summary>
/// Геометрия экрана кассеты — все числа сняты с байткода CassetteTape*Parts
/// (совпадают в сборке NW-A100 из прошивки и в NW-A300 v3.0.4).
/// </summary>
public static class CassetteLayout
{
    public const int CanvasWidth = 720;
    public const int CanvasHeight = 1280;

    public static readonly RectI BodyFrame = new(0, 0, 720, 1280);

    /// <summary>Катушки: картинка 175×792 в точке (240, 286).</summary>
    public static readonly RectI ReelFrame = new(240, 286, 415, 1078);
    public const int ReelFrameWidth = 175;
    public const int ReelFrameHeight = 792;

    public const int FrameCount = 57;

    /// <summary>Текст повёрнут на −90°, шрифт Medium (font_weight_Me = 500).</summary>
    public const float TextRotationDegrees = -90f;
    public const int TextFontWeight = 500;

    public static readonly CassetteTextModel Metal =
        new(new RectI(66, 211, 174, 1091), 41, 97, 40f);

    public static readonly CassetteTextModel Other =
        new(new RectI(114, 201, 222, 1161), 41, 95, 40f);

    public static readonly CassetteTextModel Ucx =
        new(new RectI(120, 216, 206, 1148), 33, 81, 31.5f);

    /// <summary>Metal Master: только название, без исполнителя.</summary>
    public static readonly CassetteTextModel MetalMaster =
        new(new RectI(108, 558, 159, 1170), 41, null, 40f);

    /// <summary>BASF: тёмная наклейка, две строки между названием кассеты и окном.</summary>
    public static readonly CassetteTextModel Basf =
        new(new RectI(145, 200, 235, 1160), 41, 79, 31.5f) { Color = 0xFFE9E4D6 };

    public static CassetteTextModel TextModelFor(CassetteKind kind) => CassetteChoice.TextStyle(kind) switch
    {
        "metal_master" => MetalMaster,
        "metal" => Metal,
        "ucx" => Ucx,
        "basf" => Basf,
        _ => Other
    };

    /// <summary>Подстановка вместо пустого названия: @string/ID500008.</summary>
    public const string UnknownTitle = "Unknown";
}

public enum PlayState { Paused, Playing, FastForward, Rewind, PausedFF, PausedRewind }

/// <summary>
/// Порт CassetteTapeAxisAnimator + CassetteTapeAxis: 57 кадров = полный оборот,
/// play 3000 мс/оборот, перемотка 1000 мс (назад — в обратную сторону), пауза — стоп.
/// </summary>
public sealed class ReelAnimator
{
    public const int FrameCount = CassetteLayout.FrameCount;

    private double _previousFrameTimeMillis;

    public int Level { get; private set; }
    public bool IsRunning { get; private set; }
    public bool IsReversed { get; private set; }
    public double DurationMillisPerFrame { get; private set; }
    /// <summary>Множитель скорости поверх состояния: палец тормозит катушку, мотор подтягивает. Меняется без рывка.</summary>
    public double Rate { get; set; } = 1;

    /// <summary>Сколько миллисекунд длится полный оборот в текущем состоянии.</summary>
    public double DurationMillisPerTurn => DurationMillisPerFrame * FrameCount;

    public void SetState(PlayState state)
    {
        switch (state)
        {
            case PlayState.Playing:
                Start(3000, reversed: false);
                break;
            case PlayState.FastForward:
            case PlayState.PausedFF:
                Start(1000, reversed: false);
                break;
            case PlayState.Rewind:
            case PlayState.PausedRewind:
                Start(1000, reversed: true);
                break;
            default:
                Stop();
                break;
        }
    }

    public void Start(double durationMillis, bool reversed)
    {
        IsRunning = true;
        IsReversed = reversed;
        DurationMillisPerFrame = durationMillis / FrameCount;
        _previousFrameTimeMillis = Now;
    }

    public void Stop()
    {
        IsRunning = false;
        _previousFrameTimeMillis = Now;
    }

    /// <summary>Продвигает кадр по времени; возвращает true, если кадр изменился.</summary>
    /// <summary>Сброс на первый кадр (при смене трека).</summary>
    public void Reset()
    {
        Level = 0;
        _previousFrameTimeMillis = Now;
    }

    public bool Advance(double nowMillis)
    {
        if (!IsRunning) { _previousFrameTimeMillis = nowMillis; return false; }
        double elapsed = nowMillis - _previousFrameTimeMillis;
        if (elapsed < 0) { _previousFrameTimeMillis = nowMillis; return false; }

        double perFrame = DurationMillisPerFrame / Math.Max(1e-3, Rate);
        if (Rate < 0.02) { _previousFrameTimeMillis = nowMillis; return false; }
        int frames = (int)(elapsed / perFrame);
        if (frames <= 0) return false;

        int next = IsReversed
            ? Mod(Level - frames, FrameCount)
            : Mod(Level + frames, FrameCount);
        _previousFrameTimeMillis += frames * perFrame;

        bool changed = next != Level;
        Level = next;
        return changed;
    }

    /// <summary>
    /// Порт calculateCurrentFrame(int): уровень без смещения по времени (нужен для тестов).
    /// </summary>
    public static int FrameAfter(int level, int frames, bool reversed)
        => reversed ? Mod(level - frames, FrameCount) : Mod(level + frames, FrameCount);

    private static int Mod(int value, int m)
    {
        int r = value % m;
        return r < 0 ? r + m : r;
    }

    /// <summary>Монотонное время в миллисекундах (в приложении сюда подставляется uptimeMillis).</summary>
    public static double Now => Environment.TickCount64;

    /// <summary>Сколько градусов поворачивается катушка за один кадр.</summary>
    public const double DegreesPerFrame = 360.0 / FrameCount; // ≈ 6.3158°

    /// <summary>У катушки три спицы, поэтому визуально картинка повторяется каждые 19 кадров.</summary>
    public const int FramesPerVisiblePeriod = FrameCount / 3; // 19
}
