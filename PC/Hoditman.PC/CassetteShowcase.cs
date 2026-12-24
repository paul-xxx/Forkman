using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Hoditman.Core.Cassette;

namespace Hoditman.PC;

/// <summary>Витрина кассет: одна крупно, соседки по бокам. Листается мышью, стрелками и щелчком по соседке.</summary>
public sealed class CassetteShowcase : Grid
{
    private readonly Showcase _show = new();
    private CassetteKind[] _kinds = Array.Empty<CassetteKind>();
    private Slot[] _slots = Array.Empty<Slot>();
    private int _set, _front = -1;                  // номер серии: опоздавшие картинки прошлой не нужны
    private bool _moving, _dragging;
    private double _downX, _x, _speed;
    private long _last, _lastDrag;

    /// <summary>Впереди другая кассета.</summary>
    public event Action<int>? Turned;
    /// <summary>Нажали на переднюю.</summary>
    public event Action? Picked;

    /// <summary>Одна кассета: своя маленькая сцена, чтобы передняя всегда лежала поверх соседок.</summary>
    private sealed class Slot
    {
        public readonly Viewport3D View = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        public readonly PerspectiveCamera Eye = new() { LookDirection = new Vector3D(0, 0, -1), UpDirection = new Vector3D(0, 1, 0) };
        public readonly MeshGeometry3D Mesh = new()
        {
            TextureCoordinates = new PointCollection { new(0, 0), new(1, 0), new(1, 1), new(0, 1) },
            TriangleIndices = new Int32Collection { 0, 3, 2, 0, 2, 1 }
        };
        public readonly DiffuseMaterial Paint = new();
        public bool Loading;

        public Slot()
        {
            View.Camera = Eye;
            var scene = new Model3DGroup();
            scene.Children.Add(new AmbientLight(Colors.White));
            scene.Children.Add(new GeometryModel3D(Mesh, Paint));
            View.Children.Add(new ModelVisual3D { Content = scene });
        }
    }

    public CassetteShowcase()
    {
        Background = Brushes.Transparent;           // ловит мышь и мимо кассеты
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Hand;
        SizeChanged += (_, _) => { Load(); Place(); };
        Unloaded += (_, _) => Move(false);
    }

    private double CardWidth => Math.Min(ActualWidth * 0.58, 380);

    protected override Size MeasureOverride(Size constraint)
    {
        base.MeasureOverride(constraint);
        double w = double.IsInfinity(constraint.Width) ? 480 : constraint.Width;
        return new Size(w, Math.Min(w * 0.58, 380) * Showcase.PictureHeight / Showcase.PictureWidth + 56);
    }

    public void Show(CassetteKind[] kinds, int front)
    {
        _set++;
        Children.Clear();
        _kinds = kinds;
        _slots = Array.ConvertAll(kinds, _ => new Slot());
        foreach (var slot in _slots) Children.Add(slot.View);
        _show.Reset(kinds.Length, front);
        _front = _show.Front;
        Load();
        Place();
    }

    /// <summary>В памяти передняя и по две с боков, остальные загрузятся, когда до них дойдёт.</summary>
    private void Load()
    {
        if (ActualWidth <= 0) return;
        int width = (int)Math.Min(CardWidth * VisualTreeHelper.GetDpi(this).DpiScaleX * 1.2, Showcase.PictureWidth), set = _set;
        for (int i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            int far = Math.Abs(i - _show.Front);
            if (far > 3) slot.Paint.Brush = null;
            if (far > 2 || slot.Paint.Brush is not null || slot.Loading) continue;
            slot.Loading = true;
            var kind = _kinds[i];
            Task.Run(() => Card(kind, width)).ContinueWith(done =>
            {
                slot.Loading = false;
                if (set != _set || done.Status != TaskStatus.RanToCompletion || done.Result is not { } card) return;
                slot.Paint.Brush = new ImageBrush(card);
                Place();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private const double MarginShare = 1.0 / 11;

    /// <summary>Картинка лёжа, со скруглёнными углами и мягкой тенью вокруг.</summary>
    private static BitmapSource? Card(CassetteKind kind, int width)
    {
        using var stream = AppAssets.Open("assets/cassette/pictures/" + CassetteChoice.FileName(kind) + ".jpg");
        if (stream is null) return null;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.StreamSource = stream;
        picture.DecodePixelHeight = (int)Math.Round(width * 1280 / Showcase.PictureWidth);
        picture.EndInit();
        double k = picture.PixelHeight / 1280.0;
        var piece = new Int32Rect((int)(Showcase.PictureTop * k), (int)((1280 - Showcase.PictureLeft - Showcase.PictureWidth) * k),
            (int)(Showcase.PictureHeight * k), (int)(Showcase.PictureWidth * k));
        var lying = new FormatConvertedBitmap(new TransformedBitmap(new CroppedBitmap(picture, piece), new RotateTransform(90)), PixelFormats.Bgr32, null, 0);
        int w = lying.PixelWidth, h = lying.PixelHeight, m = (int)Math.Round(w * MarginShare), across = w + 2 * m, down = h + 2 * m;
        var from = new byte[w * h * 4];
        lying.CopyPixels(from, w * 4, 0);
        var to = new byte[across * down * 4];
        double round = w / 30.0, soft = m * 0.65;
        // расстояние до края скруглённого прямоугольника: внутри меньше нуля
        double Away(double x, double y)
        {
            double dx = Math.Abs(x - across / 2.0) - w / 2.0 + round, dy = Math.Abs(y - down / 2.0) - h / 2.0 + round;
            return Math.Sqrt(Math.Pow(Math.Max(dx, 0), 2) + Math.Pow(Math.Max(dy, 0), 2)) + Math.Min(Math.Max(dx, dy), 0) - round;
        }
        for (int y = 0; y < down; y++)
            for (int x = 0; x < across; x++)
            {
                double cover = Math.Clamp(0.5 - Away(x + 0.5, y + 0.5), 0, 1), t = Math.Clamp((soft - Away(x + 0.5, y + 0.5 - m * 0.3)) / (2 * soft), 0, 1);
                double shade = 0.8 * t * t * (3 - 2 * t);
                int at = (y * across + x) * 4, px = x - m, py = y - m;
                if (cover > 0 && px >= 0 && py >= 0 && px < w && py < h)
                    for (int c = 0; c < 3; c++) to[at + c] = (byte)(from[(py * w + px) * 4 + c] * cover);
                to[at + 3] = (byte)(255 * (cover + shade * (1 - cover)));
            }
        var card = BitmapSource.Create(across, down, 96, 96, PixelFormats.Pbgra32, null, to, across * 4);
        card.Freeze();
        return card;
    }

    private void Place()
    {
        double width = CardWidth, eye = Showcase.EyeDistance(width);
        if (width <= 0) return;
        foreach (var slot in _slots) slot.View.Visibility = Visibility.Collapsed;
        int above = 0;
        foreach (int i in _show.Order())
        {
            var slot = _slots[i];
            var place = _show.Place(i, width, width * MarginShare);
            if (slot.Paint.Brush is null || place.Opacity <= 0) continue;
            slot.Eye.Position = new Point3D(0, 0, eye);
            slot.Eye.FieldOfView = 2 * Math.Atan(ActualWidth / 2 / eye) * 180 / Math.PI;
            var corners = new Point3DCollection(4);
            foreach (var c in place.Corners) corners.Add(new Point3D(c.X, -c.Y, c.Z));
            slot.Mesh.Positions = corners;
            byte light = (byte)(255 * place.Light);
            slot.Paint.AmbientColor = slot.Paint.Color = Color.FromRgb(light, light, light);
            slot.View.Opacity = place.Opacity;
            slot.View.Visibility = Visibility.Visible;
            SetZIndex(slot.View, above++);
        }
    }

    private void Move(bool on)
    {
        if (_moving == on) return;
        _moving = on;
        _last = Environment.TickCount64;
        if (on) CompositionTarget.Rendering += Frame;
        else CompositionTarget.Rendering -= Frame;
    }

    private void Frame(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        bool more = _show.Step(Math.Min(0.05, (now - _last) / 1000.0));
        _last = now;
        Follow();
        Place();
        if (!more) Move(false);
    }

    private void Follow()
    {
        if (_show.Count == 0 || _show.Front == _front) return;
        _front = _show.Front;
        Load();
        Turned?.Invoke(_front);
    }

    private void Go(int index)
    {
        _show.Go(index);
        Move(true);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        _downX = _x = e.GetPosition(this).X;
        _dragging = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured || _show.Count == 0) return;
        double x = e.GetPosition(this).X, step = Showcase.Stride * CardWidth;
        long now = Environment.TickCount64;
        if (!_dragging)
        {
            if (Math.Abs(x - _downX) < 6) return;
            _dragging = true;
            _x = x;
            _speed = 0;
            _lastDrag = now;
            Move(false);
            _show.Grab();
        }
        double cards = (_x - x) / step;
        if (now > _lastDrag)
        {
            _speed = _speed * 0.6 + cards * 1000 / (now - _lastDrag) * 0.4;
            _lastDrag = now;
        }
        _x = x;
        _show.Drag(cards);
        Follow();
        Place();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        bool dragged = _dragging;                   // отпускание захвата само доводит витрину
        ReleaseMouseCapture();
        e.Handled = true;
        if (dragged || _show.Count == 0) return;
        double off = e.GetPosition(this).X - ActualWidth / 2;
        if (Math.Abs(off) > CardWidth / 2) Go(_show.Front + Math.Sign(off));
        else Picked?.Invoke();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_dragging) return;
        _dragging = false;
        _show.Release(Environment.TickCount64 - _lastDrag > 90 ? 0 : _speed);       // остановился и отпустил — без броска
        Move(true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_show.Count == 0) return;
        if (e.Key is Key.Left or Key.Right) Go(_show.Front + (e.Key == Key.Left ? -1 : 1));
        else if (e.Key == Key.Enter) Picked?.Invoke();
        else return;
        e.Handled = true;
    }
}
