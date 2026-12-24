using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hoditman.Core.Cassette;

namespace Hoditman.PC;

/// <summary>
/// Экран кассеты — порт отрисовки плеера Hoditman.
/// Рисуем в системе координат 720×1280 (как SurfaceView в прошивке) и растягиваем на элемент.
/// </summary>
public sealed class CassetteControl : FrameworkElement
{
    private readonly ReelAnimator _animator = new();
    private readonly Dictionary<string, BitmapSource?> _pictures = new();
    private readonly Dictionary<string, BitmapSource?[]> _reels = new();
    private readonly DispatcherTimer _timer;
    private readonly Typeface _typeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

    private CassetteKind _kind = CassetteKind.Chf;
    private string _title = "";
    private string _artist = "";

    public CassetteControl()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
        _timer.Tick += (_, _) => Tick();
    }

    public CassetteKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            _animator.Reset();
            foreach (string old in _pictures.Keys.Where(k => k.Contains("/layers/")).ToArray()) _pictures.Remove(old);      // слои крупные: держим только нынешние
            _timer.Interval = TimeSpan.FromMilliseconds(OpenReels.Has(value) ? 16 : 30);
            InvalidateVisual();
        }
    }

    public string TitleText
    {
        get => _title;
        set { _title = value ?? ""; InvalidateVisual(); }
    }

    public string ArtistText
    {
        get => _artist;
        set { _artist = value ?? ""; InvalidateVisual(); }
    }


    /// <summary>
    /// Вписывать по корпусу кассеты, без чёрных полей картинки (корпус на холсте 720×1280
    /// занимает строки 104…1260 во всех jpg из прошивки).
    /// </summary>
    public bool CropToBody { get; set; }

    private static readonly Rect BodyRect = new(0, 104, 720, 1156);

    /// <summary>Плёнка порвана: одна катушка крутится вхолостую, вторая стоит.</summary>
    public bool Torn
    {
        get => _torn;
        set
        {
            if (_torn == value) return;
            _torn = value;
            _stuck = _animator.Level;
            InvalidateVisual();
        }
    }
    private bool _torn;
    private int _stuck;
    private double _ox, _oy, _scale = 1;

    /// <summary>Во сколько раз катушки крутятся быстрее обычного (мышь держит, мотор подтягивает); null — как обычно.</summary>
    public Func<double>? Rate { get; set; }

    /// <summary>Какая катушка под точкой: true — приёмная, false — подающая.</summary>
    public bool? ReelAt(Point p) => OpenReels.At(_kind, (p.X - _ox) / _scale, (p.Y - _oy) / _scale);

    /// <summary>Точка элемента лежит на катушках.</summary>
    public bool OnReels(Point p)
    {
        double cx = (p.X - _ox) / _scale, cy = (p.Y - _oy) / _scale;
        if (OpenReels.Has(_kind)) return OpenReels.At(_kind, cx, cy) is not null;
        var r = CassetteLayout.ReelFrame;
        return cx > r.Left - 40 && cx < r.Left + r.Width + 40 && cy > r.Top - 20 && cy < r.Top + r.Height + 20;
    }

    // ── винты и развалившаяся кассета ──────────────────────────────────────
    private readonly Screws _screws = new();
    private double _wreck;                               // секунды полёта; 0 — цела
    private long _wreckAt;
    private string? _wreckTrack;
    private bool _flying;
    public bool Apart { get; private set; }

    /// <summary>Развалить или собрать. Другой трек — сразу готовый вид, без полёта.</summary>
    public void SetApart(bool apart, string track)
    {
        if (track != _wreckTrack && _wreck != (apart ? Wreck.Length : 0)) { _wreck = apart ? Wreck.Length : 0; InvalidateVisual(); }
        _wreckTrack = track;
        if (_screws.Expire(_kind, Environment.TickCount64)) InvalidateVisual();
        if (Apart == apart) return;
        Apart = apart;
        _wreckAt = Environment.TickCount64;
        if (_flying) return;
        _flying = true;
        CompositionTarget.Rendering += Fly;
    }

    private void Fly(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        double step = Math.Min(50, now - _wreckAt) / 1000.0, goal = Apart ? Wreck.Length : 0;
        _wreckAt = now;
        _wreck = Apart ? Math.Min(goal, _wreck + step) : Math.Max(goal, _wreck - step * 2.2);
        InvalidateVisual();
        if (_wreck != goal) return;
        _flying = false;
        CompositionTarget.Rendering -= Fly;
    }

    /// <summary>Точка элемента: null — не винт, true — выкручен последний.</summary>
    public bool? Unscrew(Point p)
    {
        var hit = _screws.Tap(_kind, (p.X - _ox) / _scale, (p.Y - _oy) / _scale, Environment.TickCount64);
        if (hit is not null) InvalidateVisual();
        return hit;
    }

    /// <summary>Кассета лежит на боку: низ экрана там, где у холста правый край.</summary>
    public bool OnSide { get; set; }

    private void DrawWreck(DrawingContext dc)
    {
        bool open = OpenReels.Has(_kind);
        var whole = new Rect(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight);
        dc.PushTransform(new RotateTransform(Wreck.Tilt(_wreck), 360, 640));
        var body = open ? null : Picture(CassetteChoice.FileName(_kind));
        if (open && Layer(OpenReels.Back(_kind)) is { } back) dc.DrawImage(back, whole);
        else if (body is not null)
        {
            dc.DrawImage(body, whole);                    // задняя половина — тот же корпус, но в тени
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xCC, 4, 4, 6)), null, whole);
        }
        dc.Pop();

        var (r1, r2) = OpenReels.Packs(_kind, _played);
        var (one, two) = Wreck.Reels(_wreck, OnSide, r1, r2);
        var from = open ? _kind : CassetteKind.EcpExtra;
        double h = OpenReels.HubSize(from) / 2;
        foreach (var (p, r) in new[] { (one, r1), (two, r2) })
        {
            double s = r * OpenReels.PackSpread;
            dc.PushTransform(new RotateTransform(p.Angle, p.X, p.Y));
            if (Layer(OpenReels.Pack(_kind)) is { } pack) dc.DrawImage(pack, new Rect(p.X - s, p.Y - s, 2 * s, 2 * s));
            if (Layer(OpenReels.Hub(from, false)) is { } hub) dc.DrawImage(hub, new Rect(p.X - h, p.Y - h, 2 * h, 2 * h));
            dc.Pop();
        }
        uint c = OpenReels.TapeColor(_kind);
        var points = Array.ConvertAll(Wreck.Tape(_wreck, one, two, r1, r2), p => new Point(p.X, p.Y));
        var line = new StreamGeometry();
        using (var g = line.Open()) { g.BeginFigure(points[0], false, false); g.PolyLineTo(points[1..], true, true); }
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)), 2) { LineJoin = PenLineJoin.Round }, line);

        var front = Wreck.Front(_wreck, OnSide);
        if (front.X > 1400 || front.Y > 2200) return;
        dc.PushTransform(new TranslateTransform(front.X - 360, front.Y - 640));
        dc.PushTransform(new RotateTransform(front.Angle, 360, 640));
        if ((open ? Layer(OpenReels.Front(_kind)) : body) is { } face) dc.DrawImage(face, whole);
        var model = CassetteLayout.TextModelFor(_kind);
        DrawTapeText(dc, model, _title, model.TitleBaseline);
        if (model.ArtistBaseline is int artist) DrawTapeText(dc, model, _artist, artist);
        DrawHoles(dc, true);
        dc.Pop();
        dc.Pop();
    }

    private void DrawHoles(DrawingContext dc, bool all)
    {
        var places = Screws.Places(_kind);
        for (int i = 0; i < places.Length; i++)
            if (all || _screws.Out.Contains(i)) dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(6, 6, 6)), null, new Point(places[i].X, places[i].Y), 16, 16);
    }

    private readonly OpenReels _open = new();             // кассеты с прозрачным окном
    private double _played;

    /// <summary>Доля сыгранного, 0…1: сколько плёнки уже на правой катушке.</summary>
    public double Played
    {
        set
        {
            if (_scrubbing || Math.Abs(value - _played) < 0.0005) return;        // ползунок в руке главнее музыки
            _played = value;
            InvalidateVisual();
        }
    }

    private bool _scrubbing;

    /// <summary>Ползунок перемотки в руке: катушки и мотки идут строго за ним. null — отпустили.</summary>
    public void Scrub(double? to)
    {
        if (to is not { } place) { _scrubbing = false; InvalidateVisual(); return; }
        place = Math.Clamp(place, 0, 1);
        _scrubbing = true;
        if (OpenReels.Has(_kind)) _open.Scrub(Environment.TickCount64, _kind, _played, place);
        else _animator.Turn(360 * OpenReels.ScrubTurns * (place - _played));
        _played = place;
        InvalidateVisual();
    }

    /// <summary>Лента сейчас: скорость, сколько секунд её набралось лишней, жуёт ли.</summary>
    public Func<(double Speed, double Lag, bool Chewing)>? Tape { get; set; }
    /// <summary>Какую катушку держат мышью: приёмную, подающую; null — никакую.</summary>
    public bool? Held { get; set; }

    /// <summary>Слой: цвет из «.jpg», прозрачность из «_a.png».</summary>
    private BitmapSource? Layer(string path)
    {
        if (_pictures.TryGetValue(path, out var bmp)) return bmp;
        var color = TryLoad("assets/" + path + ".jpg");
        var mask = TryLoad("assets/" + path + "_a.png");
        if (color is not null && mask is not null)
        {
            var rgb = new FormatConvertedBitmap(color, PixelFormats.Bgra32, null, 0);
            var gray = new FormatConvertedBitmap(mask, PixelFormats.Gray8, null, 0);
            int w = rgb.PixelWidth, h = rgb.PixelHeight;
            var px = new byte[w * h * 4];
            var a = new byte[w * h];
            rgb.CopyPixels(px, w * 4, 0);
            gray.CopyPixels(a, w, 0);
            for (int i = 0; i < a.Length; i++) px[i * 4 + 3] = a[i];
            bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            bmp.Freeze();
        }
        return _pictures[path] = bmp;
    }

    private void DrawPacks(DrawingContext dc)
    {
        if (Layer(OpenReels.Pack(_kind)) is not { } pack) return;
        const double x = OpenReels.CenterX;
        var (supply, takeUp) = OpenReels.Packs(_kind, _played);
        foreach (var (y, radius) in new[] { (OpenReels.SupplyY, supply), (OpenReels.TakeUpY, takeUp) })
        {
            double r = radius * OpenReels.PackSpread;
            dc.DrawImage(pack, new Rect(x - r, y - r, 2 * r, 2 * r));
        }
    }

    /// <summary>Закрытая кассета: в окошке между катушками левый моток убывает, правый растёт.</summary>
    private void DrawWindow(DrawingContext dc)
    {
        var (frame, corner, back, front) = OpenReels.Window(_kind);
        var place = new Rect(frame.Left, frame.Top, frame.Width, frame.Height);
        dc.PushClip(new RectangleGeometry(place, corner, corner));
        if (Layer(back) is { } grid) dc.DrawImage(grid, place);
        DrawPacks(dc);
        if (Layer(front) is { } glass) dc.DrawImage(glass, place);
        dc.Pop();
    }

    /// <summary>Прозрачная кассета по слоям: задний пластик, мотки, лента, катушки, корпус с вырезом.</summary>
    private void DrawOpen(DrawingContext dc)
    {
        var whole = new Rect(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight);
        if (Layer(OpenReels.Back(_kind)) is { } back) dc.DrawImage(back, whole);
        DrawPacks(dc);
        uint c = OpenReels.TapeColor(_kind);
        var pen = new Pen(new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)), OpenReels.TapeWidth) { LineJoin = PenLineJoin.Round };
        foreach (var strand in _open.Strands(_kind, _played, _torn))
        {
            var points = Array.ConvertAll(strand, p => new Point(p.X, p.Y));
            var line = new StreamGeometry();
            using (var g = line.Open()) { g.BeginFigure(points[0], false, false); g.PolyLineTo(points[1..], true, true); }
            dc.DrawGeometry(null, pen, line);
        }
        const double x = OpenReels.CenterX;
        double h = OpenReels.HubSize(_kind) / 2;
        foreach (var (y, angle, last) in new[] { (OpenReels.SupplyY, _open.SupplyAngle, false), (OpenReels.TakeUpY, _open.TakeUpAngle, true) })
        {
            if (Layer(OpenReels.Hub(_kind, last)) is not { } hub) continue;
            dc.PushTransform(new RotateTransform(-angle, x, y));
            dc.DrawImage(hub, new Rect(x - h, y - h, 2 * h, 2 * h));
            dc.Pop();
        }
        if (Layer(OpenReels.Front(_kind)) is { } front) dc.DrawImage(front, whole);
    }

    public void SetPlayState(PlayState state)
    {
        _animator.SetState(state);
        if (_animator.IsRunning) _timer.Start();
        else _timer.Stop();
        InvalidateVisual();
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        if (Tape?.Invoke() is { } tape) _open.Sense(tape.Speed, tape.Lag, tape.Chewing, Held);
        if (_scrubbing)
        {
            _open.Settle(now);
            _animator.Turn(0);                                   // время под ползунком не копится
            InvalidateVisual();
            return;
        }
        if (!_animator.IsRunning) { _timer.Stop(); return; }
        _animator.Rate = Rate?.Invoke() ?? 1;
        _open.Advance(now, _animator, _kind, _played, _torn);
        if (_animator.Advance(now) || OpenReels.Has(_kind)) InvalidateVisual();
    }

    private static string Path_(params string[] parts) => string.Join("/", parts);

    private BitmapSource? Picture(string name)
    {
        if (_pictures.TryGetValue(name, out var bmp)) return bmp;
        string path = Path_("assets", "cassette", "pictures", name + ".jpg");
        bmp = TryLoad(path);
        _pictures[name] = bmp;
        return bmp;
    }

    private BitmapSource?[] ReelFrames(string style)
    {
        if (_reels.TryGetValue(style, out var frames)) return frames;
        frames = new BitmapSource?[CassetteLayout.FrameCount];
        for (int i = 0; i < frames.Length; i++)
            frames[i] = TryLoad(Path_("assets", "cassette", "reels", style, $"frame_{i:00}.jpg"));
        _reels[style] = frames;
        return frames;
    }

    private static BitmapSource? TryLoad(string path)
    {
        try
        {
            using var stream = AppAssets.Open(path);
            if (stream is null) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception)
        {
            return null;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));   // прозрачный: под кассетой видно размытый фон
        if (w < 4 || h < 4) return;

        // область, которую вписываем в элемент: весь холст или только корпус без чёрных полей
        Rect fit = CropToBody ? BodyRect : new Rect(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight);
        double scale = Math.Min(w / fit.Width, h / fit.Height);
        double ox = (w - fit.Width * scale) / 2 - fit.X * scale;
        double oy = (h - fit.Height * scale) / 2 - fit.Y * scale;
        (_ox, _oy, _scale) = (ox, oy, scale);

        dc.PushTransform(new TranslateTransform(ox, oy));
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.PushClip(CropToBody
            ? new RectangleGeometry(fit, 18, 18)
            : new RectangleGeometry(new Rect(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight)));

        if (_wreck > 0) { DrawWreck(dc); dc.Pop(); dc.Pop(); dc.Pop(); return; }

        // 1) корпус
        bool open = OpenReels.Has(_kind);
        if (open) DrawOpen(dc);
        var body = open ? null : Picture(CassetteChoice.FileName(_kind));
        if (body is not null)
            dc.DrawImage(body, new Rect(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight));

        // 2) текст на наклейке
        var model = CassetteLayout.TextModelFor(_kind);
        DrawTapeText(dc, model, _title, model.TitleBaseline);
        if (model.ArtistBaseline is int artistBaseline) DrawTapeText(dc, model, _artist, artistBaseline);

        // 3) катушки поверх (у прозрачной они уже нарисованы)
        if (open) { DrawHoles(dc, false); dc.Pop(); dc.Pop(); dc.Pop(); return; }
        var frames = ReelFrames(CassetteChoice.ReelStyle(_kind));
        var frame = frames[Math.Clamp(_animator.Level, 0, frames.Length - 1)];
        var reel = CassetteLayout.ReelFrame;
        var place = new Rect(reel.Left, reel.Top, reel.Width, reel.Height);
        if (_torn && frames[Math.Clamp(_stuck, 0, frames.Length - 1)] is { } stuck)
        {
            // порванная плёнка: нижняя катушка стоит, верхняя крутится вхолостую
            dc.DrawImage(stuck, place);
            if (frame is not null)
            {
                dc.PushClip(new RectangleGeometry(new Rect(place.X, place.Y, place.Width, place.Height / 2)));
                dc.DrawImage(frame, place);
                dc.Pop();
            }
        }
        else if (frame is not null) dc.DrawImage(frame, place);
        DrawWindow(dc);
        DrawHoles(dc, false);

        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    /// <summary>
    /// Порт drawMetaData(): translate(frame.left, frame.bottom) → rotate(−90°) → drawText(0, baseline).
    /// Текст идёт снизу вверх, baseline отсчитывается вправо от левой границы рамки.
    /// </summary>
    private void DrawTapeText(DrawingContext dc, CassetteTextModel model, string text, int? baseline)
    {
        if (baseline is null) return;

        string upper = string.IsNullOrWhiteSpace(text) ? CassetteLayout.UnknownTitle : text.ToUpperInvariant();
        double available = model.Frame.Height;

        var ink = new SolidColorBrush(Color.FromRgb((byte)(model.Color >> 16), (byte)(model.Color >> 8), (byte)model.Color));
        var formatted = new FormattedText(upper, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            _typeface, model.TextSize, ink, 1.0);

        if (formatted.Width > available)
        {
            while (upper.Length > 1)
            {
                upper = upper[..^1];
                formatted = new FormattedText(upper + "…", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeface, model.TextSize, ink, 1.0);
                if (formatted.Width <= available) break;
            }
        }

        dc.PushTransform(new TranslateTransform(model.Frame.Left, model.Frame.Bottom));
        dc.PushTransform(new RotateTransform(-90));
        dc.DrawText(formatted, new Point(0, baseline.Value - formatted.Baseline));
        dc.Pop();
        dc.Pop();
    }
}
