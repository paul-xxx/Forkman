using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Walkman.Core.Sound;

namespace Walkman.Player.Win;

/// <summary>
/// Изометрические сцены VPT — как в окне выбора add-on sony-equializer (`VptSceneView`, рисуется
/// кодом, без картинок): Выкл — колонки крест-накрест, Студия — колонки и диван, Клуб — сцена
/// с неоном и прожекторами, Концертный зал — колонны и ряды кресел. Результат — векторный
/// <see cref="DrawingImage"/> 320×200, масштабируется без потерь.
/// </summary>
public static class VptScene
{
    public const double W = 320, H = 200;
    private const double C30 = 0.8660254, S30 = 0.5;

    public static string Name(VptMode m) => m switch
    {
        VptMode.Studio => "Студия",
        VptMode.Club => "Клуб",
        VptMode.Hall => "Концертный зал",
        _ => "Выключено"
    };

    public static string Description(VptMode m) => m switch
    {
        VptMode.Studio => "Звучание студии звукозаписи.",
        VptMode.Club => "Атмосфера клуба с живой музыкой.",
        VptMode.Hall => "Простор концертного зала.",
        _ => "Исходный звук без добавленного пространства."
    };

    /// <summary>Порядок страниц как в add-on: Выкл, Студия, Клуб, Зал (`NATIVE_MODES` = {4, 0, 1, 3}).</summary>
    public static readonly VptMode[] Pages = { VptMode.Off, VptMode.Studio, VptMode.Club, VptMode.Hall };

    private sealed class Iso
    {
        public double Cx, Cy, Scale;
        public Point P(double x, double y, double z) =>
            new(Cx + (x - y) * C30 * Scale, Cy + (x + y) * S30 * Scale - z * Scale);
    }

    private static Brush B(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    private static Color Shade(Color c, double k) =>
        Color.FromArgb(c.A, (byte)Math.Clamp(c.R * k, 0, 255), (byte)Math.Clamp(c.G * k, 0, 255), (byte)Math.Clamp(c.B * k, 0, 255));

    private static Geometry Poly(params Point[] p)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p[0], true, true);
            ctx.PolyLineTo(p[1..], true, true);
        }
        g.Freeze();
        return g;
    }

    private static void Fill(DrawingGroup dg, Geometry g, Color c) =>
        dg.Children.Add(new GeometryDrawing(new SolidColorBrush(c), null, g));

    /// <summary>Параллелепипед: верх светлее, правая грань (x = x0+w) темнее.</summary>
    private static void Box(DrawingGroup dg, Iso iso, double x, double y, double z, double w, double d, double h, Color c)
    {
        Point P(double a, double b, double e) => iso.P(a, b, e);
        // левая видимая грань: y = y + d
        Fill(dg, Poly(P(x, y + d, z), P(x + w, y + d, z), P(x + w, y + d, z + h), P(x, y + d, z + h)), Shade(c, 0.78));
        // правая видимая грань: x = x + w
        Fill(dg, Poly(P(x + w, y, z), P(x + w, y + d, z), P(x + w, y + d, z + h), P(x + w, y, z + h)), Shade(c, 0.55));
        // верх
        Fill(dg, Poly(P(x, y, z + h), P(x + w, y, z + h), P(x + w, y + d, z + h), P(x, y + d, z + h)), Shade(c, 1.0));
    }

    private static void Floor(DrawingGroup dg, Iso iso, double x0, double y0, double x1, double y1, Color c) =>
        Fill(dg, Poly(iso.P(x0, y0, 0), iso.P(x1, y0, 0), iso.P(x1, y1, 0), iso.P(x0, y1, 0)), c);

    /// <summary>Колонка: светлый корпус и три тёмных динамика на передней грани.</summary>
    private static void Speaker(DrawingGroup dg, Iso iso, double x, double y)
    {
        const double w = 0.55, d = 0.55, h = 1.9;
        Box(dg, iso, x, y, 0, w, d, h, Color.FromRgb(0xE4, 0xE9, 0xEE));
        // динамики на грани y + d (обращена влево-вниз)
        for (int i = 0; i < 3; i++)
        {
            double z = h * (0.78 - i * 0.26);
            var c = iso.P(x + w / 2, y + d, z);
            double r = 0.13 * iso.Scale;
            var ring = new EllipseGeometry(c, r * 0.62, r);
            ring.Freeze();
            dg.Children.Add(new GeometryDrawing(null, new Pen(B(0xFF4A5560), 2.2), ring));
        }
    }

    private static void Glow(DrawingGroup dg, Color c, double cx, double cy, double r)
    {
        var g = new RadialGradientBrush(Color.FromArgb(150, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B))
        {
            Center = new Point(cx / W, cy / H), GradientOrigin = new Point(cx / W, cy / H),
            RadiusX = r / W, RadiusY = r / H
        };
        dg.Children.Add(new GeometryDrawing(g, null, new RectangleGeometry(new Rect(0, 0, W, H))));
    }

    public static DrawingImage Create(VptMode mode)
    {
        var dg = new DrawingGroup();
        dg.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0, 0, W, H))));
        var iso = new Iso { Cx = W / 2, Cy = 52, Scale = 30 };
        switch (mode)
        {
            case VptMode.Studio:
                Glow(dg, Color.FromRgb(0x1D, 0x5B, 0x78), W / 2, 92, 120);
                Floor(dg, iso, -0.3, -0.3, 4.4, 4.4, Color.FromRgb(0x1A, 0x27, 0x30));
                Speaker(dg, iso, 0.2, 2.6);
                Speaker(dg, iso, 2.6, 0.2);
                // диван: сиденье, спинка, подлокотники
                var red = Color.FromRgb(0xE2, 0x2B, 0x3A);
                Box(dg, iso, 2.0, 2.0, 0, 1.0, 2.2, 0.5, red);              // спинка-основание сзади
                Box(dg, iso, 2.0, 2.0, 0.5, 0.35, 2.2, 0.55, Shade(red, 0.9));
                Box(dg, iso, 2.35, 2.0, 0, 1.1, 0.35, 0.8, red);            // подлокотник
                Box(dg, iso, 2.35, 2.35, 0, 1.1, 1.5, 0.5, Shade(red, 1.08)); // сиденье
                Box(dg, iso, 2.35, 3.85, 0, 1.1, 0.35, 0.8, red);           // подлокотник
                break;

            case VptMode.Club:
            {
                // прожекторы
                var teal = Color.FromArgb(200, 0x13, 0x5E, 0x70);
                var purple = Color.FromArgb(200, 0x5E, 0x1B, 0x63);
                Fill(dg, Poly(new Point(70, 10), new Point(48, 168), new Point(150, 140)), teal);
                Fill(dg, Poly(new Point(250, 10), new Point(272, 168), new Point(170, 140)), purple);
                Floor(dg, iso, -0.3, -0.3, 4.6, 4.6, Color.FromRgb(0x1C, 0x29, 0x31));
                Speaker(dg, iso, 0.1, 2.9);
                Speaker(dg, iso, 2.9, 0.1);
                var stage = Color.FromRgb(0x7A, 0x60, 0x82);
                Box(dg, iso, 1.2, 1.2, 0, 2.0, 2.0, 0.95, stage);
                // колонки-«бочки» сверху и неон по кромке
                foreach (var (a, b) in new[] { (1.75, 1.75), (2.55, 2.55) })
                {
                    var p = iso.P(a, b, 0.95);
                    var hole = new EllipseGeometry(p, 9, 5); hole.Freeze();
                    dg.Children.Add(new GeometryDrawing(B(0xFF140F18), null, hole));
                }
                var p0 = iso.P(1.2, 3.2, 0.62); var p1 = iso.P(3.2, 3.2, 0.62); var p2 = iso.P(3.2, 1.2, 0.62);
                dg.Children.Add(new GeometryDrawing(null, new Pen(B(0xFF2EE6F0), 2.6), new LineGeometry(p0, p1)));
                dg.Children.Add(new GeometryDrawing(null, new Pen(B(0xFFF05AD8), 2.6), new LineGeometry(p1, p2)));
                // зрители
                for (int i = 0; i < 7; i++)
                {
                    double t = i / 6.0;
                    var p = iso.P(3.9 - 0.15 * (i % 2), 0.4 + t * 3.6, 0);
                    p = new Point(p.X - 6 + 3 * (i % 2), p.Y + 8 + 6 * (i % 2));
                    var dot = new EllipseGeometry(p, 6.5, 6.5); dot.Freeze();
                    dg.Children.Add(new GeometryDrawing(i % 2 == 0 ? B(0xFF3E7C98) : B(0xFF9A4F98), null, dot));
                }
                break;
            }

            case VptMode.Hall:
            {
                iso = new Iso { Cx = W / 2, Cy = 78, Scale = 23 };
                Floor(dg, iso, -0.2, -0.2, 5.2, 5.2, Color.FromRgb(0x4F, 0x23, 0x1C));
                Floor(dg, iso, 0.2, 0.2, 4.0, 4.0, Color.FromRgb(0x9C, 0x62, 0x3E));
                var col = Color.FromRgb(0xD9, 0xA9, 0x72);
                for (int i = 0; i < 5; i++)
                    Box(dg, iso, 0.35 + i * 0.75 - 0.0, 0.35 + (4 - i) * 0.0, 0, 0.42, 0.42, 3.0 - i * 0.18, col);
                var seat = Color.FromRgb(0xE0, 0x3A, 0x4A);
                for (int row = 0; row < 3; row++)
                    for (int k = 0; k < 5; k++)
                        Box(dg, iso, 1.5 + k * 0.72, 3.0 + row * 0.62 - k * 0.0, 0, 0.55, 0.48, 0.38, Shade(seat, 1 - row * 0.06));
                break;
            }

            default:
            {
                Glow(dg, Color.FromRgb(0x1D, 0x3C, 0x4E), W / 2, 100, 110);
                var isoOff = new Iso { Cx = W / 2, Cy = 40, Scale = 30 };
                Speaker(dg, isoOff, 0.4, 2.9);
                Speaker(dg, isoOff, 2.9, 0.4);
                var pen = new Pen(B(0xFF8E9399), 4.5) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
                dg.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(108, 52), new Point(212, 150))));
                dg.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(212, 52), new Point(108, 150))));
                break;
            }
        }
        dg.ClipGeometry = new RectangleGeometry(new Rect(0, 0, W, H));
        dg.Freeze();
        var img = new DrawingImage(dg);
        img.Freeze();
        return img;
    }
}
