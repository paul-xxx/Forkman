using System;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;

using Path = Android.Graphics.Path;

namespace Hoditman.Droid.Ui;

/// <summary>Векторные значки Windows-плеера (Path из MainWindow.xaml).</summary>
public enum Icon
{
    Collapse,   // ⌄  M0,0 L7,7 L14,0
    Queue,      // три строки и треугольник
    Menu,       // ⋮
    Search,     // лупа
    Plus,       // +
    Gear,       // шестерёнка
    Back,       // ‹
    Close,      // ✕
    Chevron,    // › в строках групп
    Speaker,    // громкость
    SpeakerMute,
    Lyrics      // текст песни: строки в облачке
}

/// <summary>
/// Рисует значок ровно по геометрии XAML: 1 единица пути = 1 dp, толщина линий — как в XAML
/// (масштаб холста не утолщает штрих, как это было в старых глифах).
/// </summary>
public sealed class IconView : View
{
    private readonly Paint _stroke = new(PaintFlags.AntiAlias);
    private readonly Paint _fill = new(PaintFlags.AntiAlias);
    private Icon _icon;
    private float _volumeLevel = 1f;

    public IconView(Context context, Icon icon, int color = unchecked((int)0xE6FFFFFF)) : base(context)
    {
        _icon = icon;
        _stroke.SetStyle(Paint.Style.Stroke);
        _stroke.StrokeCap = Paint.Cap.Round;
        _stroke.StrokeJoin = Paint.Join.Round;
        _fill.SetStyle(Paint.Style.Fill);
        Color = color;
    }

    public int Color
    {
        set
        {
            _stroke.Color = new Color(value);
            _fill.Color = new Color(value);
            Invalidate();
        }
    }

    public Icon Kind
    {
        get => _icon;
        set { _icon = value; Invalidate(); }
    }

    /// <summary>Для значка громкости: 0 — без волн, &lt;0.5 — одна волна, иначе две.</summary>
    public float VolumeLevel
    {
        set { _volumeLevel = value; Invalidate(); }
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float d = Skin.Density;
        canvas.Save();
        canvas.Translate(Width / 2f, Height / 2f);
        canvas.Scale(d, d);
        switch (_icon)
        {
            case Icon.Collapse:
                canvas.Translate(-7f, -2f);
                Poly(canvas, 1.7f, 0, 0, 7, 7, 14, 0);
                break;
            case Icon.Lyrics:
                canvas.Translate(-9f, -7.5f);
                _stroke.StrokeWidth = 1.5f;
                using (var p = new Path())
                {
                    p.MoveTo(2.5f, 0); p.LineTo(15.5f, 0); p.QuadTo(18, 0, 18, 2.5f); p.LineTo(18, 10.5f); p.QuadTo(18, 13, 15.5f, 13);
                    p.LineTo(9, 13); p.LineTo(5, 16.5f); p.LineTo(5, 13); p.LineTo(2.5f, 13); p.QuadTo(0, 13, 0, 10.5f); p.LineTo(0, 2.5f);
                    p.QuadTo(0, 0, 2.5f, 0); p.Close();
                    canvas.DrawPath(p, _stroke);
                }
                canvas.DrawLine(4.5f, 4.5f, 13.5f, 4.5f, _stroke);
                canvas.DrawLine(4.5f, 8.5f, 10.5f, 8.5f, _stroke);
                break;
            case Icon.Queue:
                canvas.Translate(-8.5f, -8f);
                _stroke.StrokeWidth = 1.5f;
                canvas.DrawLine(0, 1, 16, 1, _stroke);
                canvas.DrawLine(0, 6.5f, 16, 6.5f, _stroke);
                canvas.DrawLine(0, 12, 10, 12, _stroke);
                using (var p = new Path())
                {
                    p.MoveTo(13, 10); p.LineTo(13, 15); p.LineTo(17, 12.5f); p.Close();
                    canvas.DrawPath(p, _fill);
                    canvas.DrawPath(p, _stroke);
                }
                break;
            case Icon.Menu:
                canvas.DrawCircle(0, -6.5f, 1.75f, _fill);
                canvas.DrawCircle(0, 0, 1.75f, _fill);
                canvas.DrawCircle(0, 6.5f, 1.75f, _fill);
                break;
            case Icon.Search:
                canvas.Translate(-7.5f, -7.5f);
                _stroke.StrokeWidth = 1.6f;
                canvas.DrawCircle(6, 6, 6, _stroke);
                canvas.DrawLine(10.4f, 10.4f, 15, 15, _stroke);
                break;
            case Icon.Plus:
                canvas.Translate(-7f, -7f);
                _stroke.StrokeWidth = 1.6f;
                canvas.DrawLine(0, 7, 14, 7, _stroke);
                canvas.DrawLine(7, 0, 7, 14, _stroke);
                break;
            case Icon.Gear:
                DrawGear(canvas);
                break;
            case Icon.Back:
                canvas.Translate(-3f, -6.5f);
                Poly(canvas, 1.7f, 6, 0, 0, 6.5f, 6, 13);
                break;
            case Icon.Close:
                canvas.Translate(-5.5f, -5.5f);
                _stroke.StrokeWidth = 1.5f;
                canvas.DrawLine(0, 0, 11, 11, _stroke);
                canvas.DrawLine(11, 0, 0, 11, _stroke);
                break;
            case Icon.Chevron:
                canvas.Translate(-2.5f, -5f);
                Poly(canvas, 1.5f, 0, 0, 5, 5, 0, 10);
                break;
            case Icon.Speaker:
            case Icon.SpeakerMute:
                DrawSpeaker(canvas, _icon == Icon.SpeakerMute);
                break;
        }
        canvas.Restore();
    }

    private void Poly(Canvas canvas, float width, params float[] xy)
    {
        _stroke.StrokeWidth = width;
        using var p = new Path();
        p.MoveTo(xy[0], xy[1]);
        for (int i = 2; i + 1 < xy.Length; i += 2) p.LineTo(xy[i], xy[i + 1]);
        canvas.DrawPath(p, _stroke);
    }

    /// <summary>Шестерёнка из XAML: 8 зубцов, в центре кольцо 5,6.</summary>
    private void DrawGear(Canvas canvas)
    {
        _stroke.StrokeWidth = 1.4f;
        using var p = new Path();
        const int teeth = 8;
        float outer = 8.3f, inner = 6.1f;
        for (int i = 0; i < teeth; i++)
        {
            double a0 = (i - 0.18) * Math.PI * 2 / teeth;
            double a1 = (i + 0.18) * Math.PI * 2 / teeth;
            double a2 = (i + 0.32) * Math.PI * 2 / teeth;
            double a3 = (i + 0.68) * Math.PI * 2 / teeth;
            if (i == 0) p.MoveTo((float)(Math.Cos(a0) * outer), (float)(Math.Sin(a0) * outer));
            else p.LineTo((float)(Math.Cos(a0) * outer), (float)(Math.Sin(a0) * outer));
            p.LineTo((float)(Math.Cos(a1) * outer), (float)(Math.Sin(a1) * outer));
            p.LineTo((float)(Math.Cos(a2) * inner), (float)(Math.Sin(a2) * inner));
            p.LineTo((float)(Math.Cos(a3) * inner), (float)(Math.Sin(a3) * inner));
        }
        p.Close();
        canvas.DrawPath(p, _stroke);
        canvas.DrawCircle(0, 0, 2.8f, _stroke);
    }

    /// <summary>Динамик 24×24 из XAML громкости (рисуется в 25 dp, Viewbox).</summary>
    private void DrawSpeaker(Canvas canvas, bool muted)
    {
        canvas.Scale(25f / 24f, 25f / 24f);
        canvas.Translate(-12f, -12f);
        using (var p = new Path())
        {
            p.MoveTo(3, 9); p.LineTo(7, 9); p.LineTo(12, 4.5f); p.LineTo(12, 19.5f); p.LineTo(7, 15); p.LineTo(3, 15);
            p.Close();
            canvas.DrawPath(p, _fill);
        }
        _stroke.StrokeWidth = 1.8f;
        if (muted)
        {
            canvas.DrawLine(15.5f, 9.5f, 21, 15, _stroke);
            canvas.DrawLine(21, 9.5f, 15.5f, 15, _stroke);
            return;
        }
        if (_volumeLevel > 0.01f)
            canvas.DrawArc(new RectF(12.28f - 4.2f, 12 - 4.2f, 12.28f + 4.2f, 12 + 4.2f), -49.6f, 99.2f, false, _stroke);
        if (_volumeLevel >= 0.5f)
            canvas.DrawArc(new RectF(12.31f - 8f, 4f, 12.31f + 8f, 20f), -48.6f, 97.2f, false, _stroke);
    }
}

/// <summary>
/// Кнопка-значок как IconButton в Windows-плеере: подложки нет, при нажатии проступает
/// круг #1FFFFFFF и кнопка чуть сжимается. Внутри — векторный значок или картинка из assets/ui.
/// </summary>
public sealed class IconButton : FrameLayout
{
    private readonly Paint _glow = Skin.Fill(unchecked((int)0x1FFFFFFF));
    private float _glowAlpha;
    private Android.Animation.ValueAnimator? _glowAnim;

    public IconView? Vector { get; }
    public ImageView? Image { get; }
    public event Action? Clicked;

    private IconButton(Context context) : base(context)
    {
        SetWillNotDraw(false);
        Clickable = true;
        Click += (_, _) => Clicked?.Invoke();
    }

    public IconButton(Context context, Icon icon, int color = unchecked((int)0xE6FFFFFF)) : this(context)
    {
        Vector = new IconView(context, icon, color);
        AddView(Vector, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    /// <summary>Кнопка с картинкой A300 (play, prev, next…) размером imageDp внутри кнопки.</summary>
    public IconButton(Context context, string asset, int imageDp) : this(context)
    {
        Image = new ImageView(context);
        Image.SetScaleType(ImageView.ScaleType.FitCenter);
        var bmp = Assets.Bitmap("ui/" + asset + ".png");
        if (bmp is not null) Image.SetImageBitmap(bmp);
        AddView(Image, new LayoutParams(Skin.Dp(imageDp), Skin.Dp(imageDp), GravityFlags.Center));
    }

    public void SetAsset(string asset)
    {
        var bmp = Assets.Bitmap("ui/" + asset + ".png");
        if (bmp is not null) Image?.SetImageBitmap(bmp);
    }

    protected override void OnDraw(Canvas canvas)
    {
        if (_glowAlpha > 0.01f)
        {
            _glow.Alpha = (int)(0x1F * _glowAlpha);
            canvas.DrawCircle(Width / 2f, Height / 2f, Math.Min(Width, Height) / 2f, _glow);
        }
        base.OnDraw(canvas);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is not null && Enabled)
        {
            switch (e.ActionMasked)
            {
                case MotionEventActions.Down:
                    AnimateGlow(1f, 120);
                    Animate()!.ScaleX(0.9f).ScaleY(0.9f).SetDuration(90).Start();
                    break;
                case MotionEventActions.Up:
                case MotionEventActions.Cancel:
                    AnimateGlow(0f, 260);
                    Animate()!.ScaleX(1f).ScaleY(1f).SetDuration(220).Start();
                    break;
            }
        }
        return base.OnTouchEvent(e);
    }

    private void AnimateGlow(float to, long ms)
    {
        _glowAnim?.Cancel();
        _glowAnim = Android.Animation.ValueAnimator.OfFloat(_glowAlpha, to);
        _glowAnim!.SetDuration(ms);
        _glowAnim.Update += (_, a) =>
        {
            if (a.Animation?.AnimatedValue is Java.Lang.Float f) _glowAlpha = f.FloatValue();
            Invalidate();
        };
        _glowAnim.Start();
    }
}

/// <summary>Две кнопки под двумя пальцами. Пока держат обе — включено, а обычные нажатия после этого не срабатывают.</summary>
public sealed class BothKeys
{
    private readonly Action<bool> _hold;
    private readonly bool[] _down = new bool[2];
    private bool _used;
    private long _released;

    public BothKeys(Action<bool> hold) => _hold = hold;
    public bool Swallow => _used || System.Environment.TickCount64 - _released < 250;

    public void Watch(View first, View second)
    {
        var keys = new[] { first, second };
        for (int i = 0; i < 2; i++)
        {
            int at = i;
            keys[i].Touch += (_, e) =>
            {
                e.Handled = false;                // кнопка живёт как обычно
                var action = e.Event!.ActionMasked;
                if (action == MotionEventActions.Down) Set(at, true);
                else if (action is MotionEventActions.Up or MotionEventActions.Cancel) Set(at, false);
            };
        }
    }

    private void Set(int key, bool down)
    {
        bool was = _down[0] && _down[1];
        _down[key] = down;
        bool now = _down[0] && _down[1];
        if (now) _used = true;
        if (now != was) _hold(now);
        if (_used && !_down[0] && !_down[1]) { _used = false; _released = System.Environment.TickCount64; }
    }
}
