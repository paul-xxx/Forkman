using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Hoditman.PC;

/// <summary>
/// Управление поверх кассеты, когда она занимает всё окно, — как на Android. Кнопки лежат на
/// нижней части корпуса (головка и отверстия): play — на месте головки, перемотка — в зазоре под
/// наклейкой; корпус под ними плавно темнеет.
/// </summary>
internal sealed class CassetteControls : Canvas
{
    // Координаты кассеты 720×1280 (корпус — строки 104…1260), повёрнутой на 90° по часовой:
    // X холста идёт по экрану вниз, Y холста — справа налево.
    private const double BodyLength = 1156, BodyHeight = 720;
    private const double SeekX = 526, ButtonsX = 634, SeekHalf = 520, StepNear = 150, StepFar = 300, ShadeFrom = 400;

    private readonly MainWindow _window;
    private readonly Border _shade, _topShade;
    private readonly Slider _seek;
    private readonly TextBlock _now, _total;
    private readonly Button _play, _prev, _next, _repeat, _shuffle;
    private bool _shown = true, _seeking;

    public CassetteControls(MainWindow window)
    {
        _window = window;
        _shade = new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0x00, 0, 0, 0), 0), new(Color.FromArgb(0x70, 0, 0, 0), 0.42), new(Color.FromArgb(0xB8, 0, 0, 0), 1)
            }, new Point(0, 0), new Point(0, 1))
        };
        Children.Add(_shade);
        // под «свернуть», очередью и кнопками окна корпус тоже чуть темнее
        _topShade = new Border
        {
            IsHitTestVisible = false, Height = 64,
            Background = new LinearGradientBrush(Color.FromArgb(0xB0, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90)
        };
        Children.Add(_topShade);

        _seek = new Slider
        {
            Style = (Style)window.FindResource("TrackSlider"), IsMoveToPointEnabled = true, Minimum = 0, Maximum = 1, Focusable = false
        };
        _seek.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => _seeking = true), handledEventsToo: true);
        _seek.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => EndSeek()), handledEventsToo: true);
        _seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => EndSeek()));
        _seek.ValueChanged += (_, e) => { if (_seeking) { _now!.Text = MainWindow.Clock(e.NewValue); _window.ScrubCassette(e.NewValue); } };
        Children.Add(_seek);

        _now = Time();
        _total = Time();
        _play = Key("play", 64, 64);
        _prev = Key("prev", 48, 48);
        _next = Key("next", 48, 48);
        _repeat = Key("repeat", 46, 36);
        _shuffle = Key("shuffle", 46, 36);
        ((Image)_prev.Content).Source = Picture("prev");
        ((Image)_next.Content).Source = Picture("next");
        ((Image)_shuffle.Content).Source = Picture("shuffle");
        SizeChanged += (_, _) => Place();
    }

    private TextBlock Time()
    {
        var t = new TextBlock { FontSize = 12, Width = 52, TextAlignment = TextAlignment.Center, IsHitTestVisible = false, Text = "00:00" };
        Children.Add(t);
        return t;
    }

    private Button Key(string command, double size, double picture)
    {
        var button = new Button
        {
            Style = (Style)_window.FindResource("IconButton"), Width = size, Height = size,
            Content = new Image { Width = picture, Height = picture }, RenderTransformOrigin = new Point(0.5, 0.5)
        };
        button.Click += (_, _) => _window.CommandFromCassette(command);
        Children.Add(button);
        return button;
    }

    private static BitmapImage Picture(string name) => new(new Uri($"pack://application:,,,/assets/ui/{name}.png", UriKind.Absolute));

    private void EndSeek()
    {
        if (!_seeking) return;
        _seeking = false;
        _window.SeekFromCassette(_seek.Value);
    }

    /// <summary>Значки, время и полоса — как на обычном экране.</summary>
    public void Sync()
    {
        ((Image)_play.Content).Source = _window.PlayPicture;
        ((Image)_repeat.Content).Source = _window.RepeatPicture;
        ((Image)_repeat.Content).Opacity = _window.RepeatOpacity;
        ((Image)_shuffle.Content).Opacity = _window.ShuffleOpacity;
        double duration = _window.TrackSeconds;
        _seek.Maximum = Math.Max(0.001, duration);
        bool live = _window.Live;
        _seek.Visibility = live ? Visibility.Hidden : Visibility.Visible;
        _total.Text = live ? Loc.T("stream_live") : MainWindow.Clock(duration);
        if (live) { _now.Text = MainWindow.Clock(_window.PlayedSeconds); return; }
        if (_seeking) return;
        _seek.Value = Math.Clamp(_window.PlayedSeconds, 0, _seek.Maximum);
        _now.Text = MainWindow.Clock(_seek.Value);
    }

    internal Button NextKey => _next;

    public void Toggle() => Show(!_shown);

    /// <summary>Плавно показать или спрятать управление вместе с затемнением.</summary>
    public void Show(bool shown, bool animate = true)
    {
        _shown = shown;
        var duration = TimeSpan.FromMilliseconds(!animate ? 0 : shown ? 260 : 420);
        foreach (UIElement child in Children)
        {
            child.BeginAnimation(OpacityProperty, new DoubleAnimation(shown ? 1 : 0, duration));
            if (child != _shade && child != _topShade) child.IsHitTestVisible = shown;
        }
        _now.IsHitTestVisible = _total.IsHitTestVisible = false;
        _window.FadeTopBar(shown, duration);
    }

    private void Place()
    {
        double w = ActualWidth, h = ActualHeight, s = Math.Min(w / BodyLength, h / BodyHeight);
        if (s <= 0) return;
        double left = (w - BodyLength * s) / 2, top = (h - BodyHeight * s) / 2, cx = w / 2;
        double Y(double canvasX) => top + canvasX * s;

        _topShade.Width = w;
        SetLeft(_shade, left);
        SetTop(_shade, Y(ShadeFrom));
        _shade.Width = BodyLength * s;
        _shade.Height = (BodyHeight - ShadeFrom) * s;
        _shade.CornerRadius = new CornerRadius(0, 0, 18 * s, 18 * s);

        double fit = Math.Min(1, 150 * s / 64), row = Y(ButtonsX), seek = Y(SeekX);
        Put(_play, cx, row, fit);
        Put(_prev, cx - StepNear * s, row, fit);
        Put(_next, cx + StepNear * s, row, fit);
        Put(_repeat, cx - StepFar * s, row, fit);
        Put(_shuffle, cx + StepFar * s, row, fit);

        double half = SeekHalf * s;
        _now.Measure(new Size(52, 40));
        Put(_now, cx - half + 26, seek, 1, _now.DesiredSize.Height);
        Put(_total, cx + half - 26, seek, 1, _now.DesiredSize.Height);
        _seek.Width = Math.Max(40, 2 * half - 2 * 52 - 8);
        _seek.Measure(new Size(_seek.Width, 200));
        Put(_seek, cx, seek, 1, _seek.DesiredSize.Height);
    }

    private static void Put(FrameworkElement e, double cx, double cy, double scale, double height = double.NaN)
    {
        if (double.IsNaN(height)) height = e.Height;
        SetLeft(e, cx - e.Width / 2);
        SetTop(e, cy - height / 2);
        if (scale < 1 || e.RenderTransform is ScaleTransform) e.RenderTransform = new ScaleTransform(scale, scale);
    }
}
