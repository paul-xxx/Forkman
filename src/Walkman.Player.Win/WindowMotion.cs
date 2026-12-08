using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Walkman.Player.Win;

/// <summary>
/// Анимации окон без системной рамки.
/// <list type="bullet">
/// <item>Окну с WindowStyle=None возвращаются стили WS_CAPTION/WS_MINIMIZEBOX/WS_MAXIMIZEBOX —
/// рамку по-прежнему рисует WindowChrome (заголовок не появляется), зато Windows снова
/// показывает свои анимации сворачивания, разворачивания, восстановления, открытия и закрытия.</item>
/// <item>Содержимое мягко «оседает» (лёгкий масштаб и проявление) после разворота/восстановления.</item>
/// <item>Дочерние окна (звук, настройки) появляются с проявлением и масштабом 0,96 → 1, а при
/// закрытии сначала гаснут и чуть уменьшаются, потом закрываются.</item>
/// </list>
/// </summary>
public static class WindowMotion
{
    private const int GWL_STYLE = -16;
    private const int WS_CAPTION = 0x00C00000, WS_SYSMENU = 0x00080000;
    private const int WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000;

    /// <summary>Автотесты/снимки: без анимаций содержимого.</summary>
    public static bool Disabled { get; set; }

    public static void Attach(Window window, bool animateOpenClose)
    {
        bool ownerClosing = false;
        window.SourceInitialized += (_, _) =>
        {
            EnableSystemAnimations(window);
            // плеер закрывается — дочерние окна закрываются сразу, без анимации
            if (window.Owner is { } owner) owner.Closing += (_, _) => ownerClosing = true;
        };

        var last = window.WindowState;
        window.StateChanged += (_, _) =>
        {
            var now = window.WindowState;
            if (now != WindowState.Minimized)
                Settle(window, fromMinimized: last == WindowState.Minimized);
            last = now;
        };

        if (!animateOpenClose) return;
        window.Loaded += (_, _) => Appear(window);
        bool closing = false;
        window.Closing += (_, e) =>
        {
            if (closing || ownerClosing || Disabled || e.Cancel || Content(window) is not { } content || !window.IsVisible) return;
            e.Cancel = true;
            closing = true;
            var (scale, _) = Transforms(content);
            var d = TimeSpan.FromMilliseconds(170);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(0, d) { EasingFunction = ease };
            fade.Completed += (_, _) => window.Dispatcher.BeginInvoke(new Action(window.Close));
            content.BeginAnimation(UIElement.OpacityProperty, fade);
            if (scale is not null)
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, d) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, d) { EasingFunction = ease });
            }
        };
    }

    /// <summary>Содержимое окна: ребёнок корневой рамки (Frame), иначе само содержимое.</summary>
    private static FrameworkElement? Content(Window w) =>
        w.Content is Border { Child: FrameworkElement child } ? child : w.Content as FrameworkElement;

    private static (ScaleTransform? Scale, FrameworkElement Content) Transforms(FrameworkElement content)
    {
        if (content.RenderTransform is ScaleTransform s && !s.IsFrozen) return (s, content);
        if (content.RenderTransform is null || content.RenderTransform == Transform.Identity)
        {
            var scale = new ScaleTransform(1, 1);
            content.RenderTransformOrigin = new Point(0.5, 0.5);
            content.RenderTransform = scale;
            return (scale, content);
        }
        return (null, content);   // своя трансформация уже занята — только проявление
    }

    private static void Appear(Window window)
    {
        if (Disabled || Content(window) is not { } content) return;
        Animate(content, fromScale: 0.96, fromOpacity: 0, ms: 300);
    }

    private static void Settle(Window window, bool fromMinimized)
    {
        if (Disabled || Content(window) is not { } content) return;
        Animate(content, fromScale: fromMinimized ? 0.97 : 0.985, fromOpacity: fromMinimized ? 0.4 : 0.7, ms: 260);
    }

    private static void Animate(FrameworkElement content, double fromScale, double fromOpacity, int ms)
    {
        var (scale, _) = Transforms(content);
        var d = TimeSpan.FromMilliseconds(ms);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        content.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(fromOpacity, 1, d) { EasingFunction = ease });
        if (scale is null) return;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromScale, 1, d) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(fromScale, 1, d) { EasingFunction = ease });
    }

    /// <summary>Снимок экрана: сразу конечное состояние.</summary>
    public static void Finish(Window window)
    {
        if (Content(window) is not { } content) return;
        content.BeginAnimation(UIElement.OpacityProperty, null);
        content.Opacity = 1;
        if (content.RenderTransform is ScaleTransform s && !s.IsFrozen)
        {
            s.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            s.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            s.ScaleX = s.ScaleY = 1;
        }
    }

    private static void EnableSystemAnimations(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int style = GetWindowLong(hwnd, GWL_STYLE);
        style |= WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
        if (window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip) style |= WS_MAXIMIZEBOX;
        SetWindowLong(hwnd, GWL_STYLE, style);
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
