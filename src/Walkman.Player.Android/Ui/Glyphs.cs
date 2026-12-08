using System;
using Path = Android.Graphics.Path;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace Walkman.Player.Droid.Ui;

/// <summary>Иконки верхних панелей и списков — те же пути, что в XAML Windows-плеера.</summary>
public enum Glyph
{
    Collapse,     // ⌄ свернуть плеер в библиотеку
    Queue,        // ☰ со стрелкой — список воспроизведения
    Menu,         // ⋮
    Search,       // лупа
    Plus,         // + папка
    Gear,         // шестерёнка — настройки
    Back,         // ‹ назад
    Close,        // ✕
    Volume,       // динамик
    ChevronRight, // › в строках групп
    PlayBars      // три золотые полоски «играет сейчас»
}

/// <summary>Кнопка-иконка как IconButton в Windows-плеере: без рамки, подсветка при нажатии, сжатие.</summary>
public sealed class GlyphButton : View
{
    private readonly Glyph _glyph;
    private readonly Paint _stroke;
    private readonly Paint? _fill;
    private float _scale = 1f;
    private float _glow;
    private int _glyphColor;

    public event EventHandler? Clicked;

    public GlyphButton(Context context, Glyph glyph, int sizeDp = 40, int iconDp = 18, int color = unchecked((int)0xE6FFFFFF))
        : base(context)
    {
        _glyph = glyph;
        _glyphColor = color;
        _stroke = Skin.Stroke(color, 1.6f);
        _fill = Skin.Fill(color);
        Clickable = true;
        Focusable = false;
        var lp = new LinearLayout.LayoutParams(Skin.Dp(sizeDp), Skin.Dp(sizeDp));
        LayoutParameters = lp;
        _iconSize = Skin.Dp(iconDp);
        Click += (_, _) => Clicked?.Invoke(this, EventArgs.Empty);
    }

    private readonly int _iconSize;

    public int IconColor
    {
        set
        {
            _glyphColor = value;
            _stroke.Color = new Color(value);
            if (_fill is not null) _fill.Color = new Color(value);
            Invalidate();
        }
    }

    public float IconAlpha
    {
        set => Alpha = value;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        canvas.Save();
        canvas.Scale(_scale, _scale, Width / 2f, Height / 2f);
        if (_glow > 0.01f)
        {
            var glow = Skin.Fill(unchecked((int)0x1FFFFFFF));
            glow.Alpha = (int)(_glow * 31);
            canvas.DrawCircle(Width / 2f, Height / 2f, Math.Min(Width, Height) / 2f, glow);
        }
        float left = (Width - _iconSize) / 2f;
        float top = (Height - _iconSize) / 2f;
        canvas.Translate(left, top);
        Glyphs.Draw(canvas, _glyph, _iconSize, _stroke, _fill, _glyphColor);
        canvas.Restore();
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return base.OnTouchEvent(e);
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                Animate().Cancel();
                Animate().ScaleX(0.9f).ScaleY(0.9f).SetDuration(80).Start();
                Animate().Alpha(1f).SetDuration(80).Start();
                break;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                Animate().Cancel();
                Animate().ScaleX(1f).ScaleY(1f).SetDuration(320).Start();
                break;
        }
        return base.OnTouchEvent(e);
    }
}

public static class Glyphs
{
    /// <summary>Рисует иконку в квадрате size×size (координаты путей — как в XAML, viewbox ≈ 18).</summary>
    public static void Draw(Canvas c, Glyph glyph, int size, Paint stroke, Paint? fill, int color)
    {
        float s = size / 18f;              // масштаб viewbox 18×18
        c.Save();
        c.Scale(s, s);
        switch (glyph)
        {
            case Glyph.Collapse:
                Path(c, stroke, 2.5f, 2.5f, 9f, 9f, 15.5f, 2.5f);
                break;
            case Glyph.Queue:
                Line(c, stroke, 1f, 2.5f, 17f, 2.5f);
                Line(c, stroke, 1f, 8f, 17f, 8f);
                Line(c, stroke, 1f, 13.5f, 11f, 13.5f);
                if (fill is not null)
                {
                    var p = new Path();
                    p.MoveTo(13.5f, 11.5f); p.LineTo(13.5f, 16.5f); p.LineTo(17.5f, 14f); p.Close();
                    c.DrawPath(p, fill);
                }
                break;
            case Glyph.Menu:
                if (fill is not null)
                {
                    c.DrawCircle(9f, 4f, 1.9f, fill);
                    c.DrawCircle(9f, 9f, 1.9f, fill);
                    c.DrawCircle(9f, 14f, 1.9f, fill);
                }
                break;
            case Glyph.Search:
                c.DrawCircle(7.5f, 7.5f, 5.4f, stroke);
                Line(c, stroke, 11.6f, 11.6f, 16f, 16f);
                break;
            case Glyph.Plus:
                Line(c, stroke, 2f, 9f, 16f, 9f);
                Line(c, stroke, 9f, 2f, 9f, 16f);
                break;
            case Glyph.Gear:
                c.DrawCircle(9f, 9f, 3.2f, stroke);
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4.0;
                    float x1 = 9f + (float)(Math.Cos(a) * 5.4);
                    float y1 = 9f + (float)(Math.Sin(a) * 5.4);
                    float x2 = 9f + (float)(Math.Cos(a) * 7.6);
                    float y2 = 9f + (float)(Math.Sin(a) * 7.6);
                    Line(c, stroke, x1, y1, x2, y2);
                }
                break;
            case Glyph.Back:
                Path(c, stroke, 11f, 2f, 4f, 9f, 11f, 16f);
                break;
            case Glyph.Close:
                Line(c, stroke, 3f, 3f, 15f, 15f);
                Line(c, stroke, 15f, 3f, 3f, 15f);
                break;
            case Glyph.Volume:
                if (fill is not null)
                {
                    var p = new Path();
                    p.MoveTo(2f, 7f); p.LineTo(5.5f, 7f); p.LineTo(9f, 3f); p.LineTo(9f, 15f); p.LineTo(5.5f, 11f); p.LineTo(2f, 11f);
                    p.Close();
                    c.DrawPath(p, fill);
                }
                DrawArc(c, stroke, 11f, 6f, 3.6f);
                DrawArc(c, stroke, 13f, 4f, 6.4f);
                break;
            case Glyph.ChevronRight:
                Path(c, stroke, 7f, 3f, 12f, 9f, 7f, 15f);
                break;
            case Glyph.PlayBars:
                if (fill is not null)
                {
                    c.DrawRect(1f, 8f, 3.5f, 15f, fill);
                    c.DrawRect(5.5f, 4f, 8f, 15f, fill);
                    c.DrawRect(10f, 10f, 12.5f, 15f, fill);
                }
                break;
        }
        c.Restore();
    }

    private static void Line(Canvas c, Paint p, float x1, float y1, float x2, float y2)
    {
        float w = p.StrokeWidth;
        p.StrokeWidth = w;
        c.DrawLine(x1, y1, x2, y2, p);
    }

    private static void Path(Canvas c, Paint p, float x1, float y1, float x2, float y2, float x3, float y3)
    {
        var path = new Path();
        path.MoveTo(x1, y1);
        path.LineTo(x2, y2);
        path.LineTo(x3, y3);
        c.DrawPath(path, p);
    }

    private static void DrawArc(Canvas c, Paint p, float cx, float cy, float r)
    {
        var rect = new RectF(cx - r, cy - r, cx + r, cy + r);
        c.DrawArc(rect, -55f, 110f, false, p);
    }
}
