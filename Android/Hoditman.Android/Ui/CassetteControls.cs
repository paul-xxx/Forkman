using System;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Hoditman.Core.Cassette;
using Hoditman.Droid.Core;

using Path = Android.Graphics.Path;

namespace Hoditman.Droid.Ui;

/// <summary>
/// Управление поверх кассеты, когда телефон лежит боком и кассета занимает весь экран.
/// Кнопки лежат на нижней части корпуса (головка и отверстия): play — на месте головки,
/// перемотка — в зазоре под наклейкой. Под ними корпус плавно темнеет, чтобы кнопки читались.
/// Тап по кассете плавно прячет и возвращает управление.
/// </summary>
public sealed class CassetteControls : FrameLayout
{
    // Система координат кассеты 720×1280. Кассета повёрнута на 90° по часовой:
    // X холста идёт по экрану вниз, Y холста — справа налево.
    private const float BodyTop = 104, BodyBottom = 1252;
    private const float SeekX = 526, ButtonsX = 634;      // строки: под наклейкой и по центру головки
    private const float SeekHalf = 520, StepNear = 150, StepFar = 300;
    private const float ShadeFrom = 400;                  // отсюда начинается затемнение

    private readonly PlayerHub _hub = PlayerHub.Instance;
    private readonly Paint _shade = new(PaintFlags.AntiAlias);
    private readonly Path _body = new();
    private readonly FrameLayout _panel;
    private readonly TrackSlider _seek;
    private readonly TextView _now, _total;
    private readonly IconButton _play, _prev, _next, _repeat, _shuffle, _collapse, _lyrics, _queue, _menu;
    private RectF _cassette = new();
    private float _scale = 1;
    private bool _shown = true;
    private bool? _playing;

    public event Action? CollapseRequested;
    public event Action? QueueRequested;
    public event Action? LyricsRequested;

    /// <summary>Значок текста виден, только когда у трека есть текст.</summary>
    public bool HasLyrics { set => _lyrics.Visibility = value ? ViewStates.Visible : ViewStates.Gone; }
    public event Action<View>? MenuRequested;

    /// <summary>«Назад»/«вперёд»: экран сам решает, как сменить кассету.</summary>
    public event Action<int>? StepRequested;
    /// <summary>Ползунок перемотки в руке: секунды; null — отпустили.</summary>
    public event Action<double?>? Scrubbing;

    /// <summary>Кассета под управлением: палец на катушке достаётся ей.</summary>
    public CassetteView? Under { get; init; }
    private bool _onReel;

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || Under is null) return base.OnTouchEvent(e);
        bool held = Under.Holding;
        if (e.ActionMasked == MotionEventActions.Down) _onReel = Under.OnTouchEvent(e);
        else if (_onReel) Under.OnTouchEvent(e);
        if (!held || e.ActionMasked != MotionEventActions.Up) return base.OnTouchEvent(e);
        // катушку держали, а не нажимали: управление от этого не прячется
        using var cancel = MotionEvent.Obtain(e)!;
        cancel.Action = MotionEventActions.Cancel;
        base.OnTouchEvent(cancel);
        return true;
    }

    public CassetteControls(Context context) : base(context)
    {
        Clickable = true;
        Click += (_, _) => ShowControls(!_shown);

        _panel = new Panel(context, this);
        AddView(_panel, new LayoutParams(-1, -1));

        _seek = new TrackSlider(context);
        _seek.Changing += v => { _now!.Text = Skin.Time(v); Scrubbing?.Invoke(v); };
        _seek.Committed += v => { if (Math.Abs(v - _hub.Position) > 0.05) _hub.Seek(v); Scrubbing?.Invoke(null); };
        _now = Skin.Label("00:00", 12, Skin.Text);
        _now.Gravity = GravityFlags.Center;
        _total = Skin.Label("00:00", 12, Skin.Text);
        _total.Gravity = GravityFlags.Center;

        _play = new IconButton(context, "play", 64);
        var both = new BothKeys(on => _hub.Engine.Fast = on);
        _play.Clicked += () => { if (both.Swallow) return; _hub.TogglePlay(); Update(); };
        _prev = new IconButton(context, "prev", 48);
        _prev.Clicked += () => { if (StepRequested is { } step) step(-1); else _hub.Previous(); };
        _next = new IconButton(context, "next", 48);
        both.Watch(_play, _next);
        _next.Clicked += () => { if (both.Swallow) return; if (StepRequested is { } step) step(1); else _hub.Next(); };
        _repeat = new IconButton(context, "repeat_all", 36);
        _repeat.Clicked += () => { _hub.CycleRepeat(); Update(); };
        _shuffle = new IconButton(context, "shuffle", 36);
        _shuffle.Clicked += () => { _hub.ToggleShuffle(); Update(); };

        _collapse = new IconButton(context, Icon.Collapse);
        _collapse.Clicked += () => CollapseRequested?.Invoke();
        _lyrics = new IconButton(context, Icon.Lyrics) { Visibility = ViewStates.Gone, ContentDescription = Tr.S(Resource.String.lyrics) };
        _lyrics.Clicked += () => LyricsRequested?.Invoke();
        _queue = new IconButton(context, Icon.Queue);
        _queue.Clicked += () => QueueRequested?.Invoke();
        _menu = new IconButton(context, Icon.Menu);
        _menu.Clicked += () => MenuRequested?.Invoke(_menu);

        Add(_seek, 0, 0);
        Add(_now, 52, 20);
        Add(_total, 52, 20);
        Add(_play, 64, 64);
        Add(_prev, 48, 48);
        Add(_next, 48, 48);
        Add(_repeat, 46, 46);
        Add(_shuffle, 46, 46);
        Add(_collapse, 40, 40);
        Add(_lyrics, 40, 40);
        Add(_queue, 40, 40);
        Add(_menu, 40, 40);

        void Add(View v, int w, int h) => _panel.AddView(v, new LayoutParams(Skin.Dp(w), Skin.Dp(h)));
    }

    /// <summary>Плавно показать / спрятать управление вместе с затемнением.</summary>
    public void ShowControls(bool shown, bool animate = true)
    {
        _shown = shown;
        _panel.Animate()!.Cancel();
        if (shown) _panel.Visibility = ViewStates.Visible;
        if (!animate)
        {
            _panel.Alpha = shown ? 1f : 0f;
            if (!shown) _panel.Visibility = ViewStates.Gone;
            return;
        }
        _panel.Animate()!.Alpha(shown ? 1f : 0f).SetDuration(shown ? 260 : 420)
            .WithEndAction(new Java.Lang.Runnable(() => { if (!_shown) _panel.Visibility = ViewStates.Gone; }))!.Start();
    }

    public void Update()
    {
        bool playing = _hub.IsPlaying;
        if (_playing != playing)
        {
            _play.SetAsset(playing ? "pause" : "play");
            _playing = playing;
        }
        _repeat.SetAsset(_hub.Repeat == RepeatMode.One ? "repeat_one" : "repeat_all");
        _repeat.Image!.Alpha = _hub.Repeat == RepeatMode.Off ? 0.5f : 1f;
        _shuffle.Image!.Alpha = _hub.Shuffle ? 1f : 0.5f;
    }

    public void UpdateProgress()
    {
        double duration = _hub.Duration, position = _hub.Position;
        _seek.Maximum = Math.Max(0.001, duration);
        _seek.Value = position;
        if (!_seek.IsDragging) _now.Text = Skin.Time(position);
        bool live = _hub.Engine.Radio is not null;
        _seek.Visibility = live ? ViewStates.Invisible : ViewStates.Visible;
        _total.Text = live ? Tr.S(Resource.String.stream_live) : Skin.Time(duration);
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        float length = BodyBottom - BodyTop, height = CassetteLayout.CanvasWidth;
        _scale = Math.Min(w / length, h / height);
        float bw = length * _scale, bh = height * _scale;
        _cassette = new RectF((w - bw) / 2f, (h - bh) / 2f, (w + bw) / 2f, (h + bh) / 2f);
        _body.Reset();
        _body.AddRoundRect(_cassette, 18 * _scale, 18 * _scale, Path.Direction.Cw!);
        _shade.SetShader(new LinearGradient(0, Y(ShadeFrom), 0, _cassette.Bottom,
            new[] { 0x00000000, 0x70000000, unchecked((int)0xB8000000) },
            new[] { 0f, 0.42f, 1f }, Shader.TileMode.Clamp!));
    }

    private float Y(float canvasX) => _cassette.Top + canvasX * _scale;

    /// <summary>Слой кнопок: рисует затемнение по форме корпуса и расставляет всё по его координатам.</summary>
    private sealed class Panel : FrameLayout
    {
        private readonly CassetteControls _o;

        public Panel(Context context, CassetteControls owner) : base(context)
        {
            _o = owner;
            SetWillNotDraw(false);
        }

        protected override void OnDraw(Canvas canvas)
        {
            int save = canvas.Save();
            canvas.ClipRect(_o._cassette.Left, _o.Y(ShadeFrom), _o._cassette.Right, _o._cassette.Bottom);
            canvas.DrawPath(_o._body, _o._shade);
            canvas.RestoreToCount(save);
        }

        protected override void OnLayout(bool changed, int left, int top, int right, int bottom)
        {
            float s = _o._scale, cx = _o._cassette.CenterX();
            float buttons = _o.Y(ButtonsX), seek = _o.Y(SeekX);
            // на низких экранах кнопки уменьшаются вместе с кассетой
            float fit = Math.Min(1f, 150f * s / Skin.Dp(64));
            Put(_o._play, cx, buttons, fit);
            Put(_o._prev, cx - StepNear * s, buttons, fit);
            Put(_o._next, cx + StepNear * s, buttons, fit);
            Put(_o._repeat, cx - StepFar * s, buttons, fit);
            Put(_o._shuffle, cx + StepFar * s, buttons, fit);

            float half = SeekHalf * s;
            int time = Skin.Dp(52);
            Put(_o._now, cx - half + time / 2f, seek, 1);
            Put(_o._total, cx + half - time / 2f, seek, 1);
            int sw = (int)(2 * half) - 2 * time - Skin.Dp(8);
            _o._seek.Measure(MeasureSpec.MakeMeasureSpec(sw, MeasureSpecMode.Exactly),
                             MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
            Put(_o._seek, cx, seek, 1);

            int edge = Skin.Dp(30), step = Skin.Dp(44);
            Put(_o._collapse, edge, edge, 1);
            Put(_o._menu, right - left - edge, edge, 1);
            Put(_o._queue, right - left - edge - step, edge, 1);
            Put(_o._lyrics, right - left - edge - 2 * step, edge, 1);
        }

        private static void Put(View v, float cx, float cy, float scale)
        {
            int w = v.MeasuredWidth, h = v.MeasuredHeight;
            int l = (int)(cx - w / 2f), t = (int)(cy - h / 2f);
            v.Layout(l, t, l + w, t + h);
            v.ScaleX = v.ScaleY = scale;
        }
    }
}
