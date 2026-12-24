using System;
using System.Collections.Generic;
using Android.Animation;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Util;
using Android.Views;
using Android.Widget;
using Hoditman.Core.Sound;

using Path = Android.Graphics.Path;

namespace Hoditman.Droid.Ui;

/// <summary>
/// «TrackSlider» Windows-плеера: высота 28, линия 3 (пройдено — белая, остаток #5AFFFFFF),
/// белая точка 14. Нажатие сразу ставит значение (IsMoveToPointEnabled), можно тянуть.
/// Используется и для перемотки, и для ползунков окна звука.
/// </summary>
public sealed class TrackSlider : View
{
    private readonly Paint _done = Skin.Fill(unchecked((int)0xFFFFFFFF));
    private readonly Paint _rest = Skin.Fill(unchecked((int)0x5AFFFFFF));
    private readonly Paint _knob = Skin.Fill(unchecked((int)0xFFFFFFFF));
    private readonly Paint _knobShadow = Skin.Fill(unchecked((int)0x40000000));
    private double _min, _max = 100, _value;
    private bool _dragging;

    /// <summary>Шаг значения (0 — плавно).</summary>
    public double Step { get; set; }
    public bool IsDragging => _dragging;

    /// <summary>Значение меняется пальцем (каждое движение).</summary>
    public event Action<double>? Changing;
    /// <summary>Палец отпущен — итоговое значение.</summary>
    public event Action<double>? Committed;
    /// <summary>Палец коснулся полосы.</summary>
    public event Action<double>? Touched;

    public TrackSlider(Context context, double min = 0, double max = 100) : base(context)
    {
        _min = min;
        _max = max;
        Clickable = true;
    }

    public double Minimum { get => _min; set { _min = value; Invalidate(); } }
    public double Maximum { get => _max; set { _max = Math.Max(_min, value); Invalidate(); } }

    public double Value
    {
        get => _value;
        set
        {
            if (_dragging) return;               // палец главнее таймера
            double v = Math.Clamp(value, _min, Math.Max(_min, _max));
            if (Math.Abs(v - _value) < 1e-9) return;
            _value = v;
            Invalidate();
        }
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        => SetMeasuredDimension(MeasureSpec.GetSize(widthMeasureSpec), Skin.Dp(28));

    private float Left0 => Skin.Dp(7);
    private float Right0 => Width - Skin.Dp(7);

    private double FromX(float x)
    {
        float span = Math.Max(1f, Right0 - Left0);
        double ratio = Math.Clamp((x - Left0) / span, 0f, 1f);
        double v = _min + ratio * (_max - _min);
        if (Step > 0) v = Math.Round(v / Step) * Step;
        return Math.Clamp(v, _min, _max);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || !Enabled) return false;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                Parent?.RequestDisallowInterceptTouchEvent(true);
                _dragging = true;
                _value = FromX(e.GetX());
                Invalidate();
                Touched?.Invoke(_value);
                Changing?.Invoke(_value);
                return true;
            case MotionEventActions.Move:
                if (!_dragging) return true;
                double v = FromX(e.GetX());
                if (Math.Abs(v - _value) > 1e-9)
                {
                    _value = v;
                    Invalidate();
                    Changing?.Invoke(_value);
                }
                return true;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                if (!_dragging) return true;
                _value = FromX(e.GetX());
                _dragging = false;
                Invalidate();
                Committed?.Invoke(_value);
                return true;
        }
        return true;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float y = Height / 2f;
        float h = Skin.Dp(1.5f);
        float span = Math.Max(1f, Right0 - Left0);
        double ratio = _max > _min ? (_value - _min) / (_max - _min) : 0;
        float x = Left0 + (float)(span * Math.Clamp(ratio, 0, 1));

        canvas.DrawRoundRect(new RectF(Left0, y - h, Right0, y + h), h, h, _rest);
        if (x > Left0) canvas.DrawRoundRect(new RectF(Left0, y - h, x, y + h), h, h, _done);
        canvas.DrawCircle(x, y + Skin.Dp(0.6f), Skin.Dp(7.4f), _knobShadow);
        canvas.DrawCircle(x, y, Skin.Dp(7), _knob);
    }
}

/// <summary>Переключатель «Switch»: дорожка 42×24 (#33FFFFFF / золото), белая точка 18 с отступом 3, 220 мс.</summary>
public sealed class ToggleSwitch : View
{
    private readonly Paint _off = Skin.Fill(unchecked((int)0x33FFFFFF));
    private readonly Paint _on = Skin.Fill(Skin.Accent);
    private readonly Paint _knob = Skin.Fill(unchecked((int)0xFFFFFFFF));
    private readonly Paint _shadow = Skin.Fill(unchecked((int)0x59000000));
    private bool _checked;
    private float _t;
    private ValueAnimator? _anim;

    public event Action<bool>? Toggled;

    public ToggleSwitch(Context context, bool value = false) : base(context)
    {
        _checked = value;
        _t = value ? 1f : 0f;
        Clickable = true;
        Click += (_, _) =>
        {
            SetChecked(!_checked, animate: true);
            Toggled?.Invoke(_checked);
        };
    }

    public bool Checked
    {
        get => _checked;
        set => SetChecked(value, animate: false);
    }

    private void SetChecked(bool value, bool animate)
    {
        _checked = value;
        _anim?.Cancel();
        if (!animate) { _t = value ? 1f : 0f; Invalidate(); return; }
        _anim = ValueAnimator.OfFloat(_t, value ? 1f : 0f);
        _anim!.SetDuration(220);
        _anim.SetInterpolator(new Android.Views.Animations.DecelerateInterpolator());
        _anim.Update += (_, a) =>
        {
            if (a.Animation?.AnimatedValue is Java.Lang.Float f) _t = f.FloatValue();
            Invalidate();
        };
        _anim.Start();
    }

    protected override void OnMeasure(int w, int h) => SetMeasuredDimension(Skin.Dp(42), Skin.Dp(24));

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float w = Width, h = Height, r = h / 2f;
        var rect = new RectF(0, 0, w, h);
        canvas.DrawRoundRect(rect, r, r, _off);
        _on.Alpha = (int)(255 * _t);
        canvas.DrawRoundRect(rect, r, r, _on);
        float knob = Skin.Dp(9), pad = Skin.Dp(3);
        float cx = pad + knob + (w - 2 * (pad + knob)) * _t;
        canvas.DrawCircle(cx, r + Skin.Dp(1), knob, _shadow);
        canvas.DrawCircle(cx, r, knob, _knob);
    }
}

/// <summary>
/// Вертикальный ползунок полосы эквалайзера («EqSlider»): ширина 26, линия 3 —
/// ниже точки золото #8CC0A565, выше #26FFFFFF, белая точка 14.
/// </summary>
public sealed class EqSlider : View
{
    private readonly Paint _low = Skin.Fill(Skin.AccentA(0x8C));
    private readonly Paint _high = Skin.Fill(unchecked((int)0x26FFFFFF));
    private readonly Paint _knob = Skin.Fill(unchecked((int)0xFFFFFFFF));
    private readonly Paint _shadow = Skin.Fill(unchecked((int)0x40000000));
    private int _min, _max, _value;
    private bool _dragging;

    public event Action<int>? Changed;

    public EqSlider(Context context, int min, int max) : base(context)
    {
        _min = min;
        _max = max;
        Clickable = true;
    }

    public int Value
    {
        get => _value;
        set { if (_dragging) return; _value = Math.Clamp(value, _min, _max); Invalidate(); }
    }

    private float Top0 => Skin.Dp(9);
    private float Bottom0 => Height - Skin.Dp(9);

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || !Enabled) return false;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
            case MotionEventActions.Move:
                Parent?.RequestDisallowInterceptTouchEvent(true);
                _dragging = true;
                float span = Math.Max(1f, Bottom0 - Top0);
                double ratio = Math.Clamp((Bottom0 - e.GetY()) / span, 0f, 1f);
                int v = (int)Math.Round(_min + ratio * (_max - _min));
                if (v != _value)
                {
                    _value = v;
                    Invalidate();
                    Changed?.Invoke(v);
                }
                return true;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                _dragging = false;
                return true;
        }
        return true;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float cx = Width / 2f, w = Skin.Dp(1.5f);
        float span = Math.Max(1f, Bottom0 - Top0);
        float y = Bottom0 - span * (_value - _min) / Math.Max(1f, _max - _min);
        canvas.DrawRoundRect(new RectF(cx - w, Top0, cx + w, y), w, w, _high);
        canvas.DrawRoundRect(new RectF(cx - w, y, cx + w, Bottom0), w, w, _low);
        canvas.DrawCircle(cx, y + Skin.Dp(0.6f), Skin.Dp(7.4f), _shadow);
        canvas.DrawCircle(cx, y, Skin.Dp(7), _knob);
    }
}

/// <summary>Кривая эквалайзера («EqCanvas»): пунктир ±10/±20, линия 0, золотая кривая с заливкой и точками.</summary>
public sealed class EqCurve : View
{
    private int[] _gains = new int[Equalizer10.Bands];
    private readonly Paint _faint = Skin.Stroke(unchecked((int)0x1AFFFFFF), 1f);
    private readonly Paint _zero = Skin.Stroke(unchecked((int)0x4DFFFFFF), 1f);
    private readonly Paint _line = Skin.Stroke(Skin.Accent, 2f);
    private readonly Paint _fill = new(PaintFlags.AntiAlias);
    private readonly Paint _dotFill = Skin.Fill(unchecked((int)0xFF000000));
    private readonly Paint _dotRing = Skin.Stroke(Skin.Accent, 2f);

    public EqCurve(Context context) : base(context)
    {
        _faint.SetPathEffect(new DashPathEffect(new[] { (float)Skin.Dp(3), (float)Skin.Dp(4) }, 0));
        _line.StrokeJoin = Paint.Join.Round;
    }

    public int[] Gains
    {
        set { _gains = (int[])value.Clone(); Invalidate(); }
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float w = Width, h = Height, k = Skin.Dp(8);
        foreach (int db in new[] { 20, 10, 0, -10, -20 })
        {
            float y = h / 2 - db / 40f * (h - k);
            canvas.DrawLine(0, y, w, y, db == 0 ? _zero : _faint);
        }

        var pts = new PointF[Equalizer10.Bands];
        for (int i = 0; i < pts.Length; i++)
        {
            int gain = i < _gains.Length ? _gains[i] : 0;
            pts[i] = new PointF(w * (i + 0.5f) / pts.Length, h / 2 - gain / 40f * (h - k));
        }

        using var line = new Path();
        line.MoveTo(pts[0].X, pts[0].Y);
        for (int i = 0; i < pts.Length - 1; i++)
        {
            PointF p0 = pts[Math.Max(0, i - 1)], p1 = pts[i], p2 = pts[i + 1], p3 = pts[Math.Min(pts.Length - 1, i + 2)];
            line.CubicTo(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6,
                         p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6, p2.X, p2.Y);
        }
        using var fill = new Path(line);
        fill.LineTo(pts[^1].X, h / 2);
        fill.LineTo(pts[0].X, h / 2);
        fill.Close();
        _fill.SetShader(new LinearGradient(0, 0, 0, h,
            new Color(Skin.AccentA(0x5A)), new Color(Skin.AccentA(0x0A)), Shader.TileMode.Clamp));
        canvas.DrawPath(fill, _fill);
        canvas.DrawPath(line, _line);
        foreach (var p in pts)
        {
            canvas.DrawCircle(p.X, p.Y, Skin.Dp(3), _dotFill);
            canvas.DrawCircle(p.X, p.Y, Skin.Dp(3), _dotRing);
        }
    }
}

/// <summary>«DarkCombo»: поле 36 с текстом 13 и шевроном; по нажатию — тёмный список под полем.</summary>
public sealed class DarkCombo : LinearLayout
{
    private readonly TextView _text;
    private IList<string> _items = Array.Empty<string>();
    private int _selected = -1;

    public event Action<int>? SelectionChanged;

    public DarkCombo(Context context) : base(context)
    {
        Orientation = Orientation.Horizontal;
        SetGravity(GravityFlags.CenterVertical);
        Background = Skin.Pressable(Skin.Round(unchecked((int)0x1AFFFFFF), 8, 1, unchecked((int)0x26FFFFFF)),
                                    Skin.Round(unchecked((int)0x29FFFFFF), 8, 1, Skin.AccentA(0x99)));
        SetPadding(Skin.Dp(12), 0, Skin.Dp(10), 0);
        _text = Skin.Label("", 13, Skin.Text);
        _text.SetSingleLine(true);
        _text.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        AddView(_text, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var chevron = new IconView(context, Icon.Chevron, unchecked((int)0xB3FFFFFF)) { Rotation = 90f };
        AddView(chevron, Skin.Lp(Skin.Dp(16), Skin.Dp(16)));
        Clickable = true;
        Click += (_, _) => Open();
    }

    public void SetItems(IList<string> items, int selected)
    {
        _items = items;
        SelectedIndex = selected;
    }

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            _selected = value;
            _text.Text = value >= 0 && value < _items.Count ? _items[value] : "";
        }
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        => base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec(Skin.Dp(36), MeasureSpecMode.Exactly));

    private void Open()
    {
        if (!Enabled || _items.Count == 0) return;
        Popups.ShowDark(this, _items, _selected, i =>
        {
            SelectedIndex = i;
            SelectionChanged?.Invoke(i);
        });
    }
}

/// <summary>Всплывающие списки: тёмный (пункты DarkCombo) и светлое меню A300 (ContextMenu Windows-плеера).</summary>
public static class Popups
{
    /// <summary>Тёмный выпадающий список под полем: пункты 13 sp, отступ 12×8, выбранный — золотом.</summary>
    public static void ShowDark(View anchor, IList<string> items, int selected, Action<int> picked)
    {
        var context = anchor.Context!;
        var column = Skin.Column();
        column.SetPadding(0, Skin.Dp(4), 0, Skin.Dp(4));
        PopupWindow? popup = null;
        for (int i = 0; i < items.Count; i++)
        {
            int index = i;
            var item = Skin.Label(items[i], 13, i == selected ? Skin.Accent : unchecked((int)0xE6FFFFFF));
            item.SetPadding(Skin.Dp(12), Skin.Dp(9), Skin.Dp(12), Skin.Dp(9));
            item.Background = Skin.Pressable(null, Skin.Round(unchecked((int)0x24FFFFFF), 7));
            item.Clickable = true;
            item.Click += (_, _) => { popup?.Dismiss(); picked(index); };
            var lp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
            lp.SetMargins(Skin.Dp(4), Skin.Dp(1), Skin.Dp(4), Skin.Dp(1));
            column.AddView(item, lp);
        }
        var scroll = new ScrollView(context) { VerticalScrollBarEnabled = false };
        scroll.AddView(column);
        scroll.Background = Skin.Round(unchecked((int)0xF7232323), 10, 1, unchecked((int)0x26FFFFFF));
        scroll.ClipToOutline = true;

        int maxHeight = Math.Min(Skin.Dp(360), context.Resources!.DisplayMetrics!.HeightPixels / 2);
        popup = new PopupWindow(scroll, Math.Max(anchor.Width, Skin.Dp(160)), ViewGroup.LayoutParams.WrapContent, true)
        {
            Elevation = Skin.Dp(12),
            OutsideTouchable = true
        };
        popup.SetBackgroundDrawable(new ColorDrawable(Color.Transparent));
        scroll.Measure(View.MeasureSpec.MakeMeasureSpec(popup.Width, MeasureSpecMode.Exactly),
                       View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
        if (scroll.MeasuredHeight > maxHeight) popup.Height = maxHeight;
        popup.ShowAsDropDown(anchor, 0, Skin.Dp(4));
    }

    /// <summary>
    /// Светлое меню A300: фон #F6F6F6, рамка #40000000, скругление 2, пункты 13 sp чёрным
    /// с отступом 16×8, подсветка #E4E4E4. null в списке — разделитель.
    /// </summary>
    public static void ShowLight(View anchor, IList<(string? Text, Action? Action)> items)
    {
        var context = anchor.Context!;
        var column = Skin.Column();
        column.SetPadding(0, Skin.Dp(4), 0, Skin.Dp(4));
        column.Background = Skin.Round(unchecked((int)0xFFF6F6F6), 2, 1, unchecked((int)0x40000000));
        PopupWindow? popup = null;
        foreach (var (text, action) in items)
        {
            if (text is null)
            {
                var sep = new View(context);
                sep.SetBackgroundColor(new Color(unchecked((int)0xFFD7D7D7)));
                var sepLp = Skin.Lp(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Skin.Dp(1)));
                sepLp.SetMargins(Skin.Dp(8), Skin.Dp(4), Skin.Dp(8), Skin.Dp(4));
                column.AddView(sep, sepLp);
                continue;
            }
            var item = Skin.Label(text, 13, unchecked((int)0xFF000000));
            item.SetPadding(Skin.Dp(16), Skin.Dp(11), Skin.Dp(24), Skin.Dp(11));
            item.Background = Skin.Pressable(null, new ColorDrawable(new Color(unchecked((int)0xFFE4E4E4))));
            item.Clickable = true;
            item.Click += (_, _) => { popup?.Dismiss(); action?.Invoke(); };
            column.AddView(item, Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        }
        popup = new PopupWindow(column, ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, true)
        {
            Elevation = Skin.Dp(10),
            OutsideTouchable = true
        };
        popup.SetBackgroundDrawable(new ColorDrawable(Color.Transparent));
        column.Measure(View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified),
                       View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
        // справа под кнопкой, как ContextMenu у кнопки ⋮
        popup.ShowAsDropDown(anchor, anchor.Width - column.MeasuredWidth, 0);
    }
}

/// <summary>
/// Слой, который ловит вертикальный свайп в одну сторону (+1 — вниз, −1 — вверх), не мешая
/// кнопкам и нажатию на сам слой: пока палец не пошёл в нужную сторону, касание обычное.
/// </summary>
public sealed class SwipeLayout : FrameLayout
{
    private readonly int _direction;
    private readonly int _slop;
    private float _x0, _y0;
    private bool _tracking, _dragging, _horizontal;
    private VelocityTracker? _velocity;

    public Func<bool>? CanStart { get; set; }
    /// <summary>Можно ли начать основной (вертикальный) свайп в этой точке экрана; null — везде.</summary>
    public Func<float, float, bool>? CanStartAt { get; set; }
    /// <summary>Можно ли начать горизонтальный свайп в этой точке экрана (null — нельзя нигде).</summary>
    public Func<float, float, bool>? CanStartSideways { get; set; }
    /// <summary>Палец едет вбок: смещение со знаком (px).</summary>
    public event Action<float>? SideDragging;
    /// <summary>Горизонтальный свайп отпущен: смещение и скорость со знаком.</summary>
    public event Action<float, float>? SideReleased;
    /// <summary>Смещение пальца в сторону свайпа (px, ≥ 0).</summary>
    public event Action<float>? Dragging;
    /// <summary>Отпустили: смещение (px) и скорость в сторону свайпа (px/с).</summary>
    public event Action<float, float>? Released;

    public SwipeLayout(Context context, int direction) : base(context)
    {
        _direction = direction;
        _slop = ViewConfiguration.Get(context)!.ScaledTouchSlop;
    }

    private bool Track(MotionEvent e)
    {
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _x0 = e.RawX;
                _y0 = e.RawY;
                _tracking = true;
                _dragging = false;
                _velocity?.Recycle();
                _velocity = VelocityTracker.Obtain();
                _velocity!.AddMovement(e);
                break;
            case MotionEventActions.Move:
                if (!_tracking) break;
                _velocity?.AddMovement(e);
                float d = (e.RawY - _y0) * _direction, dx = e.RawX - _x0;
                if (!_dragging && d > _slop * 1.5f && d > Math.Abs(dx) * 1.3f && (CanStart?.Invoke() ?? true)
                    && (CanStartAt?.Invoke(_x0, _y0) ?? true))
                {
                    _dragging = true;
                    _horizontal = false;
                    Parent?.RequestDisallowInterceptTouchEvent(true);
                }
                else if (!_dragging && Math.Abs(dx) > _slop * 1.5f && Math.Abs(dx) > Math.Abs(d) * 1.3f
                         && (CanStart?.Invoke() ?? true) && CanStartSideways?.Invoke(_x0, _y0) == true)
                {
                    _dragging = true;
                    _horizontal = true;
                    Parent?.RequestDisallowInterceptTouchEvent(true);
                }
                break;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                _tracking = false;
                break;
        }
        return _dragging;
    }

    public override bool OnInterceptTouchEvent(MotionEvent? e) => e is not null && Track(e);

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null) return false;
        if (!_dragging)
        {
            bool started = Track(e);
            if (!started) { base.OnTouchEvent(e); return true; }
            // свайп начался с самого слоя: отменяем его «нажатие»
            var cancel = MotionEvent.Obtain(e)!;
            cancel.Action = MotionEventActions.Cancel;
            base.OnTouchEvent(cancel);
            cancel.Recycle();
            return true;
        }
        _velocity?.AddMovement(e);
        float delta = Math.Max(0, (e.RawY - _y0) * _direction - _slop);
        float side = e.RawX - _x0;
        side -= Math.Sign(side) * Math.Min(_slop, Math.Abs(side));
        switch (e.ActionMasked)
        {
            case MotionEventActions.Move:
                if (_horizontal) SideDragging?.Invoke(side);
                else Dragging?.Invoke(delta);
                break;
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                _velocity?.ComputeCurrentVelocity(1000);
                bool canceled = e.ActionMasked == MotionEventActions.Cancel;
                float v = canceled ? 0 : (_velocity?.YVelocity ?? 0) * _direction;
                float vx = canceled ? 0 : _velocity?.XVelocity ?? 0;
                _dragging = false;
                _tracking = false;
                _velocity?.Recycle();
                _velocity = null;
                if (_horizontal) SideReleased?.Invoke(canceled ? 0 : side, vx);
                else Released?.Invoke(delta, v);
                break;
        }
        return true;
    }
}

/// <summary>Окно с вопросом: тёмное, кнопки цветом акцента.</summary>
public static class Dialogs
{
    /// <param name="accept">true — закрыть окно; false — оставить (в поле ошибка).</param>
    public static Android.App.AlertDialog Show(Context host, string title, string? text, View? content, string yes, Func<bool> accept)
    {
        var builder = new Android.App.AlertDialog.Builder(host, Android.Resource.Style.ThemeMaterialDialogAlert);
        builder.SetTitle(title);
        if (text is not null) builder.SetMessage(text);
        if (content is not null) builder.SetView(content);
        builder.SetPositiveButton(yes, (Android.Content.IDialogInterfaceOnClickListener?)null);
        builder.SetNegativeButton(Tr.S(Resource.String.cancel), (Android.Content.IDialogInterfaceOnClickListener?)null);
        var dialog = builder.Create()!;
        dialog.Show();
        dialog.Window?.SetBackgroundDrawable(Skin.Round(unchecked((int)0xFF1E1E1E), 18));
        foreach (var which in new[] { DialogButtonType.Positive, DialogButtonType.Negative }) dialog.GetButton((int)which)?.SetTextColor(new Color(Skin.Accent));
        dialog.GetButton((int)DialogButtonType.Positive)!.Click += (_, _) => { if (accept()) dialog.Dismiss(); };
        return dialog;
    }
}
