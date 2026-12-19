using System;
using System.Windows;
using System.Windows.Media;

namespace Walkman.Player.Win;

/// <summary>
/// «Играет сейчас»: три золотые полоски у трека, прыгают под музыку (низ / середина / верх
/// по уровням из PlayerEngine), на паузе опускаются. Источник уровней задаёт MainWindow.
/// </summary>
public sealed class LevelBars : FrameworkElement
{
    public static Func<float[]>? Source { get; set; }

    private static readonly Brush Gold = new SolidColorBrush(Color.FromRgb(0xC0, 0xA5, 0x65));
    private static readonly float[] BoostDb = { 0f, 4f, 12f };
    private readonly float[] _shown = { 0.6f, 1f, 0.4f };
    private TimeSpan _last;

    static LevelBars() => Gold.Freeze();

    public LevelBars()
    {
        Width = 15; Height = 16;
        // Loaded внутри шаблона строки списка приходит не всегда (полоски так и стояли
        // в начальном положении), а видимость меняется надёжно: полоски видны только у
        // играющего трека — тогда и подписываемся на кадры, скрылись — отписываемся.
        IsVisibleChanged += (_, _) => Subscribe(IsVisible);
        Unloaded += (_, _) => Subscribe(false);
    }

    private bool _subscribed;

    private void Subscribe(bool on)
    {
        if (on == _subscribed) return;
        _subscribed = on;
        _last = TimeSpan.Zero;
        if (on) CompositionTarget.Rendering += OnFrame;
        else CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        var now = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
        float dt = _last == TimeSpan.Zero ? 0.016f : (float)Math.Clamp((now - _last).TotalSeconds, 0.001, 0.1);
        _last = now;
        var levels = Source?.Invoke();
        bool moved = false;
        for (int i = 0; i < 3; i++)
        {
            float target = 0.2f;
            if (levels is { Length: >= 3 } && (levels[0] + levels[1] + levels[2]) > 0)
            {
                double db = 20 * Math.Log10(Math.Max(1e-6, levels[i])) + BoostDb[i];
                target = (float)Math.Clamp((db + 42) / 36.0, 0.12, 1.0);
            }
            float rate = target > _shown[i] ? 22f : 7f;
            float next = _shown[i] + (target - _shown[i]) * Math.Min(1f, rate * dt);
            if (Math.Abs(next - _shown[i]) > 0.002f) moved = true;
            _shown[i] = next;
        }
        if (moved) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = 3, gap = 2, bottom = ActualHeight, max = ActualHeight;
        for (int i = 0; i < 3; i++)
        {
            double h = Math.Max(2, max * _shown[i]);
            dc.DrawRectangle(Gold, null, new Rect(i * (w + gap), bottom - h, w, h));
        }
    }
}
