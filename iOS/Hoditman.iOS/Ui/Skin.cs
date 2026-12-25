using System;
using System.Collections.Generic;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Library;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>Цвета, кегли и отступы — те же, что в Skin.cs на Android (1 dp = 1 pt).</summary>
public static class Skin
{
    public static UIColor Accent { get; private set; } = Rgb(0xC0A565);
    public static readonly UIColor Text = UIColor.White, Text2 = White(0x99), Text3 = White(0x61), Meta = White(0xB3), Half = White(0x80), Dim = Text2;
    public static readonly UIColor CardBg = White(0x12), CardBorder = White(0x1A), PillBg = White(0x1A), PillBorder = White(0x26);

    public static UIColor Rgb(uint c) => UIColor.FromRGB((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    /// <summary>0xAARRGGBB, как в ресурсах Android.</summary>
    public static UIColor Argb(uint c) => UIColor.FromRGBA((byte)(c >> 16), (byte)(c >> 8), (byte)c, (byte)(c >> 24));
    public static UIColor White(int alpha) => UIColor.FromWhiteAlpha(1, alpha / 255f);
    public static UIColor AccentA(int alpha) => Accent.ColorWithAlpha(alpha / 255f);
    public static void SetAccent(string key) => Accent = Rgb(AccentTheme.Rgb(key));

    public static UILabel Label(nfloat size, UIColor color, UIFontWeight weight = UIFontWeight.Regular, UITextAlignment align = UITextAlignment.Left)
        => new() { Font = UIFont.SystemFontOfSize(size, weight), TextColor = color, TextAlignment = align };

    public static UILabel Label(string text, nfloat size, UIColor color, UIFontWeight weight = UIFontWeight.Regular, UITextAlignment align = UITextAlignment.Left)
    {
        var label = Label(size, color, weight, align);
        label.Text = text;
        return label;
    }

    /// <summary>Пояснение с переносом строк.</summary>
    public static UILabel Note(string text, nfloat size, UIColor color, UITextAlignment align = UITextAlignment.Left)
    {
        var label = Label(text, size, color, UIFontWeight.Regular, align);
        label.Lines = 0;
        return label;
    }

    // ─── картинки ────────────────────────────────────────────────────────────
    private static readonly Dictionary<string, UIImage?> Pictures = new();
    /// <summary>Картинка из набора плеера: play, prev, repeat_all…</summary>
    public static UIImage? Asset(string name)
    {
        if (!Pictures.TryGetValue(name, out var image)) Pictures[name] = image = UIImage.FromFile(Files.Asset("ui/" + name + ".png"));
        return image;
    }

    public static UIImage? Cover(string? path) => (path is null ? null : UIImage.FromFile(path)) ?? Asset("no_track");

    /// <summary>Уменьшенная обложка для списка (полные картинки в списке съели бы память).</summary>
    private static readonly NSCache Thumbs = new() { CountLimit = 300 };

    public static UIImage? Thumb(string? path, int side = 144)
    {
        var key = new NSString(side + (path ?? ""));
        if (Thumbs.ObjectForKey(key) is UIImage ready) return ready;
        var image = Cover(path);
        if (image is null) return null;
        // короткая сторона = side: в квадрат картинка ложится с обрезкой краёв
        nfloat k = side / (nfloat)Math.Max(1, Math.Min(image.Size.Width, image.Size.Height));
        image = image.GetImageByPreparingThumbnail(new CGSize(image.Size.Width * k, image.Size.Height * k)) ?? image;
        Thumbs.SetObjectforKey(image, key);
        return image;
    }

    // ─── раскладка ───────────────────────────────────────────────────────────
    public static void Fill(UIView child, UIView parent, nfloat inset = default)
    {
        child.TranslatesAutoresizingMaskIntoConstraints = false;
        parent.AddSubview(child);
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            child.TopAnchor.ConstraintEqualTo(parent.TopAnchor, inset), child.BottomAnchor.ConstraintEqualTo(parent.BottomAnchor, -inset),
            child.LeadingAnchor.ConstraintEqualTo(parent.LeadingAnchor, inset), child.TrailingAnchor.ConstraintEqualTo(parent.TrailingAnchor, -inset)
        });
    }

    public static UIStackView Stack(UILayoutConstraintAxis axis, nfloat spacing, params UIView[] views)
        => new(views) { Axis = axis, Spacing = spacing, TranslatesAutoresizingMaskIntoConstraints = false };

    public static UIStackView Row(nfloat spacing, params UIView[] views)
    {
        var row = Stack(UILayoutConstraintAxis.Horizontal, spacing, views);
        row.Alignment = UIStackViewAlignment.Center;
        return row;
    }

    public static UIStackView Column(nfloat spacing, params UIView[] views) => Stack(UILayoutConstraintAxis.Vertical, spacing, views);

    public static T Sized<T>(T view, double width, double height) where T : UIView
    {
        view.TranslatesAutoresizingMaskIntoConstraints = false;
        if (width > 0) view.WidthAnchor.ConstraintEqualTo((nfloat)width).Active = true;
        if (height > 0) view.HeightAnchor.ConstraintEqualTo((nfloat)height).Active = true;
        return view;
    }

    /// <summary>Место вида без оглядки на его нынешний сдвиг и масштаб.</summary>
    public static void Put(UIView view, double x, double y, double width, double height)
    {
        view.Bounds = new CGRect(0, 0, Math.Max(0, width), Math.Max(0, height));
        view.Center = new CGPoint(x + width / 2, y + height / 2);
    }

    /// <summary>Карточка раздела: скругление 14, фон #12FFFFFF, рамка.</summary>
    public static UIStackView Card(nfloat spacing = default, params UIView[] views)
    {
        var card = Column(spacing, views);
        card.LayoutMarginsRelativeArrangement = true;
        card.DirectionalLayoutMargins = new NSDirectionalEdgeInsets(14, 18, 16, 18);
        Round(card, CardBg, 14, CardBorder);
        return card;
    }

    public static void Round(UIView view, UIColor color, nfloat radius, UIColor? border = null)
    {
        view.BackgroundColor = color;
        view.Layer.CornerRadius = radius;
        view.Layer.BorderWidth = border is null ? 0 : 1;
        if (border is not null) view.Layer.BorderColor = border.CGColor;
    }

    public static void Tap(UIView view, Action action)
    {
        view.UserInteractionEnabled = true;
        view.AddGestureRecognizer(new UITapGestureRecognizer(action));
    }

    /// <summary>Выключенный блок блёклый и не нажимается.</summary>
    public static void Enable(UIView view, bool on)
    {
        view.Alpha = on ? 1 : 0.4f;
        view.UserInteractionEnabled = on;
    }

    public static string Time(double s)
    {
        int total = double.IsFinite(s) && s > 0 ? (int)s : 0;
        return $"{total / 60:00}:{total % 60:00}";
    }
}

/// <summary>Фон-градиент сверху вниз.</summary>
public sealed class GradientView : UIView
{
    private readonly CAGradientLayer _gradient = new();

    public GradientView(params uint[] colors)
    {
        UserInteractionEnabled = false;
        _gradient.Colors = Array.ConvertAll(colors, c => Skin.Argb(c).CGColor);
        Layer.AddSublayer(_gradient);
    }

    /// <summary>Библиотека: #1C1C1C → #0A0A0A → чёрный.</summary>
    public static GradientView Scene() => new(0xFF1C1C1C, 0xFF0A0A0A, 0xFF000000);
    /// <summary>Окна «Звук» и «Настройки».</summary>
    public static GradientView Page() => new(0xFF1E1E1E, 0xFF0B0B0B, 0xFF000000);

    /// <summary>Свет из точки (доли экрана); радиус — доля высоты.</summary>
    public void Radial(double x, double y, double radius)
    {
        _radial = (x, y, radius);
        _gradient.LayerType = CAGradientLayerType.Radial;
        SetNeedsLayout();
    }
    private (double X, double Y, double R)? _radial;

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _gradient.Frame = Bounds;
        if (_radial is { } r && Bounds.Width > 0)
        {
            _gradient.StartPoint = new CGPoint(r.X, r.Y);
            _gradient.EndPoint = new CGPoint(r.X + r.R * Bounds.Height / Bounds.Width, r.Y + r.R);
        }
        CATransaction.Commit();
    }
}
