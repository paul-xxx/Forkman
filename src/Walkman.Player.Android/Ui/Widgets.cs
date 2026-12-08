using System;
using Android.Content;
using Android.Graphics;
using Android.Animation;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// Переключатель из Windows-плеера (Style «Switch»): дорожка 42×24, радиус 12,
/// фон #33FFFFFF выкл / золото вкл, белая «таблетка» 18 dp с отступом 3.
/// </summary>
public sealed class ToggleSwitch : View
{
    private readonly Paint _trackOff = Skin.Fill(unchecked((int)0x33FFFFFF));
    private readonly Paint _trackOn = Skin.Fill(Skin.Accent);
    private readonly Paint _knob = Skin.Fill(unchecked((int)0xFFFFFFFF));

    private bool _checked;
    private float _t;              // 0..1 положение бегунка

    public event Action<bool>? Toggled;

    public ToggleSwitch(Context context) : base(context)
    {
        Clickable = true;
        SetLayerType(LayerType.Hardware, null);
    }

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Animate().Cancel();
            _animator = Android.Animation.ValueAnimator.OfFloat(_t, value ? 1f : 0f);
            _animator!.SetDuration(140);
            _animator.Update += (_, e) =>
            {
                _t = e.Animation!.AnimatedValue! is Java.Lang.Float f ? f.FloatValue() : (value ? 1f : 0f);
                Invalidate();
            };
            _animator.Start();
        }
    }

    private Android.Animation.ValueAnimator? _animator;

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        SetMeasuredDimension(Skin.Dp(42), Skin.Dp(24));
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        if (e.ActionMasked == MotionEventActions.Up)
        {
            Checked = !Checked;
            Toggled?.Invoke(Checked);
        }
        return true;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float w = Width, h = Height;
        float r = h / 2f;
        var track = _checked || _t > 0.5f ? _trackOn : _trackOff;
        if (_t > 0.01f && _t < 0.99f)
        {
            // при анимации просто золото с прозрачностью нарастающей
            var blend = _trackOff;
            canvas.DrawRoundRect(new RectF(0, 0, w, h), r, r, blend);
            var on = Skin.Fill(Skin.Accent);
            on.Alpha = (int)(255 * _t);
            canvas.DrawRoundRect(new RectF(0, 0, w, h), r, r, on);
        }
        else
        {
            canvas.DrawRoundRect(new RectF(0, 0, w, h), r, r, track);
        }

        float knobR = r - Skin.Dp(3);
        float cx = knobR + Skin.Dp(3) + (w - 2 * (knobR + Skin.Dp(3))) * _t;
        canvas.DrawCircle(cx, r, knobR, _knob);
    }
}

/// <summary>
/// Ползунок из Windows-плеера (Style «TrackSlider»): высота 28, линия 3 dp,
/// белая «точка», заполнение золотом. Клик сразу ставит значение.
/// </summary>
public sealed class LineSlider : View
{
    private readonly Paint _rail = Skin.Stroke(unchecked((int)0x4DFFFFFF), 3f);
    private readonly Paint _fill = Skin.Stroke(Skin.Accent, 3f);
    private readonly Paint _knob = Skin.Fill(unchecked((int)0xFFFFFFFF));

    private int _min;
    private int _max = 100;
    private int _value;

    public event Action<int>? ValueChanged;

    public LineSlider(Context context, int min, int max) : base(context)
    {
        _min = min;
        _max = max;
        Clickable = true;
        SetPadding(Skin.Dp(10), 0, Skin.Dp(10), 0);
    }

    public int Min { get => _min; set => _min = value; }
    public int Max { get => _max; set => _max = value; }

    public int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, _min, _max);
            if (clamped == _value) return;
            _value = clamped;
            Invalidate();
        }
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        => SetMeasuredDimension(MeasureSpec.GetSize(widthMeasureSpec), Skin.Dp(28));

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return true;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
            case MotionEventActions.Move:
            case MotionEventActions.Up:
                float left = PaddingLeft, right = Width - PaddingRight;
                float span = Math.Max(1f, right - left);
                double ratio = Math.Clamp((e.GetX() - left) / span, 0f, 1f);
                int v = _min + (int)Math.Round(ratio * (_max - _min));
                if (v != _value)
                {
                    _value = v;
                    Invalidate();
                    ValueChanged?.Invoke(v);
                }
                return true;
        }
        return true;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float left = PaddingLeft, right = Width - PaddingRight;
        float y = Height / 2f;
        float span = Math.Max(1f, right - left);
        float ratio = _max > _min ? (_value - _min) / (float)(_max - _min) : 0f;
        float x = left + span * ratio;

        canvas.DrawLine(left, y, right, y, _rail);
        if (ratio > 0) canvas.DrawLine(left, y, x, y, _fill);
        canvas.DrawCircle(x, y, Skin.Dp(8), _knob);
    }
}

/// <summary>
/// Выпадающий список как «DarkCombo» в Windows: высота 36, 13 sp, скругление,
/// справа шеврон. По тапу открывается диалог со списком.
/// </summary>
public sealed class PickerButton : LinearLayout
{
    private readonly TextView _text;
    private readonly GlyphButton _chevron;

    public event Action? Picked;

    public PickerButton(Context context, string text = "") : base(context)
    {
        Orientation = Orientation.Horizontal;
        SetGravity(GravityFlags.CenterVertical);
        Background = Skin.Round(unchecked((int)0x1AFFFFFF), 18, 1, unchecked((int)0x26FFFFFF));
        SetPadding(Skin.Dp(14), 0, Skin.Dp(10), 0);

        _text = Skin.Label(text, 13, Skin.Text, Skin.Regular);
        _text.SetSingleLine(true);
        AddView(_text, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));

        _chevron = new GlyphButton(context, Glyph.ChevronRight, 20, 12, Skin.Text2);
        _chevron.Rotation = 90f;
        AddView(_chevron, Skin.Lp(Skin.Dp(20), Skin.Dp(20)));

        Clickable = true;
        Click += (_, _) => Picked?.Invoke();
    }

    public string Text
    {
        get => _text.Text ?? "";
        set => _text.Text = value;
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        => SetMeasuredDimension(MeasureSpec.GetSize(widthMeasureSpec), Skin.Dp(36));
}

/// <summary>
/// Кнопка-иконка из Windows (Style «IconButton»): круглая плашка #1FFFFFFF,
/// внутри либо картинка из assets/ui (play, prev, next…), либо векторный глиф.
/// </summary>
public static class IconButtons
{
    public static FrameLayout Circle(Context context, int sizeDp, Action click)
    {
        var frame = new FrameLayout(context);
        frame.Background = Skin.Circle(unchecked((int)0x1FFFFFFF));
        frame.Clickable = true;
        frame.Click += (_, _) => click();
        frame.LayoutParameters = Skin.Lp(Skin.Dp(sizeDp), Skin.Dp(sizeDp));
        return frame;
    }

    public static FrameLayout Asset(Context context, string asset, int sizeDp, int iconDp, Action click, float opacity = 1f)
    {
        var frame = Circle(context, sizeDp, click);
        var image = new ImageView(context);
        var bmp = Assets.Bitmap("ui/" + asset + ".png");
        if (bmp is not null) image.SetImageBitmap(bmp);
        image.SetScaleType(ImageView.ScaleType.FitCenter);
        image.Alpha = opacity;
        frame.AddView(image, new FrameLayout.LayoutParams(Skin.Dp(iconDp), Skin.Dp(iconDp), GravityFlags.Center));
        return frame;
    }

    /// <summary>Кнопка-иконка без подложки (шапка библиотеки и верхняя панель плеера в Windows).</summary>
    public static FrameLayout Plain(Context context, Glyph glyph, int sizeDp, int iconDp, Action click)
    {
        var frame = new FrameLayout(context);
        frame.Clickable = true;
        var button = new GlyphButton(context, glyph, iconDp, iconDp, unchecked((int)0xE6FFFFFF));
        button.Clicked += (_, _) => click();
        frame.AddView(button, new FrameLayout.LayoutParams(Skin.Dp(iconDp), Skin.Dp(iconDp), GravityFlags.Center));
        frame.LayoutParameters = Skin.Lp(Skin.Dp(sizeDp), Skin.Dp(sizeDp));
        return frame;
    }

    public static FrameLayout Glyph(Context context, Glyph glyph, int sizeDp, int iconDp, Action click)
    {
        var frame = new FrameLayout(context);
        frame.Background = Skin.Circle(unchecked((int)0x1FFFFFFF));
        frame.Clickable = true;
        var button = new GlyphButton(context, glyph, iconDp, iconDp, unchecked((int)0xE6FFFFFF));
        button.Clicked += (_, _) => click();
        frame.AddView(button, new FrameLayout.LayoutParams(Skin.Dp(iconDp), Skin.Dp(iconDp), GravityFlags.Center));
        frame.LayoutParameters = Skin.Lp(Skin.Dp(sizeDp), Skin.Dp(sizeDp));
        return frame;
    }
}
