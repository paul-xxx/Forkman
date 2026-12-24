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

    // ── палец на катушке: короткое касание — свайп как обычно, задержали палец — держим катушку ──
    private const int HoldDelay = 160;
    private float _downX, _downY, _major0, _major;
    private long _downAt;
    private bool _pressed, _holding;
    private Java.Lang.Runnable? _tick;

    private bool OnReels(float x, float y)
    {
        float cx = (x - _ox) / _scale, cy = (y - _oy) / _scale;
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
        _body = Assets.Bitmap("cassette/pictures/" + CassetteChoice.FileName(_kind) + ".jpg");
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

        var clip = new Path();
        var clipRect = new RectF(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight);
        if (CropToBody) clipRect = fit;
        clip.AddRoundRect(clipRect, 18, 18, Path.Direction.Cw);
        canvas.ClipPath(clip);

        // 1) корпус
        if (_body is not null)
            canvas.DrawBitmap(_body, null,
                new RectF(0, 0, CassetteLayout.CanvasWidth, CassetteLayout.CanvasHeight), _imagePaint);

        // 2) текст на наклейке
        var model = CassetteLayout.TextModelFor(Kind);
        DrawTapeText(canvas, model, _title, model.TitleBaseline);
        if (model.ArtistBaseline is int artistBaseline) DrawTapeText(canvas, model, _artist, artistBaseline);

        // 3) катушки поверх
        if (_frames.Length > 0)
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
        }

        canvas.RestoreToCount(save);

        // катушки крутятся по времени, пока состояние «играет/перемотка»
        if (_animator.IsRunning)
        {
            _animator.Rate = Rate?.Invoke() ?? 1;
            if (_animator.Advance(Android.OS.SystemClock.UptimeMillis())) Invalidate();
            else PostInvalidateOnAnimation();
        }
        else
        {
            _animating = false;
        }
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
