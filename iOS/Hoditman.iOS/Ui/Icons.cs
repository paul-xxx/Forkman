using System;
using CoreGraphics;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>Значки плеера, те же контуры, что на Android и Windows.</summary>
public enum Icon { Collapse, Queue, Menu, Search, Plus, Gear, Back, Close, Chevron, Speaker, SpeakerMute, Lyrics }

/// <summary>Рисует значок по геометрии: 1 единица пути = 1 pt.</summary>
public sealed class IconView : UIView
{
    private Icon _kind;
    private UIColor _color;
    private double _volume = 1;

    public IconView(Icon kind, UIColor? color = null)
    {
        (_kind, _color) = (kind, color ?? Skin.White(0xE6));
        BackgroundColor = UIColor.Clear;
        Opaque = false;
        UserInteractionEnabled = false;
        ContentMode = UIViewContentMode.Redraw;
    }

    public Icon Kind { get => _kind; set { _kind = value; SetNeedsDisplay(); } }
    public UIColor Color { set { _color = value; SetNeedsDisplay(); } }
    /// <summary>Громкость: 0 — без волн, до половины — одна, дальше две.</summary>
    public double VolumeLevel { set { _volume = value; SetNeedsDisplay(); } }

    public override void Draw(CGRect rect)
    {
        using var g = UIGraphics.GetCurrentContext()!;
        g.TranslateCTM(Bounds.Width / 2, Bounds.Height / 2);
        g.SetLineCap(CGLineCap.Round);
        g.SetLineJoin(CGLineJoin.Round);
        _color.SetStroke();
        _color.SetFill();
        switch (_kind)
        {
            case Icon.Collapse:
                g.TranslateCTM(-7, -2);
                Line(g, 1.7, 0, 0, 7, 7, 14, 0);
                break;
            case Icon.Lyrics:
                g.TranslateCTM(-9, -7.5f);
                g.SetLineWidth(1.5f);
                g.MoveTo(2.5f, 0); g.AddLineToPoint(15.5f, 0); g.AddQuadCurveToPoint(18, 0, 18, 2.5f); g.AddLineToPoint(18, 10.5f); g.AddQuadCurveToPoint(18, 13, 15.5f, 13);
                g.AddLineToPoint(9, 13); g.AddLineToPoint(5, 16.5f); g.AddLineToPoint(5, 13); g.AddLineToPoint(2.5f, 13); g.AddQuadCurveToPoint(0, 13, 0, 10.5f);
                g.AddLineToPoint(0, 2.5f); g.AddQuadCurveToPoint(0, 0, 2.5f, 0);
                g.ClosePath();
                g.StrokePath();
                Line(g, 1.5, 4.5, 4.5, 13.5, 4.5);
                Line(g, 1.5, 4.5, 8.5, 10.5, 8.5);
                break;
            case Icon.Queue:
                g.TranslateCTM(-8.5f, -8);
                Line(g, 1.5, 0, 1, 16, 1);
                Line(g, 1.5, 0, 6.5, 16, 6.5);
                Line(g, 1.5, 0, 12, 10, 12);
                g.MoveTo(13, 10); g.AddLineToPoint(13, 15); g.AddLineToPoint(17, 12.5f);
                g.ClosePath();
                g.DrawPath(CGPathDrawingMode.FillStroke);
                break;
            case Icon.Menu:
                foreach (double y in new[] { -6.5, 0, 6.5 }) g.FillEllipseInRect(new CGRect(-1.75, y - 1.75, 3.5, 3.5));
                break;
            case Icon.Search:
                g.TranslateCTM(-7.5f, -7.5f);
                g.SetLineWidth(1.6f);
                g.StrokeEllipseInRect(new CGRect(0, 0, 12, 12));
                Line(g, 1.6, 10.4, 10.4, 15, 15);
                break;
            case Icon.Plus:
                g.TranslateCTM(-7, -7);
                Line(g, 1.6, 0, 7, 14, 7);
                Line(g, 1.6, 7, 0, 7, 14);
                break;
            case Icon.Gear: Gear(g); break;
            case Icon.Back:
                g.TranslateCTM(-3, -6.5f);
                Line(g, 1.7, 6, 0, 0, 6.5, 6, 13);
                break;
            case Icon.Close:
                g.TranslateCTM(-5.5f, -5.5f);
                Line(g, 1.5, 0, 0, 11, 11);
                Line(g, 1.5, 11, 0, 0, 11);
                break;
            case Icon.Chevron:
                g.TranslateCTM(-2.5f, -5);
                Line(g, 1.5, 0, 0, 5, 5, 0, 10);
                break;
            default: Speaker(g); break;
        }
    }

    private static void Line(CGContext g, double width, params double[] xy)
    {
        g.SetLineWidth((nfloat)width);
        g.MoveTo((nfloat)xy[0], (nfloat)xy[1]);
        for (int i = 2; i + 1 < xy.Length; i += 2) g.AddLineToPoint((nfloat)xy[i], (nfloat)xy[i + 1]);
        g.StrokePath();
    }

    /// <summary>Восемь зубцов и кольцо в середине.</summary>
    private static void Gear(CGContext g)
    {
        g.SetLineWidth(1.4f);
        const double outer = 8.3, inner = 6.1;
        for (int i = 0; i < 8; i++)
            foreach (var (shift, r) in new[] { (-0.18, outer), (0.18, outer), (0.32, inner), (0.68, inner) })
            {
                double a = (i + shift) * Math.PI / 4;
                nfloat x = (nfloat)(Math.Cos(a) * r), y = (nfloat)(Math.Sin(a) * r);
                if (i == 0 && shift < 0) g.MoveTo(x, y);
                else g.AddLineToPoint(x, y);
            }
        g.ClosePath();
        g.StrokePath();
        g.StrokeEllipseInRect(new CGRect(-2.8, -2.8, 5.6, 5.6));
    }

    private void Speaker(CGContext g)
    {
        g.ScaleCTM(25f / 24, 25f / 24);
        g.TranslateCTM(-12, -12);
        g.MoveTo(3, 9); g.AddLineToPoint(7, 9); g.AddLineToPoint(12, 4.5f); g.AddLineToPoint(12, 19.5f); g.AddLineToPoint(7, 15); g.AddLineToPoint(3, 15);
        g.ClosePath();
        g.FillPath();
        if (_kind == Icon.SpeakerMute)
        {
            Line(g, 1.8, 15.5, 9.5, 21, 15);
            Line(g, 1.8, 21, 9.5, 15.5, 15);
            return;
        }
        g.SetLineWidth(1.8f);
        void Wave(double x, double r, double half)
        {
            nfloat a = (nfloat)(half * Math.PI / 180);
            g.AddArc((nfloat)x, 12, (nfloat)r, -a, a, false);
            g.StrokePath();
        }
        if (_volume > 0.01) Wave(12.28, 4.2, 49.6);
        if (_volume >= 0.5) Wave(12.31, 8, 48.6);
    }
}

/// <summary>Кнопка-значок без подложки: под пальцем проступает круг, и кнопка чуть сжимается.</summary>
public sealed class IconButton : UIControl
{
    private readonly UIView _glow = new() { BackgroundColor = Skin.White(0x1F), Alpha = 0, UserInteractionEnabled = false };
    private readonly nfloat _size;
    private string _asset = "";

    public IconView? Vector { get; }
    public UIImageView? Image { get; }
    public event Action? Clicked;

    private IconButton(string label)
    {
        AddSubview(_glow);
        IsAccessibilityElement = true;
        AccessibilityLabel = label;
        AccessibilityTraits = UIAccessibilityTrait.Button;
        TouchUpInside += (_, _) => Clicked?.Invoke();
    }

    public IconButton(Icon icon, string label, UIColor? color = null) : this(label) => AddSubview(Vector = new IconView(icon, color));

    /// <summary>Кнопка с картинкой плеера (play, prev, next…) размером <paramref name="size"/>.</summary>
    public IconButton(string asset, double size, string label) : this(label)
    {
        _size = (nfloat)size;
        AddSubview(Image = new UIImageView { ContentMode = UIViewContentMode.ScaleAspectFit });
        SetAsset(asset);
    }

    public void SetAsset(string asset)
    {
        if (asset == _asset) return;
        _asset = asset;
        Image!.Image = Skin.Asset(asset);
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        nfloat side = (nfloat)Math.Min(Bounds.Width, Bounds.Height);
        Skin.Put(_glow, (Bounds.Width - side) / 2, (Bounds.Height - side) / 2, side, side);
        _glow.Layer.CornerRadius = side / 2;
        if (Vector is not null) Skin.Put(Vector, 0, 0, Bounds.Width, Bounds.Height);
        if (Image is not null) Skin.Put(Image, (Bounds.Width - _size) / 2, (Bounds.Height - _size) / 2, _size, _size);
    }

    public override bool Highlighted
    {
        get => base.Highlighted;
        set
        {
            if (base.Highlighted == value) return;
            base.Highlighted = value;
            Animate(value ? 0.1 : 0.24, 0, UIViewAnimationOptions.AllowUserInteraction | UIViewAnimationOptions.BeginFromCurrentState, () =>
            {
                _glow.Alpha = value ? 1 : 0;
                nfloat k = value ? 0.9f : 1;
                ((UIView?)Vector ?? Image)!.Transform = CGAffineTransform.MakeScale(k, k);
            }, () => { });
        }
    }
}

/// <summary>Две кнопки под двумя пальцами. Пока держат обе — включено, а обычные нажатия после этого не срабатывают.</summary>
public sealed class BothKeys
{
    private readonly Action<bool> _hold;
    private readonly bool[] _down = new bool[2];
    private bool _used;
    private long _released;

    public BothKeys(Action<bool> hold) => _hold = hold;
    public bool Swallow => _used || Environment.TickCount64 - _released < 250;

    public void Watch(UIControl first, UIControl second)
    {
        var keys = new[] { first, second };
        for (int i = 0; i < 2; i++)
        {
            int at = i;
            keys[i].TouchDown += (_, _) => Set(at, true);
            keys[i].TouchUpInside += (_, _) => Set(at, false);
            keys[i].TouchUpOutside += (_, _) => Set(at, false);
            keys[i].TouchCancel += (_, _) => Set(at, false);
        }
    }

    private void Set(int key, bool down)
    {
        bool was = _down[0] && _down[1];
        _down[key] = down;
        bool now = _down[0] && _down[1];
        if (now) _used = true;
        if (now != was) _hold(now);
        if (_used && !_down[0] && !_down[1]) { _used = false; _released = Environment.TickCount64; }
    }
}
