using System;
using System.Threading.Tasks;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Hoditman.Core.Cassette;

namespace Hoditman.Droid.Ui;

/// <summary>Витрина кассет: одна крупно, соседки по бокам, листается пальцем.</summary>
public sealed class CassetteShowcase : View
{
    private readonly Showcase _show = new();
    private readonly Paint _paint = new(PaintFlags.FilterBitmap | PaintFlags.AntiAlias);
    private readonly Matrix _matrix = new();
    private readonly int _slop;
    private CassetteKind[] _kinds = Array.Empty<CassetteKind>();
    private Bitmap?[] _cards = Array.Empty<Bitmap?>();
    private bool[] _loading = Array.Empty<bool>();
    private int _set, _front = -1;                  // номер серии: опоздавшие картинки прошлой не нужны
    private long _last;
    private VelocityTracker? _speed;
    private float _downX, _downY, _x;
    private bool _dragging;

    /// <summary>Впереди другая кассета.</summary>
    public event Action<int>? Turned;
    /// <summary>Нажали на переднюю.</summary>
    public event Action? Picked;

    public CassetteShowcase(Context context) : base(context)
    {
        Clickable = true;
        _slop = ViewConfiguration.Get(context)!.ScaledTouchSlop;
    }

    private float CardWidth => Math.Min(Width * 0.76f, Skin.Dp(360));

    public void Show(CassetteKind[] kinds, int front)
    {
        Clear();
        _kinds = kinds;
        _cards = new Bitmap?[kinds.Length];
        _loading = new bool[kinds.Length];
        _show.Reset(kinds.Length, front);
        _front = _show.Front;
        Load();
        Invalidate();
    }

    /// <summary>Экран закрыли: картинки крупные, в памяти они ни к чему.</summary>
    public void Clear()
    {
        _set++;
        for (int i = 0; i < _cards.Length; i++) Drop(i);
        _kinds = Array.Empty<CassetteKind>();
        _cards = Array.Empty<Bitmap?>();
        _show.Reset(0, 0);
    }

    private void Drop(int i)
    {
        var old = _cards[i];
        _cards[i] = null;
        old?.Recycle();
        old?.Dispose();
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        int w = MeasureSpec.GetSize(widthMeasureSpec);
        double card = Math.Min(w * 0.76, Skin.Dp(360));
        SetMeasuredDimension(w, (int)(card * Showcase.PictureHeight / Showcase.PictureWidth) + Skin.Dp(56));
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        Load();
    }

    /// <summary>В памяти передняя и по две с боков, остальные загрузятся, когда до них дойдёт.</summary>
    private void Load()
    {
        if (Width == 0) return;
        int width = (int)Math.Min(CardWidth, Showcase.PictureWidth), set = _set;
        for (int i = 0; i < _cards.Length; i++)
        {
            int far = Math.Abs(i - _show.Front), index = i;
            if (far > 3) Drop(i);
            if (far > 2 || _cards[i] is not null || _loading[i]) continue;
            _loading[i] = true;
            var kind = _kinds[i];
            var loading = _loading;
            Task.Run(() =>
            {
                Bitmap? card = null;
                try { card = Card(kind, width); }
                catch (Exception ex) { Files.Log("showcase: " + ex.Message); }
                Post(() =>
                {
                    loading[index] = false;
                    if (set != _set) { card?.Recycle(); return; }
                    _cards[index] = card;
                    Invalidate();
                });
            });
        }
    }

    private static int Margin(int width) => width / 11;

    /// <summary>Картинка лёжа, со скруглёнными углами и мягкой тенью вокруг.</summary>
    private static Bitmap? Card(CassetteKind kind, int width)
    {
        using var stream = Assets.Open("cassette/pictures/" + CassetteChoice.FileName(kind) + ".jpg");
        using var picture = stream is null ? null : BitmapFactory.DecodeStream(stream);
        if (picture is null) return null;
        float k = (float)(width / Showcase.PictureWidth), high = (float)(Showcase.PictureHeight * k), round = width / 30f;
        int m = Margin(width);
        var card = Bitmap.CreateBitmap(width + 2 * m, (int)Math.Ceiling(high) + 2 * m, Bitmap.Config.Argb8888!)!;
        using var canvas = new Canvas(card);
        using var shadow = new Paint(PaintFlags.AntiAlias) { Color = new Color(unchecked((int)0xD0000000)) };
        using var blur = new BlurMaskFilter(m * 0.55f, BlurMaskFilter.Blur.Normal!);
        shadow.SetMaskFilter(blur);
        canvas.DrawRoundRect(new RectF(m, m * 1.3f, m + width, m * 1.3f + high), round, round, shadow);
        // стоячая картинка 720×1280 ложится набок
        using var turn = new Matrix();
        float s = 720f / picture.Width * k;
        turn.SetValues(new[]
        {
            0, -s, m + (float)(1280 - Showcase.PictureLeft) * k,
            s, 0, m - (float)Showcase.PictureTop * k,
            0, 0, 1
        });
        using var shader = new BitmapShader(picture, Shader.TileMode.Clamp!, Shader.TileMode.Clamp!);
        shader.SetLocalMatrix(turn);
        using var paint = new Paint(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
        paint.SetShader(shader);
        canvas.DrawRoundRect(new RectF(m, m, m + width, m + high), round, round, paint);
        return card;
    }

    protected override void OnDraw(Canvas canvas)
    {
        long now = SystemClock.UptimeMillis();
        double passed = _last == 0 ? 0.016 : Math.Min(0.05, (now - _last) / 1000.0);
        bool moving = _show.Step(passed);
        _last = moving ? now : 0;
        Follow();

        float cx = Width / 2f, cy = Height / 2f, width = CardWidth;
        foreach (int i in _show.Order())
        {
            if (_cards[i] is not { } card) continue;
            // поле с тенью в той же доле, что и на самой картинке
            int inner = (int)Math.Min(width, Showcase.PictureWidth);
            var place = _show.Place(i, width, Margin(inner) * width / inner);
            if (place.Opacity <= 0) continue;
            var to = new float[8];
            for (int c = 0; c < 4; c++)
            {
                var (x, y) = Showcase.Project(place.Corners[c], width);
                to[c * 2] = cx + (float)x;
                to[c * 2 + 1] = cy + (float)y;
            }
            _matrix.SetPolyToPoly(new float[] { 0, 0, card.Width, 0, card.Width, card.Height, 0, card.Height }, 0, to, 0, 4);
            int light = (int)(255 * place.Light);
            using var dim = light >= 255 ? null : new LightingColorFilter(Color.Rgb(light, light, light), 0);
            _paint.SetColorFilter(dim);
            _paint.Alpha = (int)(255 * place.Opacity);
            canvas.DrawBitmap(card, _matrix, _paint);
        }
        _paint.SetColorFilter(null);
        if (moving) PostInvalidateOnAnimation();
    }

    private void Follow()
    {
        if (_show.Count == 0 || _show.Front == _front) return;
        _front = _show.Front;
        Load();
        Haptics.Tick();
        Turned?.Invoke(_front);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || _show.Count == 0) return false;
        double step = Showcase.Stride * CardWidth;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _speed?.Recycle();
                _speed = VelocityTracker.Obtain();
                _speed!.AddMovement(e);
                (_downX, _downY, _x, _dragging) = (e.GetX(), e.GetY(), e.GetX(), false);
                return true;
            case MotionEventActions.Move:
                _speed?.AddMovement(e);
                float dx = Math.Abs(e.GetX() - _downX), dy = Math.Abs(e.GetY() - _downY);
                if (!_dragging && dx > _slop && dx > dy)
                {
                    _dragging = true;
                    _x = e.GetX();
                    _show.Grab();
                    Parent?.RequestDisallowInterceptTouchEvent(true);       // страница больше не прокручивается
                }
                if (!_dragging) return true;
                _show.Drag((_x - e.GetX()) / step);
                _x = e.GetX();
                Invalidate();
                return true;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                bool up = e.ActionMasked == MotionEventActions.Up;
                if (_dragging)
                {
                    _speed?.AddMovement(e);
                    _speed?.ComputeCurrentVelocity(1000);
                    _show.Release(up ? -(_speed?.XVelocity ?? 0) / step : 0);
                }
                else if (up)
                {
                    float off = e.GetX() - Width / 2f;
                    if (Math.Abs(off) > CardWidth / 2) _show.Go(_show.Front + Math.Sign(off));
                    else Picked?.Invoke();
                }
                _speed?.Recycle();
                _speed = null;
                _dragging = false;
                Invalidate();
                return true;
        }
        return base.OnTouchEvent(e);
    }
}
