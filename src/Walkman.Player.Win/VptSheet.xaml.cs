using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Walkman.Core.Sound;

namespace Walkman.Player.Win;

/// <summary>
/// Выбор окружения VPT — как `VptDialog` add-on sony-equializer: карусель из 4 сцен
/// (Выкл, Студия, Клуб, Концертный зал), название, описание, «2 / 4», стрелки. Панель
/// выезжает внутри окна звука и подстраивается под его размер. При листании эффект слышен
/// сразу (предпрослушивание); «Применить» сохраняет, «Отмена»/Esc возвращает прежний.
/// </summary>
public partial class VptSheet : UserControl
{
    private const double Gap = 16, Aspect = 188.0 / 300.0;

    private PlayerEngine? _engine;
    private VptMode _initial;
    private int _index;
    private Point? _dragStart;
    private double _dragBase;
    private double _frameW = 300;

    /// <summary>Панель закрыта: true — «Применить», false — «Отмена».</summary>
    public event Action<bool>? Finished;

    public VptSheet()
    {
        InitializeComponent();
        foreach (var mode in VptScene.Pages)
        {
            Strip.Children.Add(new Border
            {
                Margin = new Thickness(Gap / 2, 4, Gap / 2, 4),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1.5),
                Background = Brushes.Black,
                Child = new Image { Source = VptScene.Create(mode), Stretch = Stretch.Uniform }
            });
        }
        SizeChanged += (_, _) => Relayout();
        PreviewKeyDown += OnKey;
    }

    /// <summary>Открыть на текущем режиме движка.</summary>
    public void Begin(PlayerEngine engine)
    {
        _engine = engine;
        _initial = engine.Settings.VptMode;
        _index = Math.Max(0, Array.IndexOf(VptScene.Pages, _initial));
        Relayout();
        Show(_index, animate: false);
        Focus();
    }

    /// <summary>Размер кадров по ширине панели: соседние сцены выглядывают по краям.</summary>
    private void Relayout()
    {
        double w = ActualWidth > 0 ? ActualWidth : 440;
        double h = ActualHeight > 0 ? ActualHeight : 600;
        // ширина: ~72 % панели; высота кадра не больше ~40 % панели
        _frameW = Math.Clamp(Math.Min(w * 0.72, (h * 0.40) / Aspect), 200, 520);
        double fh = _frameW * Aspect;
        foreach (Border b in Strip.Children) { b.Width = _frameW; b.Height = fh; }
        Viewport.Height = fh + 8;
        if (_engine is not null) Show(_index, animate: false, preview: false);
    }

    private double OffsetFor(int i) => Viewport.ActualWidth / 2 - (Gap / 2 + _frameW / 2) - i * (_frameW + Gap);

    private void Show(int i, bool animate = true, bool preview = true)
    {
        int old = _index;
        _index = Math.Clamp(i, 0, VptScene.Pages.Length - 1);
        var mode = VptScene.Pages[_index];
        NameText.Text = VptScene.Name(mode);
        DescText.Text = VptScene.Description(mode);
        PosText.Text = $"{_index + 1} / {VptScene.Pages.Length}";
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (int k = 0; k < Strip.Children.Count; k++)
        {
            var b = (Border)Strip.Children[k];
            double to = k == _index ? 1.0 : 0.4;
            if (animate) b.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(260)));
            else { b.BeginAnimation(OpacityProperty, null); b.Opacity = to; }
        }
        double x = OffsetFor(_index);
        if (animate)
        {
            StripShift.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(x, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
            if (old != _index)
            {
                // подпись въезжает с той стороны, куда листаем
                double from = old < _index ? 24 : -24;
                CaptionShift.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
                Caption.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(260)));
            }
        }
        else
        {
            StripShift.BeginAnimation(TranslateTransform.XProperty, null);
            StripShift.X = x;
        }
        if (preview) Preview(mode);
    }

    private void Preview(VptMode mode)
    {
        if (_engine is null || _engine.Settings.VptMode == mode) return;
        _engine.Settings.VptMode = mode;
        _engine.ApplySettings();
    }

    /// <summary>Автотест: показать страницу без анимации.</summary>
    public void ShowPageForTest(int page)
    {
        UpdateLayout();
        Relayout();
        Show(page, animate: false);
        UpdateLayout();
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => Show(_index - 1);
    private void Next_Click(object sender, RoutedEventArgs e) => Show(_index + 1);

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left: Show(_index - 1); break;
            case Key.Right: Show(_index + 1); break;
            case Key.Escape: Cancel(); break;
            case Key.Enter: Accept(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Viewport_Wheel(object sender, MouseWheelEventArgs e) => Show(_index + (e.Delta < 0 ? 1 : -1));

    private void Viewport_Down(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(Viewport);
        StripShift.BeginAnimation(TranslateTransform.XProperty, null);
        _dragBase = OffsetFor(_index);
        StripShift.X = _dragBase;
        Viewport.CaptureMouse();
    }

    private void Viewport_Move(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } s || e.LeftButton != MouseButtonState.Pressed) return;
        StripShift.X = _dragBase + (e.GetPosition(Viewport).X - s.X);
    }

    private void Viewport_Up(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart is not { } s) return;
        Viewport.ReleaseMouseCapture();
        double dx = e.GetPosition(Viewport).X - s.X;
        _dragStart = null;
        if (Math.Abs(dx) < 6)
        {
            // щелчок по соседней сцене — перейти к ней
            int hit = (int)Math.Floor((s.X - StripShift.X) / (_frameW + Gap));
            Show(hit);
            return;
        }
        Show(_index + (dx < -_frameW / 5 ? 1 : dx > _frameW / 5 ? -1 : 0));
    }

    private void Accept() => Finished?.Invoke(true);

    private void Cancel()
    {
        Preview(_initial);
        Finished?.Invoke(false);
    }

    private void Accept_Click(object sender, RoutedEventArgs e) => Accept();
    private void Cancel_Click(object sender, RoutedEventArgs e) => Cancel();
}
