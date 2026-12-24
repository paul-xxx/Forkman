using System;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Library;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>Цвета и мелкие детали экранов.</summary>
public static class Skin
{
    public static UIColor Accent { get; private set; } = Rgb(0xC0A565);
    public static readonly UIColor Dim = UIColor.FromWhiteAlpha(1, 0.6f), Card = UIColor.FromWhiteAlpha(1, 0.07f), Background = UIColor.FromWhiteAlpha(0.055f, 1);

    public static UIColor Rgb(uint c) => UIColor.FromRGB((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    public static void SetAccent(string key) => Accent = Rgb(AccentTheme.Rgb(key));

    public static UILabel Label(nfloat size, UIColor color, UIFontWeight weight = UIFontWeight.Regular, UITextAlignment align = UITextAlignment.Left)
        => new() { Font = UIFont.SystemFontOfSize(size, weight), TextColor = color, TextAlignment = align };

    public static UIButton Icon(string symbol, nfloat size, string label, Action action)
    {
        var b = UIButton.FromType(UIButtonType.System);
        SetIcon(b, symbol, size);
        b.TintColor = UIColor.White;
        b.AccessibilityLabel = label;
        b.TouchUpInside += (_, _) => action();
        b.WidthAnchor.ConstraintGreaterThanOrEqualTo(44).Active = true;
        b.HeightAnchor.ConstraintGreaterThanOrEqualTo(44).Active = true;
        return b;
    }

    public static void SetIcon(UIButton b, string symbol, nfloat size)
        => b.SetImage(UIImage.GetSystemImage(symbol, UIImageSymbolConfiguration.Create(size, UIImageSymbolWeight.Regular)), UIControlState.Normal);

    public static UIImage? Cover(string? path) => (path is null ? null : UIImage.FromFile(path)) ?? UIImage.FromFile(Files.Asset("ui/no_track.png"));

    /// <summary>Уменьшенная обложка для списка (полные картинки в списке съели бы память).</summary>
    private static readonly NSCache Thumbs = new() { CountLimit = 300 };

    public static UIImage? Thumb(string? path)
    {
        var key = new NSString(path ?? "");
        if (Thumbs.ObjectForKey(key) is UIImage ready) return ready;
        var image = Cover(path)?.GetImageByPreparingThumbnail(new CGSize(144, 144));
        if (image is not null) Thumbs.SetObjectforKey(image, key);
        return image;
    }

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

    public static string Time(double s)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, double.IsFinite(s) ? s : 0));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
