using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CoreAnimation;
using CoreFoundation;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Cassette;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>
/// Кассета слоями в координатах 720×1280, вписанная по корпусу: задний пластик, мотки, лента, катушки, корпус с надписями.
/// Слои двигает система на видеочипе, поэтому перерисовывать картинки каждый кадр не нужно.
/// У закрытой кассеты катушки — готовые кадры, а мотки видны в окошке между ними.
/// </summary>
public sealed class CassetteView : UIView
{
    private static readonly CGRect Body = new(0, 104, 720, 1148), Whole = new(0, 0, 720, 1280);
    private readonly ReelAnimator _animator = new();
    private readonly OpenReels _open = new();
    private readonly Screws _screws = new();
    private readonly UIView _clip = new() { ClipsToBounds = true }, _canvas = new(Whole), _face = new(Whole);
    private readonly UILabel _title = new(), _artist = new();
    private readonly CALayer _under = new(), _shade = new(), _packA = new(), _packB = new(), _hubA = new(), _hubB = new();
    private readonly CAShapeLayer _tape = new();
    private readonly CALayer _reelTop = new(), _reelBottom = new(), _window = new(), _windowBack = new(), _windowA = new(), _windowB = new(), _windowFront = new();

    private CGImage?[] _frames = Array.Empty<CGImage?>();
    private string _style = "", _name = "", _by = "";
    private CassetteKind? _kind;
    private CGImage? _body, _spareHub;
    private Layers? _layers;
    private CADisplayLink? _link;
    private double _played, _wreck, _wreckAt;
    private int _stuck;
    private bool _torn, _scrubbing, _holding, _heldTakeUp;
    private string? _wreckTrack;
    private NSTimer? _press;

    private sealed record Layers(CassetteKind Kind, CGImage? Back, CGImage? Pack, CGImage? Supply, CGImage? TakeUp, CGImage? Front);
    private static readonly List<Layers> Recent = new();        // две последние

    /// <summary>Во сколько раз катушки быстрее обычного: палец тормозит, мотор подтягивает.</summary>
    public Func<double>? Rate { get; set; }
    /// <summary>Лента сейчас: скорость, сколько секунд её набралось лишней, жуёт ли.</summary>
    public Func<(double Speed, double Lag, bool Chewing)>? Tape { get; set; }
    public bool ReelsTouchable { get; set; }
    /// <summary>Палец на катушке: сила 0…1; 0 — отпустили.</summary>
    public event Action<float>? ReelHeld;
    public bool Holding => _holding;
    public bool Apart { get; private set; }

    public CassetteView()
    {
        AddSubview(_clip);
        _clip.AddSubview(_canvas);
        foreach (var layer in new[] { _under, _packA, _packB, _tape, _hubA, _hubB }) _canvas.Layer.AddSublayer(layer);
        _under.Frame = Whole;
        _shade.Frame = Whole;
        _shade.BackgroundColor = UIColor.FromWhiteAlpha(0, 0.8f).CGColor;
        _under.AddSublayer(_shade);
        _tape.Frame = Whole;
        _tape.FillColor = null;
        _tape.LineJoin = CAShapeLayer.JoinRound;
        _tape.LineCap = CAShapeLayer.CapRound;
        _canvas.AddSubview(_face);
        _face.AddSubview(_title);
        _face.AddSubview(_artist);

        var r = CassetteLayout.ReelFrame;
        _reelTop.Frame = new CGRect(r.Left, r.Top, r.Width, r.Height / 2.0);
        _reelBottom.Frame = new CGRect(r.Left, r.Top + r.Height / 2.0, r.Width, r.Height / 2.0);
        _reelTop.ContentsRect = new CGRect(0, 0, 1, 0.5);
        _reelBottom.ContentsRect = new CGRect(0, 0.5, 1, 0.5);
        _window.MasksToBounds = true;
        foreach (var layer in new[] { _reelTop, _reelBottom, _window }) _face.Layer.AddSublayer(layer);
        foreach (var layer in new[] { _windowBack, _windowA, _windowB, _windowFront }) _window.AddSublayer(layer);

        var hold = new UILongPressGestureRecognizer(Held) { MinimumPressDuration = 0.16, AllowableMovement = 12 };
        hold.ShouldBegin = g => ReelsTouchable && _wreck == 0 && OnReels(g.LocationInView(_canvas));
        AddGestureRecognizer(hold);
    }

    // ─── палец на катушке ────────────────────────────────────────────────────
    private bool OnReels(CGPoint p)
    {
        if (_kind is not { } kind) return false;
        if (OpenReels.Has(kind))
        {
            if (OpenReels.At(kind, p.X, p.Y) is not { } side) return false;
            _heldTakeUp = side;
            return true;
        }
        var r = CassetteLayout.ReelFrame;
        return p.X > r.Left - 40 && p.X < r.Right + 40 && p.Y > r.Top - 20 && p.Y < r.Bottom + 20;
    }

    private void Held(UILongPressGestureRecognizer g)
    {
        if (g.State == UIGestureRecognizerState.Began)
        {
            double from = CAAnimation.CurrentMediaTime();
            _holding = true;
            // силы нажатия у экрана нет: чем дольше держат, тем сильнее тормозит
            _press = NSTimer.CreateRepeatingScheduledTimer(0.05, _ => ReelHeld?.Invoke((float)Math.Min(1, 0.35 + 0.65 * (CAAnimation.CurrentMediaTime() - from) / 1.4)));
        }
        else if (g.State is UIGestureRecognizerState.Ended or UIGestureRecognizerState.Cancelled or UIGestureRecognizerState.Failed)
        {
            _press?.Invalidate();
            _press = null;
            if (!_holding) return;
            _holding = false;
            ReelHeld?.Invoke(0);
        }
    }

    /// <summary>Точка вида: null — не винт, true — выкручен последний.</summary>
    public bool? Unscrew(CGPoint at)
    {
        if (_kind is not { } kind) return null;
        var p = ConvertPointToView(at, _canvas);
        return _screws.Tap(kind, p.X, p.Y, ReelAnimator.Now);
    }

    // ─── состояние ───────────────────────────────────────────────────────────
    public bool Torn
    {
        get => _torn;
        set
        {
            if (_torn == value) return;
            _torn = value;
            _stuck = _animator.Level;
            Redraw();
        }
    }

    /// <summary>Развалить или собрать. Другой трек — сразу готовый вид, без полёта.</summary>
    public void SetApart(bool apart, string track)
    {
        bool same = track == _wreckTrack;
        _wreckTrack = track;
        double goal = apart ? Wreck.Length : 0;
        if (!same && _wreck != goal) { _wreck = goal; Apart = apart; Redraw(); }
        if (Apart == apart) return;
        Apart = apart;
        _wreckAt = ReelAnimator.Now;
        Run();
    }

    /// <summary>Доля сыгранного, 0…1: сколько плёнки уже на правой катушке.</summary>
    public double Played
    {
        set
        {
            if (_scrubbing || Math.Abs(value - _played) < 0.0005) return;          // ползунок в руке главнее музыки
            _played = value;
            if (_link is null) Redraw();
        }
    }

    /// <summary>Ползунок перемотки в руке: катушки и мотки идут строго за ним. null — отпустили.</summary>
    public void Scrub(double? to)
    {
        if (to is not { } place || _kind is not { } kind) { _scrubbing = false; Redraw(); return; }
        place = Math.Clamp(place, 0, 1);
        _scrubbing = true;
        if (OpenReels.Has(kind)) _open.Scrub(ReelAnimator.Now, kind, _played, place);
        else _animator.Turn(360 * OpenReels.ScrubTurns * (place - _played));
        _played = place;
        Run();
        Redraw();
    }

    public PlayState PlayState { set { _animator.SetState(value); if (_animator.IsRunning) Run(); } }

    public void Show(CassetteKind kind, string title, string artist)
    {
        if (_kind != kind)
        {
            _kind = kind;
            _animator.Reset();
            _body = UIImage.FromFile(Files.Asset("cassette/pictures/" + CassetteChoice.FileName(kind) + ".jpg"))?.CGImage;
            string style = CassetteChoice.ReelStyle(kind);
            if (!OpenReels.Has(kind) && style != _style)
            {
                _style = style;
                _frames = new CGImage?[CassetteLayout.FrameCount];
                for (int i = 0; i < _frames.Length; i++) _frames[i] = UIImage.FromFile(Files.Asset($"cassette/reels/{style}/frame_{i:00}.jpg"))?.CGImage;
            }
            LoadLayers(kind);
            Dress();
        }
        else if (title == _name && artist == _by) return;
        (_name, _by) = (title, artist);
        var model = CassetteLayout.TextModelFor(kind);
        Write(_title, model, title, model.TitleBaseline);
        Write(_artist, model, artist, model.ArtistBaseline);
        Redraw();
    }

    /// <summary>Надпись снизу вверх: базовая линия отсчитывается вправо от левого края рамки.</summary>
    private static void Write(UILabel label, CassetteTextModel model, string text, int? baseline)
    {
        label.Hidden = baseline is null;
        if (baseline is null) return;
        label.Transform = CGAffineTransform.MakeIdentity();
        label.Font = UIFont.SystemFontOfSize(model.TextSize, UIFontWeight.Medium);
        label.TextColor = Skin.Rgb(model.Color);
        label.Text = string.IsNullOrWhiteSpace(text) ? CassetteLayout.UnknownTitle : text.ToUpperInvariant();
        label.LineBreakMode = UILineBreakMode.TailTruncation;
        nfloat height = label.Font.LineHeight;
        label.Bounds = new CGRect(0, 0, model.Frame.Height, height);
        label.Center = new CGPoint(model.Frame.Left + baseline.Value - label.Font.Ascender + height / 2, model.Frame.Top + model.Frame.Height / 2.0);
        label.Transform = CGAffineTransform.MakeRotation(-(nfloat)Math.PI / 2);
    }

    // ─── слои прозрачной кассеты ─────────────────────────────────────────────
    private void LoadLayers(CassetteKind kind)
    {
        lock (Recent) _layers = Recent.Find(l => l.Kind == kind);
        if (_layers is not null) return;
        Task.Run(() =>
        {
            Layers made;
            if (OpenReels.Has(kind))
            {
                string one = OpenReels.Hub(kind, false), two = OpenReels.Hub(kind, true);
                var supply = Masked(one);
                made = new(kind, Masked(OpenReels.Back(kind)), Masked(OpenReels.Pack(kind)), supply, one == two ? supply : Masked(two), Masked(OpenReels.Front(kind)));
            }
            else
            {
                var window = OpenReels.Window(kind);
                made = new(kind, Masked(window.Back), Masked(OpenReels.Pack(kind)), null, null, Masked(window.Front));
            }
            lock (Recent)
            {
                Recent.RemoveAll(l => l.Kind == kind);
                Recent.Add(made);
                if (Recent.Count > 2) Recent.RemoveAt(0);
            }
            DispatchQueue.MainQueue.DispatchAsync(() => { if (_kind == kind) { _layers = made; Dress(); Redraw(); } });
        });
    }

    /// <summary>Цвет из «.jpg», прозрачность из «_a.png» (серая картинка).</summary>
    private static CGImage? Masked(string name)
    {
        try
        {
            using var color = UIImage.FromFile(Files.Asset(name + ".jpg"));
            using var mask = UIImage.FromFile(Files.Asset(name + "_a.png"));
            if (color?.CGImage is not { } picture || mask?.CGImage is not { } alpha) return color?.CGImage;
            int w = (int)picture.Width, h = (int)picture.Height;
            using var gray = CGColorSpace.CreateDeviceGray();
            using var flat = new CGBitmapContext(null, w, h, 8, w, gray, CGImageAlphaInfo.None);
            flat.DrawImage(new CGRect(0, 0, w, h), alpha);
            using var cut = flat.ToImage();
            using var rgb = CGColorSpace.CreateDeviceRGB();
            using var canvas = new CGBitmapContext(null, w, h, 8, w * 4, rgb, CGImageAlphaInfo.PremultipliedLast);
            canvas.ClipToMask(new CGRect(0, 0, w, h), cut!);
            canvas.DrawImage(new CGRect(0, 0, w, h), picture);
            return canvas.ToImage();
        }
        catch (Exception ex) { Files.Log("cassette layer " + name + ": " + ex.Message); return null; }
    }

    /// <summary>Разложить картинки по слоям: то, что от кадра к кадру не меняется.</summary>
    private void Dress()
    {
        if (_kind is not { } kind) return;
        var l = _layers is { } ready && ready.Kind == kind ? ready : null;
        bool open = OpenReels.Has(kind);
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        // пока слои не готовы, показана готовая картинка
        _face.Layer.Contents = open && l is not null ? l.Front : _body;
        _under.Contents = open ? l?.Back : _body;
        _shade.Hidden = open;
        _packA.Contents = _packB.Contents = _windowA.Contents = _windowB.Contents = l?.Pack;
        _spareHub ??= open ? null : Masked(OpenReels.Hub(CassetteKind.EcpExtra, false));
        _hubA.Contents = open ? l?.Supply : _spareHub;
        _hubB.Contents = open ? l?.TakeUp : _spareHub;
        _tape.StrokeColor = Skin.Argb(0xFF000000 | OpenReels.TapeColor(kind)).CGColor;
        if (!open)
        {
            var (frame, corner, _, _) = OpenReels.Window(kind);
            _window.Frame = new CGRect(frame.Left, frame.Top, frame.Width, frame.Height);
            _window.CornerRadius = (nfloat)corner;
            _windowBack.Frame = _windowFront.Frame = new CGRect(0, 0, frame.Width, frame.Height);
            (_windowBack.Contents, _windowFront.Contents) = (l?.Back, l?.Front);
        }
        CATransaction.Commit();
    }

    // ─── кадр ────────────────────────────────────────────────────────────────
    private void Run()
    {
        if (_link is not null || Window is null) return;
        _link = CADisplayLink.Create(Tick);
        _link.PreferredFrameRateRange = CAFrameRateRange.Create(30, 120, 60);
        _link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
    }

    private void Halt() { _link?.Invalidate(); _link = null; }

    public override void MovedToWindow()
    {
        base.MovedToWindow();
        if (Window is null) Halt();
        else if (_animator.IsRunning || _wreck != (Apart ? Wreck.Length : 0)) { _wreckAt = ReelAnimator.Now; Run(); }
    }

    private void Tick()
    {
        if (_kind is not { } kind) return;
        double now = ReelAnimator.Now, goal = Apart ? Wreck.Length : 0;
        _screws.Expire(kind, now);
        if (_wreck != goal)
        {
            double step = Math.Min(50, now - _wreckAt) / 1000;
            _wreckAt = now;
            _wreck = Apart ? Math.Min(goal, _wreck + step) : Math.Max(goal, _wreck - step * 2.2);
        }
        else if (_wreck > 0) { Halt(); return; }
        else
        {
            if (Tape?.Invoke() is { } tape) _open.Sense(tape.Speed, tape.Lag, tape.Chewing, _holding ? _heldTakeUp : null);
            if (_scrubbing) { _open.Settle(now); _animator.Turn(0); }                // время под ползунком не копится
            else if (_animator.IsRunning)
            {
                _animator.Rate = Rate?.Invoke() ?? 1;
                _open.Advance(now, _animator, kind, _played, _torn);
                _animator.Advance(now);
            }
            else Halt();
        }
        if (!Hidden) Redraw();
    }

    private static void Put(CALayer layer, double x, double y, double half, double degrees = 0)
    {
        layer.Bounds = new CGRect(0, 0, half * 2, half * 2);
        layer.Position = new CGPoint(x, y);
        layer.AffineTransform = CGAffineTransform.MakeRotation((nfloat)(degrees * Math.PI / 180));
    }

    private void Redraw()
    {
        if (_kind is not { } kind) return;
        bool open = OpenReels.Has(kind), ready = _layers?.Kind == kind, wreck = _wreck > 0;
        CATransaction.Begin();
        CATransaction.DisableActions = true;                    // без плавного перехода между кадрами
        _under.Hidden = !(wreck || open && ready);
        _packA.Hidden = _packB.Hidden = _tape.Hidden = _hubA.Hidden = _hubB.Hidden = _under.Hidden;
        _reelTop.Hidden = _reelBottom.Hidden = open || wreck;
        _window.Hidden = open || wreck || !ready;
        var (supply, takeUp) = OpenReels.Packs(kind, _played);
        if (wreck) DrawWreck(kind, open, supply, takeUp);
        else
        {
            _under.AffineTransform = _face.Layer.AffineTransform = CGAffineTransform.MakeIdentity();
            if (open && ready)
            {
                Put(_packA, OpenReels.CenterX, OpenReels.SupplyY, supply * OpenReels.PackSpread);
                Put(_packB, OpenReels.CenterX, OpenReels.TakeUpY, takeUp * OpenReels.PackSpread);
                double half = OpenReels.HubSize(kind) / 2;
                Put(_hubA, OpenReels.CenterX, OpenReels.SupplyY, half, -_open.SupplyAngle);
                Put(_hubB, OpenReels.CenterX, OpenReels.TakeUpY, half, -_open.TakeUpAngle);
                Thread(_open.Strands(kind, _played, _torn), OpenReels.TapeWidth);
            }
            else if (!open && _frames.Length > 0)
            {
                // порванная плёнка: нижняя катушка стоит, верхняя крутится вхолостую
                _reelTop.Contents = _frames[Math.Clamp(_animator.Level, 0, _frames.Length - 1)];
                _reelBottom.Contents = _frames[Math.Clamp(_torn ? _stuck : _animator.Level, 0, _frames.Length - 1)];
                var at = _window.Frame;
                Put(_windowA, OpenReels.CenterX - at.X, OpenReels.SupplyY - at.Y, supply * OpenReels.PackSpread);
                Put(_windowB, OpenReels.CenterX - at.X, OpenReels.TakeUpY - at.Y, takeUp * OpenReels.PackSpread);
            }
        }
        CATransaction.Commit();
    }

    private void Thread(IEnumerable<(double X, double Y)[]> strands, double width)
    {
        using var path = new CGPath();
        foreach (var strand in strands)
        {
            path.MoveToPoint((nfloat)strand[0].X, (nfloat)strand[0].Y);
            for (int i = 1; i < strand.Length; i++) path.AddLineToPoint((nfloat)strand[i].X, (nfloat)strand[i].Y);
        }
        _tape.LineWidth = (nfloat)width;
        _tape.Path = path;
    }

    private void DrawWreck(CassetteKind kind, bool open, double r1, double r2)
    {
        bool side = Superview is CassetteHost { Lying: true };
        _under.AffineTransform = CGAffineTransform.MakeRotation((nfloat)(Wreck.Tilt(_wreck) * Math.PI / 180));
        var (one, two) = Wreck.Reels(_wreck, side, r1, r2);
        Put(_packA, one.X, one.Y, r1 * OpenReels.PackSpread, one.Angle);
        Put(_packB, two.X, two.Y, r2 * OpenReels.PackSpread, two.Angle);
        double half = OpenReels.HubSize(open ? kind : CassetteKind.EcpExtra) / 2;
        Put(_hubA, one.X, one.Y, half, one.Angle);
        Put(_hubB, two.X, two.Y, half, two.Angle);
        Thread(new[] { Wreck.Tape(_wreck, one, two, r1, r2) }, 2);
        // передняя половина уезжает вниз вместе с надписями
        var front = Wreck.Front(_wreck, side);
        var move = CGAffineTransform.MakeRotation((nfloat)(front.Angle * Math.PI / 180));
        (move.Tx, move.Ty) = ((nfloat)(front.X - 360), (nfloat)(front.Y - 640));
        _face.Layer.AffineTransform = move;
    }

    /// <summary>Плёнку зажевало: катушки встают, дёргаются и догоняют, корпус вздрагивает.</summary>
    public void Jolt(float power, Func<bool> playing)
    {
        PlayState = PlayState.Paused;
        NSTimer.CreateScheduledTimer(0.42, _ => { if (playing()) PlayState = PlayState.FastForward; });
        NSTimer.CreateScheduledTimer(0.9, _ => PlayState = playing() ? PlayState.Playing : PlayState.Paused);
        var shake = CAKeyFrameAnimation.FromKeyPath("transform.translation.x");
        nfloat way = 7 * (0.5f + power);
        shake.Values = new NSObject[] { new NSNumber(0), new NSNumber(way), new NSNumber(-way * 0.7), new NSNumber(way * 0.4), new NSNumber(-way * 0.2), new NSNumber(0) };
        shake.Duration = 0.38;
        shake.Additive = true;
        _clip.Layer.AddAnimation(shake, "jolt");
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        if (Bounds.Width < 4 || Bounds.Height < 4) return;
        nfloat k = (nfloat)Math.Min(Bounds.Width / Body.Width, Bounds.Height / Body.Height);
        _clip.Bounds = new CGRect(0, 0, Body.Width * k, Body.Height * k);
        _clip.Center = new CGPoint(Bounds.GetMidX(), Bounds.GetMidY());
        _clip.Layer.CornerRadius = 18 * k;
        _canvas.Transform = CGAffineTransform.MakeScale(k, k);
        _canvas.Center = new CGPoint(360 * k, (640 - Body.Y) * k);
        // надписи рисуются в мелком масштабе холста: просим столько точек, сколько видно на экране
        nfloat scale = (nfloat)Math.Max(1, k * TraitCollection.DisplayScale);
        _title.ContentScaleFactor = _artist.ContentScaleFactor = _tape.ContentsScale = scale;
    }
}

/// <summary>Место кассеты: в узком стоит, в широком (телефон боком) ложится.</summary>
public sealed class CassetteHost : UIView
{
    public CassetteView Cassette { get; } = new();
    public bool Lying { get; private set; }

    public CassetteHost()
    {
        AddSubview(Cassette);
        (Layer.ShadowOpacity, Layer.ShadowRadius, Layer.ShadowOffset) = (0.5f, 14, new CGSize(0, 6));
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        double w = Bounds.Width, h = Bounds.Height;
        Lying = w > h * 1.05;
        Cassette.Transform = CGAffineTransform.MakeRotation(Lying ? (nfloat)Math.PI / 2 : 0);
        Cassette.Bounds = Lying ? new CGRect(0, 0, h, w) : new CGRect(0, 0, w, h);
        Cassette.Center = new CGPoint(w / 2, h / 2);
        // тень от прямоугольника корпуса: без контура система считала бы её по картинке каждый кадр
        double k = Math.Min((Lying ? h : w) / 720, (Lying ? w : h) / 1148);
        double cw = (Lying ? 1148 : 720) * k, ch = (Lying ? 720 : 1148) * k;
        Layer.ShadowPath = UIBezierPath.FromRoundedRect(new CGRect((w - cw) / 2, (h - ch) / 2, cw, ch), (nfloat)(18 * k)).CGPath;
    }
}
