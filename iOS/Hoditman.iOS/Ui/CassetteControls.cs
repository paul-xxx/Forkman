using System;
using CoreAnimation;
using CoreGraphics;
using Hoditman.Core.Cassette;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>
/// Управление поверх кассеты, когда телефон лежит боком: play на месте головки, перемотка под наклейкой.
/// Под кнопками корпус плавно темнеет. Мимо кнопок палец достаётся самой кассете.
/// </summary>
public sealed class CassetteControls : UIView
{
    // координаты кассеты 720×1280: X идёт по экрану вниз
    private const double SeekX = 526, ButtonsX = 634, SeekHalf = 520, StepNear = 150, StepFar = 300, ShadeFrom = 400;

    private readonly Player _p = Player.I;
    private readonly CAGradientLayer _shade = new()
    {
        Colors = new[] { Skin.Argb(0x00000000).CGColor, Skin.Argb(0x70000000).CGColor, Skin.Argb(0xB8000000).CGColor }
    };
    private readonly TrackSlider _seek = new();
    private readonly UILabel _now = Skin.Label("00:00", 12, Skin.Text, UIFontWeight.Regular, UITextAlignment.Center), _total = Skin.Label("00:00", 12, Skin.Text, UIFontWeight.Regular, UITextAlignment.Center);
    private readonly IconButton _play = new("play", 64, Tr.S("play_pause")), _prev = new("prev", 48, Tr.S("prev")), _next = new("next", 48, Tr.S("next")),
        _repeat = new("repeat_all", 36, Tr.S("repeat")), _shuffle = new("shuffle", 36, Tr.S("shuffle")), _collapse = new(Icon.Collapse, Tr.S("collapse_to_library")),
        _lyrics = new(Icon.Lyrics, Tr.S("lyrics")), _queue = new(Icon.Queue, Tr.S("queue_title")), _menu = new(Icon.Menu, Tr.S("settings_title"));

    public event Action? CollapseRequested, QueueRequested, LyricsRequested;
    public event Action<UIView>? MenuRequested;
    public event Action<int>? StepRequested;
    /// <summary>Ползунок в руке: секунды; null — отпустили.</summary>
    public event Action<double?>? Scrubbing;
    public bool HasLyrics { set => _lyrics.Hidden = !value; }
    public bool Shown { get; private set; } = true;

    public CassetteControls()
    {
        (_shade.Locations, _shade.MaskedCorners) = (new Foundation.NSNumber[] { 0, 0.42, 1 }, CACornerMask.MinXMaxYCorner | CACornerMask.MaxXMaxYCorner);
        Layer.AddSublayer(_shade);
        foreach (var view in new UIView[] { _seek, _now, _total, _play, _prev, _next, _repeat, _shuffle, _collapse, _lyrics, _queue, _menu }) AddSubview(view);
        _seek.Changing += v => { _now.Text = Skin.Time(v); Scrubbing?.Invoke(v); };
        _seek.Committed += v => { if (Math.Abs(v - _p.Position) > 0.05) _p.Seek(v); Scrubbing?.Invoke(null); };
        var both = new BothKeys(on => _p.Engine.Fast = on);
        both.Watch(_play, _next);
        _play.Clicked += () => { if (!both.Swallow) _p.Toggle(); };
        _prev.Clicked += () => StepRequested?.Invoke(-1);
        _next.Clicked += () => { if (!both.Swallow) StepRequested?.Invoke(1); };
        _repeat.Clicked += _p.CycleRepeat;
        _shuffle.Clicked += _p.ToggleShuffle;
        _collapse.Clicked += () => CollapseRequested?.Invoke();
        _lyrics.Clicked += () => LyricsRequested?.Invoke();
        _queue.Clicked += () => QueueRequested?.Invoke();
        _menu.Clicked += () => MenuRequested?.Invoke(_menu);
    }

    public void ShowControls(bool shown, bool animate = true)
    {
        Shown = shown;
        Animate(animate ? shown ? 0.26 : 0.42 : 0, () => Alpha = shown ? 1 : 0);
    }

    public override UIView? HitTest(CGPoint point, UIEvent? uievent)
    {
        var hit = base.HitTest(point, uievent);
        return ReferenceEquals(hit, this) ? null : hit;
    }

    public void Update()
    {
        _play.SetAsset(_p.IsPlaying ? "pause" : "play");
        _repeat.SetAsset(_p.Repeat == RepeatMode.One ? "repeat_one" : "repeat_all");
        _repeat.Image!.Alpha = _p.Repeat == RepeatMode.Off ? 0.5f : 1;
        _shuffle.Image!.Alpha = _p.Shuffle ? 1 : 0.5f;
    }

    public void UpdateProgress()
    {
        _seek.Maximum = Math.Max(0.001, _p.Duration);
        _seek.Value = _p.Position;
        if (!_seek.IsDragging) _now.Text = Skin.Time(_p.Position);
        _total.Text = Skin.Time(_p.Duration);
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        double w = Bounds.Width, h = Bounds.Height, s = Math.Min(w / 1148, h / 720), cx = w / 2, top = (h - 720 * s) / 2, half = SeekHalf * s;
        double buttons = top + ButtonsX * s, seek = top + SeekX * s, fit = Math.Min(1, 150 * s / 64);
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _shade.Frame = new CGRect(cx - 574 * s, top + ShadeFrom * s, 1148 * s, (720 - ShadeFrom) * s);
        _shade.CornerRadius = (nfloat)(18 * s);
        CATransaction.Commit();

        void Place(UIView view, double x, double y, double width, double height, double scale = 1)
        {
            Skin.Put(view, x - width / 2, y - height / 2, width, height);
            view.Transform = CGAffineTransform.MakeScale((nfloat)scale, (nfloat)scale);
        }
        Place(_play, cx, buttons, 64, 64, fit);
        Place(_prev, cx - StepNear * s, buttons, 48, 48, fit);
        Place(_next, cx + StepNear * s, buttons, 48, 48, fit);
        Place(_repeat, cx - StepFar * s, buttons, 46, 46, fit);
        Place(_shuffle, cx + StepFar * s, buttons, 46, 46, fit);
        Place(_now, cx - half + 26, seek, 52, 20);
        Place(_total, cx + half - 26, seek, 52, 20);
        Place(_seek, cx, seek, 2 * half - 112, 28);
        // вырез экрана — посередине боковой стороны, в углах ему не помешать: значки стоят на чёрном поле, а не на наклейке
        double left = 30, right = w - 30;
        Place(_collapse, left, 30, 40, 40);
        Place(_menu, right, 30, 40, 40);
        Place(_queue, right - 44, 30, 40, 40);
        Place(_lyrics, right - 88, 30, 40, 40);
    }
}
