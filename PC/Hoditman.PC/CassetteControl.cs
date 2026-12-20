using System;
using System.Collections.Generic;
using System.Globalization;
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
        set { if (_kind != value) { _kind = value; _animator.Reset(); InvalidateVisual(); } }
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

    /// <summary>Скорость катушек, пока их держат: 1 — как при игре.</summary>
    public void SetSpeed(double speed)
    {
        if (speed <= 0.02) { _animator.Stop(); _timer.Stop(); InvalidateVisual(); return; }
        _animator.Start(3000 / speed, reversed: false);
        _timer.Start();
    }

    /// <summary>Точка элемента лежит на катушках.</summary>
    public bool OnReels(Point p)
    {
        double cx = (p.X - _ox) / _scale, cy = (p.Y - _oy) / _scale;
        var r = CassetteLayout.ReelFrame;
        return cx > r.Left - 40 && cx < r.Left + r.Width + 40 && cy > r.Top - 20 && cy < r.Top + r.Height + 20;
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
        if (!_animator.IsRunning) { _timer.Stop(); return; }
        if (_animator.Advance(Environment.TickCount64)) InvalidateVisual();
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

        // 1) корпус
        var body = Picture(CassetteChoice.FileName(_kind));
        if (body is not null)
            dc.DrawImage(body, new Rect(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight));

        // 2) текст на наклейке
        var model = CassetteLayout.TextModelFor(_kind);
        DrawTapeText(dc, model, _title, model.TitleBaseline);
        if (model.ArtistBaseline is int artistBaseline) DrawTapeText(dc, model, _artist, artistBaseline);

        // 3) катушки поверх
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

        var formatted = new FormattedText(upper, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            _typeface, model.TextSize, new SolidColorBrush(Color.FromRgb(20, 20, 20)), 1.0);

        if (formatted.Width > available)
        {
            while (upper.Length > 1)
            {
                upper = upper[..^1];
                formatted = new FormattedText(upper + "…", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeface, model.TextSize, new SolidColorBrush(Color.FromRgb(20, 20, 20)), 1.0);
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
