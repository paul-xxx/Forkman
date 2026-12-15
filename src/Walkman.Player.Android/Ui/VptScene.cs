using System;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Walkman.Core.Sound;

using Path = Android.Graphics.Path;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// Изометрические сцены VPT — перенос VptScene.cs Windows-плеера (холст 320×200, рисуется кодом):
/// Выкл — колонки крест-накрест, Студия — колонки и диван, Клуб — сцена с неоном и прожекторами,
/// Концертный зал — колонны и ряды кресел.
/// </summary>
public static class VptScene
{
    public const float W = 320, H = 200;
    private const float C30 = 0.8660254f, S30 = 0.5f;

    public static string Name(VptMode m) => m switch
    {
        VptMode.Studio => Tr.S(Resource.String.vpt_studio),
        VptMode.Club => Tr.S(Resource.String.vpt_club),
        VptMode.Hall => Tr.S(Resource.String.vpt_hall),
        _ => Tr.S(Resource.String.vpt_off)
    };

    public static string Description(VptMode m) => m switch
    {
        VptMode.Studio => Tr.S(Resource.String.vpt_studio_desc),
        VptMode.Club => Tr.S(Resource.String.vpt_club_desc),
        VptMode.Hall => Tr.S(Resource.String.vpt_hall_desc),
        _ => Tr.S(Resource.String.vpt_off_desc)
    };

    /// <summary>Порядок страниц как в add-on: Выкл, Студия, Клуб, Зал.</summary>
    public static readonly VptMode[] Pages = { VptMode.Off, VptMode.Studio, VptMode.Club, VptMode.Hall };

    private sealed class Iso
    {
        public float Cx, Cy, Scale;
        public PointF P(double x, double y, double z) =>
            new((float)(Cx + (x - y) * C30 * Scale), (float)(Cy + (x + y) * S30 * Scale - z * Scale));
    }

    private static readonly Paint FillPaint = new(PaintFlags.AntiAlias);
    private static readonly Paint StrokePaint = new(PaintFlags.AntiAlias);

    private static Color Rgb(int r, int g, int b) => Color.Argb(255, r, g, b);

    private static Color Shade(Color c, double k) =>
        Color.Argb(c.A, (int)Math.Clamp(c.R * k, 0, 255), (int)Math.Clamp(c.G * k, 0, 255), (int)Math.Clamp(c.B * k, 0, 255));

    private static void Poly(Canvas cv, Color c, params PointF[] p)
    {
        using var path = new Path();
        path.MoveTo(p[0].X, p[0].Y);
        for (int i = 1; i < p.Length; i++) path.LineTo(p[i].X, p[i].Y);
        path.Close();
        FillPaint.SetShader(null);
        FillPaint.SetStyle(Paint.Style.Fill);
        FillPaint.Color = c;
        cv.DrawPath(path, FillPaint);
    }

    private static void Box(Canvas cv, Iso iso, double x, double y, double z, double w, double d, double h, Color c)
    {
        Poly(cv, Shade(c, 0.78), iso.P(x, y + d, z), iso.P(x + w, y + d, z), iso.P(x + w, y + d, z + h), iso.P(x, y + d, z + h));
        Poly(cv, Shade(c, 0.55), iso.P(x + w, y, z), iso.P(x + w, y + d, z), iso.P(x + w, y + d, z + h), iso.P(x + w, y, z + h));
        Poly(cv, c, iso.P(x, y, z + h), iso.P(x + w, y, z + h), iso.P(x + w, y + d, z + h), iso.P(x, y + d, z + h));
    }

    private static void Floor(Canvas cv, Iso iso, double x0, double y0, double x1, double y1, Color c) =>
        Poly(cv, c, iso.P(x0, y0, 0), iso.P(x1, y0, 0), iso.P(x1, y1, 0), iso.P(x0, y1, 0));

    private static void Speaker(Canvas cv, Iso iso, double x, double y)
    {
        const double w = 0.55, d = 0.55, h = 1.9;
        Box(cv, iso, x, y, 0, w, d, h, Rgb(0xE4, 0xE9, 0xEE));
        StrokePaint.SetStyle(Paint.Style.Stroke);
        StrokePaint.StrokeWidth = 2.2f;
        StrokePaint.Color = Rgb(0x4A, 0x55, 0x60);
        for (int i = 0; i < 3; i++)
        {
            double z = h * (0.78 - i * 0.26);
            var c = iso.P(x + w / 2, y + d, z);
            float r = 0.13f * iso.Scale;
            cv.DrawOval(new RectF(c.X - r * 0.62f, c.Y - r, c.X + r * 0.62f, c.Y + r), StrokePaint);
        }
    }

    private static void Glow(Canvas cv, Color c, float cx, float cy, float r)
    {
        FillPaint.SetStyle(Paint.Style.Fill);
        FillPaint.SetShader(new RadialGradient(cx, cy, r, Color.Argb(150, c.R, c.G, c.B), Color.Argb(0, c.R, c.G, c.B),
                                               Shader.TileMode.Clamp!));
        cv.DrawRect(0, 0, W, H, FillPaint);
        FillPaint.SetShader(null);
    }

    private static void Line(Canvas cv, Color c, float width, PointF a, PointF b)
    {
        StrokePaint.SetStyle(Paint.Style.Stroke);
        StrokePaint.StrokeWidth = width;
        StrokePaint.Color = c;
        cv.DrawLine(a.X, a.Y, b.X, b.Y, StrokePaint);
    }

    private static void Dot(Canvas cv, Color c, float x, float y, float rx, float ry)
    {
        FillPaint.SetShader(null);
        FillPaint.SetStyle(Paint.Style.Fill);
        FillPaint.Color = c;
        cv.DrawOval(new RectF(x - rx, y - ry, x + rx, y + ry), FillPaint);
    }

    /// <summary>Рисует сцену в координатах 320×200 (масштаб задаёт вызывающий).</summary>
    public static void Draw(Canvas cv, VptMode mode)
    {
        cv.Save();
        cv.ClipRect(0, 0, W, H);
        FillPaint.SetShader(null);
        FillPaint.Color = Color.Black;
        cv.DrawRect(0, 0, W, H, FillPaint);
        var iso = new Iso { Cx = W / 2, Cy = 52, Scale = 30 };
        switch (mode)
        {
            case VptMode.Studio:
            {
                Glow(cv, Rgb(0x1D, 0x5B, 0x78), W / 2, 92, 120);
                Floor(cv, iso, -0.3, -0.3, 4.4, 4.4, Rgb(0x1A, 0x27, 0x30));
                Speaker(cv, iso, 0.2, 2.6);
                Speaker(cv, iso, 2.6, 0.2);
                var red = Rgb(0xE2, 0x2B, 0x3A);
                Box(cv, iso, 2.0, 2.0, 0, 1.0, 2.2, 0.5, red);
                Box(cv, iso, 2.0, 2.0, 0.5, 0.35, 2.2, 0.55, Shade(red, 0.9));
                Box(cv, iso, 2.35, 2.0, 0, 1.1, 0.35, 0.8, red);
                Box(cv, iso, 2.35, 2.35, 0, 1.1, 1.5, 0.5, Shade(red, 1.08));
                Box(cv, iso, 2.35, 3.85, 0, 1.1, 0.35, 0.8, red);
                break;
            }
            case VptMode.Club:
            {
                Poly(cv, Color.Argb(200, 0x13, 0x5E, 0x70), new PointF(70, 10), new PointF(48, 168), new PointF(150, 140));
                Poly(cv, Color.Argb(200, 0x5E, 0x1B, 0x63), new PointF(250, 10), new PointF(272, 168), new PointF(170, 140));
                Floor(cv, iso, -0.3, -0.3, 4.6, 4.6, Rgb(0x1C, 0x29, 0x31));
                Speaker(cv, iso, 0.1, 2.9);
                Speaker(cv, iso, 2.9, 0.1);
                Box(cv, iso, 1.2, 1.2, 0, 2.0, 2.0, 0.95, Rgb(0x7A, 0x60, 0x82));
                foreach (var (a, b) in new[] { (1.75, 1.75), (2.55, 2.55) })
                {
                    var p = iso.P(a, b, 0.95);
                    Dot(cv, Rgb(0x14, 0x0F, 0x18), p.X, p.Y, 9, 5);
                }
                var p0 = iso.P(1.2, 3.2, 0.62); var p1 = iso.P(3.2, 3.2, 0.62); var p2 = iso.P(3.2, 1.2, 0.62);
                Line(cv, Rgb(0x2E, 0xE6, 0xF0), 2.6f, p0, p1);
                Line(cv, Rgb(0xF0, 0x5A, 0xD8), 2.6f, p1, p2);
                for (int i = 0; i < 7; i++)
                {
                    double t = i / 6.0;
                    var p = iso.P(3.9 - 0.15 * (i % 2), 0.4 + t * 3.6, 0);
                    Dot(cv, i % 2 == 0 ? Rgb(0x3E, 0x7C, 0x98) : Rgb(0x9A, 0x4F, 0x98),
                        p.X - 6 + 3 * (i % 2), p.Y + 8 + 6 * (i % 2), 6.5f, 6.5f);
                }
                break;
            }
            case VptMode.Hall:
            {
                iso = new Iso { Cx = W / 2, Cy = 78, Scale = 23 };
                Floor(cv, iso, -0.2, -0.2, 5.2, 5.2, Rgb(0x4F, 0x23, 0x1C));
                Floor(cv, iso, 0.2, 0.2, 4.0, 4.0, Rgb(0x9C, 0x62, 0x3E));
                var col = Rgb(0xD9, 0xA9, 0x72);
                for (int i = 0; i < 5; i++)
                    Box(cv, iso, 0.35 + i * 0.75, 0.35, 0, 0.42, 0.42, 3.0 - i * 0.18, col);
                var seat = Rgb(0xE0, 0x3A, 0x4A);
                for (int row = 0; row < 3; row++)
                    for (int k = 0; k < 5; k++)
                        Box(cv, iso, 1.5 + k * 0.72, 3.0 + row * 0.62, 0, 0.55, 0.48, 0.38, Shade(seat, 1 - row * 0.06));
                break;
            }
            default:
            {
                Glow(cv, Rgb(0x1D, 0x3C, 0x4E), W / 2, 100, 110);
                var isoOff = new Iso { Cx = W / 2, Cy = 40, Scale = 30 };
                Speaker(cv, isoOff, 0.4, 2.9);
                Speaker(cv, isoOff, 2.9, 0.4);
                StrokePaint.StrokeCap = Paint.Cap.Butt;
                Line(cv, Rgb(0x8E, 0x93, 0x99), 4.5f, new PointF(108, 52), new PointF(212, 150));
                Line(cv, Rgb(0x8E, 0x93, 0x99), 4.5f, new PointF(212, 52), new PointF(108, 150));
                break;
            }
        }
        cv.Restore();
    }
}

/// <summary>Вид со сценой VPT: вписывает холст 320×200 по ширине, скругление 10.</summary>
public sealed class VptSceneView : View
{
    private VptMode _mode;
    private readonly Path _clip = new();

    public VptSceneView(Context context) : base(context) { }

    public VptMode Mode
    {
        get => _mode;
        set { _mode = value; Invalidate(); }
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float scale = Math.Min(Width / VptScene.W, Height / VptScene.H);
        float ox = (Width - VptScene.W * scale) / 2f, oy = (Height - VptScene.H * scale) / 2f;
        _clip.Reset();
        _clip.AddRoundRect(new RectF(ox, oy, ox + VptScene.W * scale, oy + VptScene.H * scale), Skin.Dp(10), Skin.Dp(10),
                           Path.Direction.Cw!);
        canvas.Save();
        canvas.ClipPath(_clip);
        canvas.Translate(ox, oy);
        canvas.Scale(scale, scale);
        VptScene.Draw(canvas, _mode);
        canvas.Restore();
    }
}
