using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Hoditman.PC;

/// <summary>
/// Перетаскивание строк списка мышью — как RowDragger на Android: подержал или потянул, строка
/// приподнялась и едет за мышью, соседи расступаются, у края список листается. Сам список меняется,
/// только когда строку отпустили. Высота всех строк одинаковая, прокрутка — в пикселях.
/// </summary>
internal sealed class RowDrag
{
    private readonly ListBox _list;
    private readonly Panel _overlay;
    private readonly Func<bool> _allowed;
    private readonly Action<int, int> _move;
    private readonly DispatcherTimer _hold, _scroll;
    private readonly TranslateTransform _place = new();
    private readonly ScaleTransform _size = new(1, 1);
    private Border? _float;
    private ScrollViewer? _viewer;
    private int _pressed = -1, _from = -1, _to = -1;
    private double _height, _grab, _y, _listTop;

    public RowDrag(ListBox list, Panel overlay, Func<bool> allowed, Action<int, int> move)
    {
        _list = list;
        _overlay = overlay;
        _allowed = allowed;
        _move = move;
        _hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        _hold.Tick += (_, _) => { _hold.Stop(); if (Mouse.LeftButton == MouseButtonState.Pressed) Begin(); };
        _scroll = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _scroll.Tick += (_, _) => ScrollAtEdge();

        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _pressed = -1;
            if (Active || !_allowed() || e.ClickCount > 1 || RowAt(e.OriginalSource) is not { } row) return;
            _pressed = _list.ItemContainerGenerator.IndexFromContainer(row);
            _y = e.GetPosition(_list).Y;
            _hold.Start();
        };
        list.PreviewMouseMove += (_, e) =>
        {
            if (Active) { Follow(e.GetPosition(_list).Y); e.Handled = true; return; }
            if (_pressed < 0) return;
            if (e.LeftButton != MouseButtonState.Pressed) { Forget(); return; }
            double y = e.GetPosition(_list).Y;
            if (Math.Abs(y - _y) > 8) Begin();
            e.Handled = true;                         // иначе ListBox выделяет всё, над чем проехала мышь
        };
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            Forget();
            if (!Active) return;
            Drop(keep: true);
            _list.ReleaseMouseCapture();
            e.Handled = true;                         // отпустили строку — это не щелчок по ней
        };
        list.LostMouseCapture += (_, _) => { if (Active && _scroll.IsEnabled) Drop(keep: false); };
    }

    public bool Active => _from >= 0;

    private void Forget() { _hold.Stop(); _pressed = -1; }

    private ListBoxItem? RowAt(object source)
    {
        for (var d = source as DependencyObject; d is not null && d != _list; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ListBoxItem item) return item;
        return null;
    }

    private void Begin()
    {
        int index = _pressed;
        double y = _y;
        Forget();
        if (index < 0 || !Lift(index, y)) return;
        _list.CaptureMouse();
    }

    private double TopOf(int index) => index * _height - (_viewer?.VerticalOffset ?? 0);

    internal bool Lift(int index, double y)
    {
        if (Active || _list.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem row || row.ActualHeight < 1) return false;
        _viewer ??= Find(_list);
        _height = row.ActualHeight;
        _from = _to = index;
        _grab = Math.Clamp(y - TopOf(index), 0, _height);
        _y = y;

        var dpi = VisualTreeHelper.GetDpi(row);
        var picture = new RenderTargetBitmap((int)Math.Ceiling(row.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(row.ActualHeight * dpi.DpiScaleY),
                                             96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        var copy = new DrawingVisual();
        using (var dc = copy.RenderOpen()) dc.DrawRectangle(new VisualBrush(row) { Stretch = Stretch.None }, null, new Rect(row.RenderSize));
        picture.Render(copy);
        picture.Freeze();

        var at = _list.TranslatePoint(new Point(0, 0), _overlay);
        _listTop = at.Y;
        _float = new Border
        {
            Width = row.ActualWidth, Height = _height, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { _size, _place } },
            Child = new Border
            {
                Margin = new Thickness(8, 1, 8, 1), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x2E)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255)),
                Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 5, Direction = 270, Opacity = 0.6 },
                Child = new Image { Source = picture, Stretch = Stretch.None, Margin = new Thickness(-9, -2, -9, -2) }
            }
        };
        _place.X = at.X;
        _overlay.Children.Add(_float);
        Panel.SetZIndex(_float, 100);
        var grow = new DoubleAnimation(1, 1.03, TimeSpan.FromMilliseconds(160)) { EasingFunction = new BackEase { Amplitude = 0.6, EasingMode = EasingMode.EaseOut } };
        _size.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        _size.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        row.Opacity = 0;
        Follow(y);
        _scroll.Start();
        return true;
    }

    internal void Follow(double y)
    {
        if (_float is null) return;
        _y = y;
        double top = Math.Clamp(y - _grab, -_height * 0.3, Math.Max(0, _list.ActualHeight - _height * 0.7));
        _place.BeginAnimation(TranslateTransform.YProperty, null);
        _place.Y = _listTop + top;
        _to = Math.Clamp((int)Math.Floor((top + _height / 2 + (_viewer?.VerticalOffset ?? 0)) / _height), 0, _list.Items.Count - 1);
        Shift(animate: true);
    }

    private double Offset(int index) => index > _from && index <= _to ? -_height : index < _from && index >= _to ? _height : 0;

    /// <summary>Расставить построенные строки: список переиспользует их при прокрутке.</summary>
    private void Shift(bool animate)
    {
        int first = Math.Max(0, (int)((_viewer?.VerticalOffset ?? 0) / Math.Max(1, _height)) - 20);
        int last = Math.Min(_list.Items.Count - 1, first + 40 + (int)(_list.ActualHeight / Math.Max(1, _height)) + 20);
        for (int i = first; i <= last; i++)
        {
            if (_list.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem row) continue;
            row.Opacity = Active && i == _from ? 0 : 1;
            double offset = Active ? Offset(i) : 0;
            if (row.RenderTransform is not TranslateTransform t || t.IsFrozen)
            {
                if (offset == 0) continue;
                row.RenderTransform = t = new TranslateTransform();
            }
            if (row.Tag is double now && now == offset) continue;
            row.Tag = offset;
            if (animate)
                t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            else { t.BeginAnimation(TranslateTransform.YProperty, null); t.Y = offset; }
        }
    }

    private void ScrollAtEdge()
    {
        if (!Active || _viewer is null) return;
        double zone = 56, step = 0;
        if (_y < zone) step = -(zone - _y) / zone;
        else if (_y > _list.ActualHeight - zone) step = (_y - _list.ActualHeight + zone) / zone;
        if (step == 0) return;
        _viewer.ScrollToVerticalOffset(_viewer.VerticalOffset + Math.Clamp(step, -1.3, 1.3) * 12);
        Follow(_y);
    }

    internal void Drop(bool keep)
    {
        _scroll.Stop();
        if (_float is not { } row) { _from = _to = -1; return; }
        if (!keep) { _to = _from; Shift(animate: true); }
        var d = TimeSpan.FromMilliseconds(170);
        _size.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, d));
        _size.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, d));
        var land = new DoubleAnimation(_listTop + TopOf(_to), d) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        land.Completed += (_, _) =>
        {
            int from = _from, to = _to;
            _from = _to = -1;
            _float = null;
            _overlay.Children.Remove(row);
            Shift(animate: false);
            _move(from, to);             // и при возврате на место: за время перетаскивания список мог обновиться
        };
        _place.BeginAnimation(TranslateTransform.YProperty, land);
    }

    internal static ScrollViewer? Find(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as ScrollViewer ?? Find(child)) is { } found) return found;
        }
        return null;
    }
}
