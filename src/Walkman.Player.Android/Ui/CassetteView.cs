using System;
using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.Views;
using Walkman.Core.Cassette;

using Path = Android.Graphics.Path;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// Экран кассеты — порт отрисовки плеера Walkman (CassetteTape*Parts из прошивки).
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
            if (frame is not null)
            {
                var r = CassetteLayout.ReelFrame;
                canvas.DrawBitmap(frame, null, new RectF(r.Left, r.Top, r.Left + r.Width, r.Top + r.Height), _imagePaint);
            }
        }

        canvas.RestoreToCount(save);

        // катушки крутятся по времени, пока состояние «играет/перемотка»
        if (_animator.IsRunning)
        {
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
