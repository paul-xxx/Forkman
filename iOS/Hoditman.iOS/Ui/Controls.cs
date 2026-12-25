using System;
using System.Collections.Generic;
using System.Linq;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Sound;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>Прокрутка, которая не отбирает палец у ползунков.</summary>
public sealed class PageScroll : UIScrollView
{
    public PageScroll()
    {
        DelaysContentTouches = false;
        ShowsVerticalScrollIndicator = ShowsHorizontalScrollIndicator = false;
    }

    public override bool TouchesShouldCancelInContentView(UIView view) => view is not (TrackSlider or EqSlider);
}

/// <summary>Полоса: линия 3, пройденное белое, точка 14. Нажатие сразу ставит значение, можно тянуть.</summary>
public sealed class TrackSlider : UIControl
{
    private double _min, _max, _value;

    public double Step { get; set; }
    public bool IsDragging { get; private set; }
    /// <summary>Значение меняется пальцем.</summary>
    public event Action<double>? Changing;
    /// <summary>Палец отпущен.</summary>
    public event Action<double>? Committed;

    public TrackSlider(double min = 0, double max = 100)
    {
        (_min, _max) = (min, max);
        BackgroundColor = UIColor.Clear;
        ContentMode = UIViewContentMode.Redraw;
        IsAccessibilityElement = true;
        AccessibilityTraits = UIAccessibilityTrait.Adjustable;
    }

    public override CGSize IntrinsicContentSize => new(NoIntrinsicMetric, 28);
    public double Maximum { set { if (_max == value) return; _max = Math.Max(_min, value); SetNeedsDisplay(); } }

    public double Value
    {
        get => _value;
        set
        {
            if (IsDragging) return;                       // палец главнее таймера
            double v = Math.Clamp(value, _min, _max);
            if (Math.Abs(v - _value) < 1e-9) return;
            _value = v;
            SetNeedsDisplay();
        }
    }

    private bool Follow(UITouch touch)
    {
        double v = _min + Math.Clamp((touch.LocationInView(this).X - 7) / Math.Max(1, Bounds.Width - 14), 0, 1) * (_max - _min);
        if (Step > 0) v = Math.Round(v / Step) * Step;
        v = Math.Clamp(v, _min, _max);
        if (Math.Abs(v - _value) < 1e-9) return false;
        _value = v;
        SetNeedsDisplay();
        return true;
    }

    public override bool BeginTracking(UITouch uitouch, UIEvent? uievent)
    {
        IsDragging = true;
        Follow(uitouch);
        Changing?.Invoke(_value);
        return true;
    }

    public override bool ContinueTracking(UITouch uitouch, UIEvent? uievent)
    {
        if (Follow(uitouch)) Changing?.Invoke(_value);
        return true;
    }

    public override void EndTracking(UITouch? uitouch, UIEvent? uievent) => Finish();
    public override void CancelTracking(UIEvent? uievent) => Finish();

    private void Finish()
    {
        if (!IsDragging) return;
        IsDragging = false;
        Committed?.Invoke(_value);
    }

    public override void AccessibilityIncrement() => Nudge(1);
    public override void AccessibilityDecrement() => Nudge(-1);
    private void Nudge(int way) { Value = _value + way * (Step > 0 ? Step : (_max - _min) / 20); Changing?.Invoke(_value); Committed?.Invoke(_value); }

    public override void Draw(CGRect rect)
    {
        using var g = UIGraphics.GetCurrentContext()!;
        nfloat y = Bounds.Height / 2, left = 7, right = Bounds.Width - 7;
        nfloat x = left + (right - left) * (nfloat)(_max > _min ? (_value - _min) / (_max - _min) : 0);
        Controls.Bar(g, new CGRect(left, y - 1.5, right - left, 3), Skin.White(0x5A));
        Controls.Bar(g, new CGRect(left, y - 1.5, x - left, 3), UIColor.White);
        Controls.Knob(g, x, y);
    }
}

/// <summary>Вертикальный ползунок полосы эквалайзера и громкости: ниже точки — акцент.</summary>
public sealed class EqSlider : UIControl
{
    private readonly int _min, _max;
    private int _value;
    private bool _dragging;
    public event Action<int>? Changed;

    public EqSlider(int min, int max)
    {
        (_min, _max) = (min, max);
        BackgroundColor = UIColor.Clear;
        ContentMode = UIViewContentMode.Redraw;
    }

    public int Value
    {
        get => _value;
        set { if (_dragging) return; _value = Math.Clamp(value, _min, _max); SetNeedsDisplay(); }
    }

    private void Follow(UITouch touch)
    {
        double ratio = Math.Clamp((Bounds.Height - 9 - touch.LocationInView(this).Y) / Math.Max(1, Bounds.Height - 18), 0, 1);
        int v = (int)Math.Round(_min + ratio * (_max - _min));
        if (v == _value) return;
        _value = v;
        SetNeedsDisplay();
        Changed?.Invoke(v);
    }

    public override bool BeginTracking(UITouch uitouch, UIEvent? uievent) { _dragging = true; Follow(uitouch); return true; }
    public override bool ContinueTracking(UITouch uitouch, UIEvent? uievent) { Follow(uitouch); return true; }
    public override void EndTracking(UITouch? uitouch, UIEvent? uievent) => _dragging = false;
    public override void CancelTracking(UIEvent? uievent) => _dragging = false;

    public override void Draw(CGRect rect)
    {
        using var g = UIGraphics.GetCurrentContext()!;
        nfloat x = Bounds.Width / 2, top = 9, bottom = Bounds.Height - 9;
        nfloat y = bottom - (bottom - top) * (_value - _min) / Math.Max(1, _max - _min);
        Controls.Bar(g, new CGRect(x - 1.5, top, 3, y - top), Skin.White(0x26));
        Controls.Bar(g, new CGRect(x - 1.5, y, 3, bottom - y), Skin.AccentA(0x8C));
        Controls.Knob(g, x, y);
    }
}

public static class Controls
{
    internal static void Bar(CGContext g, CGRect r, UIColor color)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        color.SetFill();
        UIBezierPath.FromRoundedRect(r, 1.5f).Fill();
    }

    internal static void Knob(CGContext g, nfloat x, nfloat y)
    {
        UIColor.FromWhiteAlpha(0, 0.25f).SetFill();
        g.FillEllipseInRect(new CGRect(x - 7.4, y - 6.8, 14.8, 14.8));
        UIColor.White.SetFill();
        g.FillEllipseInRect(new CGRect(x - 7, y - 7, 14, 14));
    }
}

/// <summary>Переключатель: дорожка 42×24, белая точка 18.</summary>
public sealed class ToggleSwitch : UIControl
{
    private readonly UIView _on = new() { UserInteractionEnabled = false, BackgroundColor = Skin.Accent }, _knob = new() { UserInteractionEnabled = false, BackgroundColor = UIColor.White };
    private bool _checked;
    public event Action<bool>? Toggled;

    public ToggleSwitch(bool on = false)
    {
        _checked = on;
        Skin.Sized(this, 42, 24);
        Skin.Round(this, Skin.White(0x33), 12);
        _on.Frame = new CGRect(0, 0, 42, 24);
        _on.Layer.CornerRadius = 12;
        _knob.Layer.CornerRadius = 9;
        (_knob.Layer.ShadowOpacity, _knob.Layer.ShadowRadius, _knob.Layer.ShadowOffset) = (0.35f, 1, new CGSize(0, 1));
        AddSubview(_on);
        AddSubview(_knob);
        Place();
        IsAccessibilityElement = true;
        AccessibilityTraits = UIAccessibilityTrait.Button;
        TouchUpInside += (_, _) =>
        {
            _checked = !_checked;
            Animate(0.22, Place);
            Toggled?.Invoke(_checked);
        };
    }

    public bool Checked { get => _checked; set { _checked = value; Place(); } }

    private void Place()
    {
        _on.Alpha = _checked ? 1 : 0;
        _knob.Frame = new CGRect(_checked ? 21 : 3, 3, 18, 18);
        AccessibilityValue = _checked ? "1" : "0";
    }

    // дорожка низкая, палец — нет
    public override bool PointInside(CGPoint point, UIEvent? uievent) => Bounds.Inset(-10, -12).Contains(point);
}

/// <summary>Кнопка со словом: «таблетка» списков и окон.</summary>
public sealed class Pill : UIControl
{
    private readonly UILabel _label;
    private readonly nfloat _x, _y;
    private UIColor _normal, _pressed;

    public Pill(string text, Action click, double size = 13, double x = 16, double y = 8, double radius = 16)
    {
        (_x, _y) = ((nfloat)x, (nfloat)y);
        _label = Skin.Label(text, (nfloat)size, Skin.Text, UIFontWeight.Regular, UITextAlignment.Center);
        (_normal, _pressed) = (Skin.PillBg, Skin.AccentA(0x4D));
        Skin.Round(this, _normal, (nfloat)radius, Skin.PillBorder);
        _label.TranslatesAutoresizingMaskIntoConstraints = false;
        AddSubview(_label);
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            _label.LeadingAnchor.ConstraintEqualTo(LeadingAnchor, _x), _label.TrailingAnchor.ConstraintEqualTo(TrailingAnchor, -_x),
            _label.TopAnchor.ConstraintEqualTo(TopAnchor, _y), _label.BottomAnchor.ConstraintEqualTo(BottomAnchor, -_y)
        });
        SetContentHuggingPriority(800, UILayoutConstraintAxis.Horizontal);
        SetContentCompressionResistancePriority(900, UILayoutConstraintAxis.Horizontal);
        IsAccessibilityElement = true;
        AccessibilityTraits = UIAccessibilityTrait.Button;
        AccessibilityLabel = text;
        TouchUpInside += (_, _) => click();
    }

    public string Text { set { _label.Text = value; AccessibilityLabel = value; } }
    public UILabel Label => _label;

    public void Paint(UIColor back, UIColor pressed, UIColor text, UIColor? border)
    {
        (_normal, _pressed) = (back, pressed);
        Skin.Round(this, back, Layer.CornerRadius, border);
        _label.TextColor = text;
    }

    public override bool Highlighted
    {
        get => base.Highlighted;
        set { base.Highlighted = value; Animate(value ? 0 : 0.18, () => BackgroundColor = value ? _pressed : _normal); }
    }
}

/// <summary>Поле со списком: 36 в высоту, текст 13 и шеврон.</summary>
public sealed class DarkCombo : UIButton
{
    private readonly UILabel _text = Skin.Label(13, Skin.Text);
    private readonly IconView _chevron = new(Icon.Chevron, Skin.White(0xB3)) { Transform = CGAffineTransform.MakeRotation((nfloat)Math.PI / 2) };
    private IReadOnlyList<string> _items = Array.Empty<string>();
    private int _selected = -1;
    public event Action<int>? SelectionChanged;

    public DarkCombo() : base(CGRect.Empty)
    {
        Skin.Sized(this, 0, 36);
        Skin.Round(this, Skin.White(0x1A), 8, Skin.White(0x26));
        _text.UserInteractionEnabled = false;
        AddSubview(_text);
        AddSubview(_chevron);
        ShowsMenuAsPrimaryAction = true;
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        _text.Frame = new CGRect(12, 0, Math.Max(0, Bounds.Width - 40), Bounds.Height);
        Skin.Put(_chevron, Bounds.Width - 26, (Bounds.Height - 16) / 2, 16, 16);
    }

    public void SetItems(IReadOnlyList<string> items, int selected) { _items = items; SelectedIndex = selected; }

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            _selected = value;
            _text.Text = value >= 0 && value < _items.Count ? _items[value] : "";
            AccessibilityLabel = _text.Text;
            Menu = UIMenu.Create("", _items.Select((name, i) =>
            {
                var action = UIAction.Create(name, null, null, _ => { SelectedIndex = i; SelectionChanged?.Invoke(i); });
                action.State = i == value ? UIMenuElementState.On : UIMenuElementState.Off;
                return (UIMenuElement)action;
            }).ToArray());
        }
    }
}

/// <summary>Кривая эквалайзера: сетка ±10/±20, линия нуля, кривая акцентом с заливкой и точками.</summary>
public sealed class EqCurve : UIView
{
    private int[] _gains = new int[Equalizer10.Bands];

    public EqCurve()
    {
        BackgroundColor = UIColor.Clear;
        ContentMode = UIViewContentMode.Redraw;
    }

    public int[] Gains { set { _gains = (int[])value.Clone(); SetNeedsDisplay(); } }

    public override void Draw(CGRect rect)
    {
        using var g = UIGraphics.GetCurrentContext()!;
        double w = Bounds.Width, h = Bounds.Height;
        foreach (int db in new[] { 20, 10, 0, -10, -20 })
        {
            using var grid = new UIBezierPath { LineWidth = 1 };
            double y = h / 2 - db / 40.0 * (h - 8);
            grid.MoveTo(new CGPoint(0, y));
            grid.AddLineTo(new CGPoint(w, y));
            if (db != 0) grid.SetLineDash(new nfloat[] { 3, 4 }, 0);
            Skin.White(db == 0 ? 0x4D : 0x1A).SetStroke();
            grid.Stroke();
        }
        var p = new CGPoint[Equalizer10.Bands];
        for (int i = 0; i < p.Length; i++) p[i] = new CGPoint(w * (i + 0.5) / p.Length, h / 2 - (i < _gains.Length ? _gains[i] : 0) / 40.0 * (h - 8));
        using var line = new UIBezierPath { LineWidth = 2, LineJoinStyle = CGLineJoin.Round };
        line.MoveTo(p[0]);
        for (int i = 0; i < p.Length - 1; i++)
        {
            CGPoint p0 = p[Math.Max(0, i - 1)], p1 = p[i], p2 = p[i + 1], p3 = p[Math.Min(p.Length - 1, i + 2)];
            line.AddCurveToPoint(p2, new CGPoint(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6), new CGPoint(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6));
        }
        using var fill = (UIBezierPath)line.Copy();
        fill.AddLineTo(new CGPoint(p[^1].X, h / 2));
        fill.AddLineTo(new CGPoint(p[0].X, h / 2));
        fill.ClosePath();
        Skin.AccentA(0x30).SetFill();
        fill.Fill();
        Skin.Accent.SetStroke();
        line.Stroke();
        foreach (var at in p)
        {
            using var dot = UIBezierPath.FromOval(new CGRect(at.X - 3, at.Y - 3, 6, 6));
            dot.LineWidth = 2;
            UIColor.Black.SetFill();
            dot.Fill();
            dot.Stroke();
        }
    }
}

/// <summary>Светлое меню плеера под кнопкой ⋮. Пустая строка — разделитель.</summary>
public static class Popups
{
    public static void ShowLight(UIView anchor, params (string? Text, Action? Action)[] items)
    {
        if (anchor.Window is not { } window) return;
        var layer = new UIControl { Frame = window.Bounds, AutoresizingMask = UIViewAutoresizing.FlexibleDimensions };
        void Close() => UIView.Animate(0.12, () => layer.Alpha = 0, layer.RemoveFromSuperview);
        layer.TouchDown += (_, _) => Close();
        var column = Skin.Column(0);
        column.LayoutMarginsRelativeArrangement = true;
        column.DirectionalLayoutMargins = new NSDirectionalEdgeInsets(4, 0, 4, 0);
        Skin.Round(column, Skin.Rgb(0xF6F6F6), 2, UIColor.FromWhiteAlpha(0, 0.25f));
        (column.Layer.ShadowOpacity, column.Layer.ShadowRadius, column.Layer.ShadowOffset) = (0.4f, 10, new CGSize(0, 4));
        foreach (var (text, action) in items)
        {
            if (text is null)
            {
                var gap = Skin.Sized(new UIView(), 0, 9);
                var rule = new UIView { BackgroundColor = Skin.Rgb(0xD7D7D7), Frame = new CGRect(8, 4, 0, 1), AutoresizingMask = UIViewAutoresizing.FlexibleWidth };
                gap.Frame = new CGRect(0, 0, 16, 9);
                gap.AddSubview(rule);
                column.AddArrangedSubview(gap);
                continue;
            }
            var item = new Pill(text, () => { Close(); action?.Invoke(); }, 14, 16, 12, 0);
            item.Paint(UIColor.Clear, Skin.Rgb(0xE4E4E4), UIColor.Black, null);
            item.Label.TextAlignment = UITextAlignment.Left;
            column.AddArrangedSubview(item);
        }
        layer.AddSubview(column);
        window.AddSubview(layer);
        var at = anchor.ConvertRectToView(anchor.Bounds, window);
        bool right = at.GetMidX() > window.Bounds.Width / 2;
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            column.TopAnchor.ConstraintEqualTo(layer.TopAnchor, (nfloat)Math.Min(at.Bottom, window.Bounds.Height - 44 * items.Length - 20)),
            column.LeadingAnchor.ConstraintGreaterThanOrEqualTo(layer.LeadingAnchor, 8), column.TrailingAnchor.ConstraintLessThanOrEqualTo(layer.TrailingAnchor, -8),
            right ? column.TrailingAnchor.ConstraintEqualTo(layer.LeadingAnchor, at.Right) : column.LeadingAnchor.ConstraintEqualTo(layer.LeadingAnchor, at.Left)
        });
        layer.Alpha = 0;
        UIView.Animate(0.14, () => layer.Alpha = 1);
    }
}
