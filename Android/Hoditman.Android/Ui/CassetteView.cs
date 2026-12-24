using System;
using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.Views;
using Hoditman.Core.Cassette;

using Path = Android.Graphics.Path;

namespace Hoditman.Droid.Ui;

/// <summary>
/// Экран кассеты — порт отрисовки плеера Hoditman (CassetteTape*Parts из прошивки).
/// Рисуем в системе координат 720×1280 и вписываем в размер вида без искажений,
/// обрезая по корпусу (строки 104…1260 холста) — как CassetteControl в Windows-версии.
/// </summary>
public sealed class CassetteView : View
{
    private readonly ReelAnimator _animator = new();
    private readonly Paint _textPaint;
    private readonly Paint _imagePaint = new(PaintFlags.FilterBitmap | PaintFlags.AntiAlias);

    private CassetteKind _kind = CassetteKind.Chf;
    private string _title = "";
    private string _artist = "";
    private Bitmap? _body;
    private Bitmap?[] _frames = Array.Empty<Bitmap?>();
    private readonly OpenReels _open = new();         // кассеты с прозрачным окном
    private Layers? _layers;

    /// <summary>Слои прозрачной кассеты. Собираются в фоне; пока их нет, показана готовая картинка.</summary>
    private sealed record Layers(CassetteKind Kind, Bitmap? Back, Bitmap? Pack, Bitmap? Supply, Bitmap? TakeUp, Bitmap? Front);

    // две последние: очередь из файлов разного качества не должна каждый раз собирать их заново
    private static readonly System.Collections.Generic.List<Layers> Recent = new();

    private void LoadLayers(CassetteKind kind)
    {
        lock (Recent) _layers = Recent.Find(l => l.Kind == kind);
        if (_layers is not null) return;
        System.Threading.Tasks.Task.Run(() =>
        {
            Layers? made = null;
            try
            {
                if (OpenReels.Has(kind))
                {
                    var supply = Masked(OpenReels.Hub(kind, false));
                    bool same = OpenReels.Hub(kind, false) == OpenReels.Hub(kind, true);
                    made = new Layers(kind, Masked(OpenReels.Back(kind)), Masked(OpenReels.Pack(kind)), supply, same ? supply : Masked(OpenReels.Hub(kind, true)), Masked(OpenReels.Front(kind)));
                }
                else
                {
                    var window = OpenReels.Window(kind);
                    made = new Layers(kind, Masked(window.Back), Masked(OpenReels.Pack(kind)), null, null, Masked(window.Front));
                }
            }
            catch (Exception ex) { Files.Log("cassette layers: " + ex.Message); }
            if (made is null) return;
            lock (Recent)
            {
                Recent.RemoveAll(l => l.Kind == kind);
                Recent.Add(made);
                if (Recent.Count > 2) Recent.RemoveAt(0);
            }
            Post(() => { if (_kind == kind) { _layers = made; Invalidate(); } });
        });
    }

    /// <summary>Цвет из «.jpg», прозрачность из «_a.png».</summary>
    private static Bitmap? Masked(string name)
    {
        using var color = Assets.Open(name + ".jpg");
        using var mask = Assets.Open(name + "_a.png");
        if (color is null || mask is null) return null;
        var options = new BitmapFactory.Options { InMutable = true, InPreferredConfig = Bitmap.Config.Argb8888 };
        var picture = BitmapFactory.DecodeStream(color, null, options);
        using var alpha = BitmapFactory.DecodeStream(mask, null, new BitmapFactory.Options { InPreferredConfig = Bitmap.Config.Argb8888 });
        if (picture is null || alpha is null) return picture;
        picture.HasAlpha = true;
        int w = picture.Width, h = picture.Height;
        const int strip = 64;
        var px = new int[w * strip];
        var a = new int[w * strip];
        for (int y = 0; y < h; y += strip)
        {
            int rows = Math.Min(strip, h - y), count = rows * w;
            picture.GetPixels(px, 0, w, 0, y, w, rows);
            alpha.GetPixels(a, 0, w, 0, y, w, rows);
            for (int i = 0; i < count; i++) px[i] = (px[i] & 0xFFFFFF) | (a[i] & 0xFF) << 24;
            picture.SetPixels(px, 0, w, 0, y, w, rows);
        }
        alpha.Recycle();
        return picture;
    }

    // ── винты и развалившаяся кассета ──────────────────────────────────────────
    private readonly Screws _screws = new();
    private double _wreck;                              // секунды полёта; 0 — цела
    private long _wreckAt;
    private Bitmap? _spareHub;
    private string? _wreckTrack;
    public bool Apart { get; private set; }

    /// <summary>Развалить или собрать. Другой трек — сразу готовый вид, без полёта.</summary>
    public void SetApart(bool apart, string track)
    {
        bool same = track == _wreckTrack;
        _wreckTrack = track;
        if (!same && _wreck != (apart ? Wreck.Length : 0)) { _wreck = apart ? Wreck.Length : 0; Invalidate(); }
        if (Apart == apart) return;
        Apart = apart;
        _wreckAt = Android.OS.SystemClock.UptimeMillis();
        Invalidate();
    }

    /// <summary>Точка экрана: null — не винт, true — выкручен последний.</summary>
    public bool? Unscrew(float rawX, float rawY)
    {
        var at = new int[2];
        GetLocationOnScreen(at);
        bool side = Rotation != 0;
        float x = side ? rawY - at[1] : rawX - at[0], y = side ? at[0] - rawX : rawY - at[1];
        var hit = _screws.Tap(_kind, (x - _ox) / _scale, (y - _oy) / _scale, Android.OS.SystemClock.UptimeMillis());
        if (hit is not null) { Invalidate(); PostDelayed(Invalidate, 12_100); }
        return hit;
    }

    private void DrawWreck(Canvas canvas, Layers? l)
    {
        bool side = Rotation != 0, open = OpenReels.Has(_kind);
        double t = _wreck;
        var whole = new RectF(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight);
        // задняя половина: у закрытой кассеты это тот же корпус, но в тени
        int save = canvas.Save();
        canvas.Rotate((float)Wreck.Tilt(t), 360, 640);
        if (open && l?.Back is not null) canvas.DrawBitmap(l.Back, null, whole, _imagePaint);
        else if (_body is not null)
        {
            using var dark = new LightingColorFilter(Color.Rgb(52, 52, 56), 0);
            _imagePaint.SetColorFilter(dark);
            canvas.DrawBitmap(_body, null, whole, _imagePaint);
            _imagePaint.SetColorFilter(null);
        }
        canvas.RestoreToCount(save);

        var (r1, r2) = OpenReels.Packs(_kind, _played);
        var (one, two) = Wreck.Reels(t, side, r1, r2);
        uint c = OpenReels.TapeColor(_kind);
        _tapePaint.SetStyle(Paint.Style.Stroke);
        _tapePaint.Color = new Color(unchecked((int)(0xFF000000 | c)));
        _tapePaint.StrokeWidth = 2;
        var hub = (open ? l?.Supply : null) ?? (_spareHub ??= Masked(OpenReels.Hub(CassetteKind.EcpExtra, false)));
        float h = (float)(OpenReels.HubSize(open ? _kind : CassetteKind.EcpExtra) / 2);
        foreach (var (p, r) in new[] { (one, r1), (two, r2) })
        {
            float x = (float)p.X, y = (float)p.Y, s = (float)(r * OpenReels.PackSpread);
            int keep = canvas.Save();
            canvas.Rotate((float)p.Angle, x, y);
            if (l?.Pack is not null) canvas.DrawBitmap(l.Pack, null, new RectF(x - s, y - s, x + s, y + s), _imagePaint);
            if (hub is not null) canvas.DrawBitmap(hub, null, new RectF(x - h, y - h, x + h, y + h), _imagePaint);
            canvas.RestoreToCount(keep);
        }
        using var tape = new Path();
        var points = Wreck.Tape(t, one, two, r1, r2);
        tape.MoveTo((float)points[0].X, (float)points[0].Y);
        for (int i = 1; i < points.Length; i++) tape.LineTo((float)points[i].X, (float)points[i].Y);
        canvas.DrawPath(tape, _tapePaint);

        // передняя половина уезжает вниз вместе с надписями
        var front = Wreck.Front(t, side);
        if (front.X > 1400 || front.Y > 2200) return;
        save = canvas.Save();
        canvas.Translate((float)(front.X - 360), (float)(front.Y - 640));
        canvas.Rotate((float)front.Angle, 360, 640);
        var face = open ? l?.Front : _body;
        if (face is not null) canvas.DrawBitmap(face, null, whole, _imagePaint);
        var model = CassetteLayout.TextModelFor(Kind);
        DrawTapeText(canvas, model, _title, model.TitleBaseline);
        if (model.ArtistBaseline is int line) DrawTapeText(canvas, model, _artist, line);
        DrawHoles(canvas, true);
        canvas.RestoreToCount(save);
    }

    /// <summary>На месте выкрученных винтов — тёмные отверстия.</summary>
    private void DrawHoles(Canvas canvas, bool all)
    {
        var places = Screws.Places(_kind);
        if (!all && _screws.Out.Count == 0) return;
        using var hole = new Paint(PaintFlags.AntiAlias) { Color = new Color(unchecked((int)0xFF060606)) };
        for (int i = 0; i < places.Length; i++)
            if (all || System.Linq.Enumerable.Contains(_screws.Out, i)) canvas.DrawCircle((float)places[i].X, (float)places[i].Y, 16, hole);
    }

    private double _played;

    private bool _scrubbing;

    /// <summary>Ползунок перемотки в руке: катушки и мотки идут строго за ним. null — отпустили.</summary>
    public void Scrub(double? to)
    {
        if (to is not { } place) { _scrubbing = false; Invalidate(); return; }
        place = Math.Clamp(place, 0, 1);
        _scrubbing = true;
        if (OpenReels.Has(_kind)) _open.Scrub(Android.OS.SystemClock.UptimeMillis(), _kind, _played, place);
        else _animator.Turn(360 * OpenReels.ScrubTurns * (place - _played));
        _played = place;
        if (!_animating) StartAnimationLoop();
        Invalidate();
    }

    /// <summary>Доля сыгранного, 0…1: сколько плёнки уже на правой катушке.</summary>
    public double Played
    {
        set
        {
            if (_scrubbing || Math.Abs(value - _played) < 0.0005) return;      // ползунок в руке главнее музыки
            _played = value;
            if (!_animating) Invalidate();
        }
    }
    private string _frameStyle = "";
    private bool _animating;
    private float _ox, _oy, _scale = 1;          // как холст 720×1280 лёг на вид
    private int _stuck;                           // кадр вставшей катушки, когда плёнка порвана

    /// <summary>Катушку можно придержать пальцем (эксперимент).</summary>
    public bool ReelsTouchable { get; set; }
    /// <summary>Палец на катушке: сила 0…1; 0 — отпустили.</summary>
    public event Action<float>? ReelHeld;
    public bool Holding => _holding;

    /// <summary>Вписывать по корпусу кассеты, без чёрных полей картинки.</summary>
    public bool CropToBody { get; set; } = true;

    /// <summary>Прозрачный фон: под кассетой видно размытую обложку.</summary>
    public bool TransparentBackground { get; set; } = true;

    private static readonly RectF BodyRect = new(0, 104, 720, 1252);   // корпус в картинках: строки 107…1248

    public CassetteView(Context context) : base(context)
    {
        _textPaint = new Paint(PaintFlags.AntiAlias);
        _textPaint.SetTypeface(Skin.Medium);
        _textPaint.Color = new Color(unchecked((int)0xFF141414));
        _textPaint.TextAlign = Paint.Align.Left;
        SetLayerType(LayerType.Hardware, null);
    }

    public CassetteKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            _animator.Reset();
            LoadPictures();
            Invalidate();
        }
    }

    public string TitleText
    {
        get => _title;
        set { _title = value ?? ""; Invalidate(); }
    }

    public string ArtistText
    {
        get => _artist;
        set { _artist = value ?? ""; Invalidate(); }
    }

    public PlayState PlayState
    {
        set
        {
            _animator.SetState(value);
            if (_animator.IsRunning && !_animating) StartAnimationLoop();
            Invalidate();
        }
    }

    /// <summary>Плёнка порвана: одна катушка крутится вхолостую, вторая стоит.</summary>
    public bool Torn
    {
        get => _torn;
        set
        {
            if (_torn == value) return;
            _torn = value;
            _stuck = _animator.Level;
            Invalidate();
        }
    }
    private bool _torn;

    /// <summary>Во сколько раз катушки крутятся быстрее обычного (палец, слабая встряска, мотор); null — как обычно.</summary>
    public Func<double>? Rate { get; set; }

    /// <summary>Лента сейчас: скорость, сколько секунд её набралось лишней, жуёт ли.</summary>
    public Func<(double Speed, double Lag, bool Chewing)>? Tape { get; set; }
    private bool _heldTakeUp;                            // какую катушку держат

    // ── палец на катушке: короткое касание — свайп как обычно, задержали палец — держим катушку ──
    private const int HoldDelay = 160;
    private float _downX, _downY, _major0, _major;
    private long _downAt;
    private bool _pressed, _holding;
    private Java.Lang.Runnable? _tick;

    private bool OnReels(float x, float y)
    {
        float cx = (x - _ox) / _scale, cy = (y - _oy) / _scale;
        if (OpenReels.Has(_kind))
        {
            if (OpenReels.At(_kind, cx, cy) is not { } side) return false;
            _heldTakeUp = side;
            return true;
        }
        var r = CassetteLayout.ReelFrame;
        return cx > r.Left - 40 && cx < r.Left + r.Width + 40 && cy > r.Top - 20 && cy < r.Top + r.Height + 20;
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                if (!ReelsTouchable || !OnReels(e.GetX(), e.GetY())) return false;
                _pressed = true;
                _holding = false;
                (_downX, _downY, _downAt) = (e.RawX, e.RawY, Android.OS.SystemClock.UptimeMillis());
                _major0 = _major = Math.Max(1f, e.TouchMajor);
                _tick ??= new Java.Lang.Runnable(Tick);
                PostDelayed(_tick, HoldDelay);
                return true;
            case MotionEventActions.Move:
                if (!_pressed) return false;
                _major = Math.Max(_major, e.TouchMajor);
                float slop = ViewConfiguration.Get(Context)!.ScaledTouchSlop;
                if (!_holding && (Math.Abs(e.RawX - _downX) > slop || Math.Abs(e.RawY - _downY) > slop)) Release();
                return true;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                Release();
                return true;
        }
        return _pressed;
    }

    private void Tick()
    {
        if (!_pressed) return;
        if (!_holding)
        {
            _holding = true;
            Parent?.RequestDisallowInterceptTouchEvent(true);     // дальше палец держит катушку, а не листает
        }
        // чем дольше и плотнее прижат палец, тем сильнее тормозит
        double held = (Android.OS.SystemClock.UptimeMillis() - _downAt - HoldDelay) / 1000.0;
        float force = (float)Math.Clamp(0.35 + 0.65 * Math.Min(1, held / 1.4) + 0.8 * Math.Max(0, _major / _major0 - 1), 0, 1);
        ReelHeld?.Invoke(force);
        PostDelayed(_tick, 50);
    }

    private void Release()
    {
        if (_tick is not null) RemoveCallbacks(_tick);
        bool was = _holding;
        _pressed = _holding = false;
        if (was) ReelHeld?.Invoke(0);
    }

#if TESTBUILD
    /// <summary>Где на экране катушки (для настоящего касания из теста).</summary>
    internal (int X, int Y) ReelOnScreen()
    {
        var at = new int[2];
        GetLocationOnScreen(at);
        Files.Log(FormattableString.Invariant($"reel view: at {at[0]} {at[1]}, size {Width}x{Height}, scale {_scale:F3}, ox {_ox:F0}, oy {_oy:F0}, rotation {Rotation}, shown {IsShown}"));
        var r = CassetteLayout.ReelFrame;
        float x = _ox + (r.Left + r.Width / 2f) * _scale, y = _oy + (r.Top + r.Height * 0.25f) * _scale;
        return Rotation == 0 ? (at[0] + (int)x, at[1] + (int)y) : (at[0] - (int)y, at[1] + (int)x);
    }
#endif

    /// <summary>Сброс к первому кадру при смене трека.</summary>
    public void ResetReels()
    {
        _animator.Reset();
        Invalidate();
    }

    private void LoadPictures()
    {
        _layers = null;
        LoadLayers(_kind);
        _body = Assets.Bitmap("cassette/pictures/" + CassetteChoice.FileName(_kind) + ".jpg");
        if (OpenReels.Has(_kind)) return;                // катушки в слоях
        string style = CassetteChoice.ReelStyle(_kind);
        if (style == _frameStyle && _frames.Length > 0) return;
        _frameStyle = style;
        _frames = new Bitmap?[CassetteLayout.FrameCount];
        for (int i = 0; i < _frames.Length; i++)
            _frames[i] = Assets.Bitmap($"cassette/reels/{style}/frame_{i:00}.jpg");
    }

    private void StartAnimationLoop()
    {
        _animating = true;
        PostInvalidateOnAnimation();
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float w = Width, h = Height;
        if (w < 4 || h < 4) return;

        if (!TransparentBackground) canvas.DrawColor(new Color(Skin.Bg));
        if (_body is null) LoadPictures();

        // вписываем либо весь холст, либо только корпус
        RectF fit = CropToBody ? BodyRect : new RectF(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight);
        float scale = Math.Min(w / fit.Width(), h / fit.Height());
        float ox = (w - fit.Width() * scale) / 2f - fit.Left * scale;
        float oy = (h - fit.Height() * scale) / 2f - fit.Top * scale;
        (_ox, _oy, _scale) = (ox, oy, scale);

        int save = canvas.Save();
        canvas.Translate(ox, oy);
        canvas.Scale(scale, scale);

        long tick = Android.OS.SystemClock.UptimeMillis();
        _screws.Expire(_kind, tick);
        double goal = Apart ? Wreck.Length : 0;
        if (_wreck != goal)
        {
            double step = Math.Min(50, tick - _wreckAt) / 1000.0;
            _wreckAt = tick;
            _wreck = Apart ? Math.Min(goal, _wreck + step) : Math.Max(goal, _wreck - step * 2.2);
            PostInvalidateOnAnimation();
        }

        var clip = new Path();
        var clipRect = new RectF(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight);
        if (CropToBody) clipRect = fit;
        clip.AddRoundRect(clipRect, 18, 18, Path.Direction.Cw);
        canvas.ClipPath(clip);

        // 1) корпус
        var layers = _layers is { } ready && ready.Kind == _kind ? ready : null;
        if (_wreck > 0)
        {
            DrawWreck(canvas, layers);
            canvas.RestoreToCount(save);
            _animating = false;
            return;
        }
        if (layers is not null && OpenReels.Has(_kind)) DrawOpen(canvas, layers);
        else if (_body is not null)
            canvas.DrawBitmap(_body, null,
                new RectF(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight), _imagePaint);

        // 2) текст на наклейке
        var model = CassetteLayout.TextModelFor(Kind);
        DrawTapeText(canvas, model, _title, model.TitleBaseline);
        if (model.ArtistBaseline is int artistBaseline) DrawTapeText(canvas, model, _artist, artistBaseline);

        // 3) катушки поверх
        if (_frames.Length > 0 && !OpenReels.Has(_kind))
        {
            var frame = _frames[Math.Clamp(_animator.Level, 0, _frames.Length - 1)];
            var r = CassetteLayout.ReelFrame;
            var place = new RectF(r.Left, r.Top, r.Left + r.Width, r.Top + r.Height);
            if (_torn && _frames[Math.Clamp(_stuck, 0, _frames.Length - 1)] is { } stuck)
            {
                // порванная плёнка: нижняя катушка стоит, верхняя крутится вхолостую
                canvas.DrawBitmap(stuck, null, place, _imagePaint);
                if (frame is not null)
                {
                    int keep = canvas.Save();
                    canvas.ClipRect(place.Left, place.Top, place.Right, place.Top + place.Height() / 2);
                    canvas.DrawBitmap(frame, null, place, _imagePaint);
                    canvas.RestoreToCount(keep);
                }
            }
            else if (frame is not null) canvas.DrawBitmap(frame, null, place, _imagePaint);
            if (layers is not null) DrawWindow(canvas, layers);
        }
        DrawHoles(canvas, false);

        canvas.RestoreToCount(save);

        // катушки крутятся по времени, пока состояние «играет/перемотка»; под ползунком — только за ним
        double now = Android.OS.SystemClock.UptimeMillis();
        if (Tape?.Invoke() is { } tape) _open.Sense(tape.Speed, tape.Lag, tape.Chewing, _holding ? _heldTakeUp : null);
        if (_scrubbing)
        {
            _open.Settle(now);
            _animator.Turn(0);                                 // время под ползунком не копится
            PostInvalidateOnAnimation();
        }
        else if (_animator.IsRunning)
        {
            _animator.Rate = Rate?.Invoke() ?? 1;
            _open.Advance(now, _animator, _kind, _played, _torn);
            if (_animator.Advance(now)) Invalidate();
            else PostInvalidateOnAnimation();
        }
        else
        {
            _animating = false;
        }
    }

    /// <summary>Закрытая кассета: в окошке между катушками левый моток убывает, правый растёт.</summary>
    private void DrawWindow(Canvas canvas, Layers l)
    {
        var (frame, corner, _, _) = OpenReels.Window(_kind);
        var place = new RectF(frame.Left, frame.Top, frame.Right, frame.Bottom);
        int keep = canvas.Save();
        if (corner > 0)
        {
            using var hole = new Path();
            hole.AddRoundRect(place, (float)corner, (float)corner, Path.Direction.Cw!);
            canvas.ClipPath(hole);
        }
        else canvas.ClipRect(place);
        if (l.Back is not null) canvas.DrawBitmap(l.Back, null, place, _imagePaint);
        DrawPacks(canvas, l);
        if (l.Front is not null) canvas.DrawBitmap(l.Front, null, place, _imagePaint);
        canvas.RestoreToCount(keep);
    }

    private void DrawPacks(Canvas canvas, Layers l)
    {
        if (l.Pack is null) return;
        const float cx = (float)OpenReels.CenterX;
        var (supply, takeUp) = OpenReels.Packs(_kind, _played);
        foreach (var (y, radius) in new[] { (OpenReels.SupplyY, supply), (OpenReels.TakeUpY, takeUp) })
        {
            float cy = (float)y, r = (float)(radius * OpenReels.PackSpread);
            canvas.DrawBitmap(l.Pack, null, new RectF(cx - r, cy - r, cx + r, cy + r), _imagePaint);
        }
    }

    private readonly Paint _tapePaint = new(PaintFlags.AntiAlias) { StrokeWidth = OpenReels.TapeWidth, StrokeJoin = Paint.Join.Round, StrokeCap = Paint.Cap.Round };

    /// <summary>Прозрачная кассета по слоям: задний пластик, мотки, лента, катушки, корпус с вырезом.</summary>
    private void DrawOpen(Canvas canvas, Layers l)
    {
        var whole = new RectF(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight);
        if (l.Back is not null) canvas.DrawBitmap(l.Back, null, whole, _imagePaint);
        const float cx = (float)OpenReels.CenterX;
        DrawPacks(canvas, l);
        _tapePaint.SetStyle(Paint.Style.Stroke);
        _tapePaint.Color = new Color(unchecked((int)OpenReels.TapeColor(_kind)));
        foreach (var strand in _open.Strands(_kind, _played, _torn))
        {
            using var path = new Path();
            path.MoveTo((float)strand[0].X, (float)strand[0].Y);
            for (int i = 1; i < strand.Length; i++) path.LineTo((float)strand[i].X, (float)strand[i].Y);
            canvas.DrawPath(path, _tapePaint);
        }
        float h = (float)OpenReels.HubSize(_kind) / 2;
        foreach (var (y, angle, hub) in new[] { (OpenReels.SupplyY, _open.SupplyAngle, l.Supply), (OpenReels.TakeUpY, _open.TakeUpAngle, l.TakeUp) })
        {
            if (hub is null) continue;
            float cy = (float)y;
            int keep = canvas.Save();
            canvas.Rotate(-(float)angle, cx, cy);
            canvas.DrawBitmap(hub, null, new RectF(cx - h, cy - h, cx + h, cy + h), _imagePaint);
            canvas.RestoreToCount(keep);
        }
        if (l.Front is not null) canvas.DrawBitmap(l.Front, null, whole, _imagePaint);
    }

    /// <summary>
    /// Порт drawMetaData(): translate(frame.left, frame.bottom) → rotate(−90°) → drawText(0, baseline).
    /// Текст идёт снизу вверх, baseline отсчитывается вправо от левой границы рамки.
    /// </summary>
    private void DrawTapeText(Canvas canvas, CassetteTextModel model, string text, int? baseline)
    {
        if (baseline is null) return;
        string upper = string.IsNullOrWhiteSpace(text) ? CassetteLayout.UnknownTitle : text.ToUpperInvariant();
        float available = model.Frame.Height;
        _textPaint.TextSize = model.TextSize;
        _textPaint.Color = new Color(unchecked((int)model.Color));

        string shown = upper;
        if (_textPaint.MeasureText(shown) > available)
        {
            while (shown.Length > 1)
            {
                shown = shown[..^1];
                if (_textPaint.MeasureText(shown + "…") <= available) break;
            }
            shown += "…";
        }

        int save = canvas.Save();
        canvas.Translate(model.Frame.Left, model.Frame.Bottom);
        canvas.Rotate(CassetteLayout.TextRotationDegrees);
        canvas.DrawText(shown, 0, baseline.Value, _textPaint);
        canvas.RestoreToCount(save);
    }
}
