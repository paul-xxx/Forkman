using System;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>
/// Корень: библиотека с мини-плеером, поверх — слой «Сейчас играет». Слой едет за пальцем в обе стороны,
/// обложка при этом перелетает между большим местом и маленьким.
/// </summary>
public sealed class RootController : UIViewController
{
    private readonly Player _p = Player.I;
    private readonly UIView _under = new(), _mini = new() { BackgroundColor = Skin.Argb(0xF2161616) };
    private readonly LibraryController _library = new();
    private readonly PlayerController _player = new();
    private readonly UIImageView _cover = new() { ContentMode = UIViewContentMode.ScaleAspectFill, ClipsToBounds = true, BackgroundColor = Skin.Rgb(0x2A2A2A) };
    private readonly UIImageView _flight = new() { ContentMode = UIViewContentMode.ScaleAspectFill, ClipsToBounds = true, Hidden = true };
    private readonly UILabel _title = Skin.Label(14, Skin.Text), _artist = Skin.Label(12, Skin.Text2);
    private readonly UIView _progress = new() { BackgroundColor = Skin.Accent }, _border = new() { BackgroundColor = Skin.White(0x1F) };
    private readonly IconButton _prev = new("prev", 38, Tr.S("prev")), _play = new("play", 46, Tr.S("play_pause")), _next = new("next", 38, Tr.S("next"));
    private double _down = 1;                       // 0 — плеер открыт, 1 — ушёл вниз
    private bool _open;
    private CADisplayLink? _link;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.Black;
        View.AddSubview(_under);
        AddChildViewController(_library);
        _under.AddSubview(_library.View!);
        _library.DidMoveToParentViewController(this);
        _under.AddSubview(_mini);
        _cover.Layer.CornerRadius = 5;
        foreach (var part in new UIView[] { _border, _progress, _cover, _title, _artist, _prev, _play, _next }) _mini.AddSubview(part);
        _prev.Clicked += () => _p.Step(-1);
        _play.Clicked += _p.Toggle;
        _next.Clicked += () => _p.Step(1);
        _mini.AddGestureRecognizer(new UITapGestureRecognizer(Open) { ShouldReceiveTouch = (_, touch) => touch.View is not IconButton });
        _mini.AddGestureRecognizer(new UIPanGestureRecognizer(PullUp) { ShouldBegin = g => ((UIPanGestureRecognizer)g).VelocityInView(_mini).Y < 0 });

        AddChildViewController(_player);
        View.AddSubview(_player.View!);
        _player.DidMoveToParentViewController(this);
        View.AddSubview(_flight);
        _player.CollapseRequested += () => Go(false);
        _player.Dragging += dy => { Stop(); Place(dy / Height); };
        _player.DragReleased += (dy, speed) => Go(!(dy > Height * 0.25 || speed > 1100), 0.26);
        _player.FullChanged += () => { SetNeedsStatusBarAppearanceUpdate(); SetNeedsUpdateOfHomeIndicatorAutoHidden(); };

        _p.TrackChanged += Refresh;
        _p.StateChanged += Refresh;
        _p.Tick += Progress;
        _p.Failed += Failed;
        Refresh();
        Place(1);
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        if (View?.Window is not null || PresentedViewController is not null) return;
        // окно собрано заново (цвет, язык): эти экраны больше не нужны
        Stop();
        _p.TrackChanged -= Refresh;
        _p.StateChanged -= Refresh;
        _p.Tick -= Progress;
        _p.Failed -= Failed;
        _player.Detach();
        _library.Detach();
    }

    public override bool PrefersStatusBarHidden() => _player.Full;
    public override bool PrefersHomeIndicatorAutoHidden => _player.Full;
    public override UIStatusBarStyle PreferredStatusBarStyle() => UIStatusBarStyle.LightContent;

    public override void ViewSafeAreaInsetsDidChange() { base.ViewSafeAreaInsetsDidChange(); View!.SetNeedsLayout(); }

    private double Height => Math.Max(1, View!.Bounds.Height);

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        double w = View!.Bounds.Width, h = View.Bounds.Height, left = View.SafeAreaInsets.Left, right = w - View.SafeAreaInsets.Right;
        Skin.Put(_under, 0, 0, w, h);
        Skin.Put(_player.View!, 0, 0, w, h);
        double mini = _p.Current is null ? 0 : 68 + View.SafeAreaInsets.Bottom;
        var safe = View.SafeAreaInsets;
        _player.Insets = safe;
        _library.Insets = new UIEdgeInsets(safe.Top, safe.Left, mini > 0 ? 0 : safe.Bottom, safe.Right);
        Skin.Put(_library.View!, 0, 0, w, h - mini);
        Skin.Put(_mini, 0, h - mini, w, mini);
        _mini.Hidden = mini == 0;
        Skin.Put(_border, 0, 0, w, 1);
        Skin.Put(_cover, left + 12, 10, 48, 48);
        Skin.Put(_next, right - 48, 14, 40, 40);
        Skin.Put(_play, right - 96, 11, 46, 46);
        Skin.Put(_prev, right - 138, 14, 40, 40);
        double text = right - 144 - (left + 72);
        Skin.Put(_title, left + 72, 16, text, 18);
        Skin.Put(_artist, left + 72, 36, text, 16);
        Progress();
        Place(_down);
    }

    // ─── слой плеера ─────────────────────────────────────────────────────────
    internal void TourCassette() => _player.ShowCassette(true, true);
    public void Open() { if (_p.Current is not null) Go(true); }

    private void PullUp(UIPanGestureRecognizer g)
    {
        if (_p.Current is null) return;
        double up = Math.Max(0, -g.TranslationInView(View).Y), speed = -g.VelocityInView(View).Y;
        if (g.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed) { Stop(); Place(1 - up / Height); }
        else Go(g.State == UIGestureRecognizerState.Ended && (up > Height * 0.2 || speed > 1100), 0.3);
    }

    private void Go(bool open, double seconds = 0)
    {
        Stop();
        _open = open;
        if (open) _player.Open = true;             // закрытие — когда слой уйдёт, чтобы кассета не прыгала на ходу
        double from = _down, to = open ? 0 : 1, began = CAAnimation.CurrentMediaTime();
        if (seconds <= 0) seconds = open ? 0.38 : 0.30;
        _link = CADisplayLink.Create(() =>
        {
            double t = Math.Clamp((CAAnimation.CurrentMediaTime() - began) / seconds, 0, 1);
            Place(from + (to - from) * (1 - Math.Pow(1 - t, open ? 5 : 3)));
            if (t < 1) return;
            Stop();
            _player.Open = _open;
        });
        _link.PreferredFrameRateRange = CAFrameRateRange.Create(60, 120, 120);
        _link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
    }

    private void Stop() { _link?.Invalidate(); _link = null; }

    /// <summary>Слой сдвинут на долю высоты: библиотека под ним отдаляется, обложка летит.</summary>
    private void Place(double down)
    {
        _down = down = Math.Clamp(down, 0, 1);
        double h = Height, near = 0.94 + 0.06 * down;
        var layer = _player.View!;
        layer.Hidden = down >= 0.999;
        layer.Transform = CGAffineTransform.MakeTranslation(0, (nfloat)(h * down));
        // в конце пути слой тает и открывает мини-плеер под собой
        layer.Alpha = (nfloat)(1 - Math.Clamp((down - 0.5) / 0.45, 0, 1));
        var move = CGAffineTransform.MakeScale((nfloat)near, (nfloat)near);
        move.Ty = (nfloat)(-0.2 * h * (1 - near));
        _under.Transform = move;
        _under.Alpha = (nfloat)(0.4 + 0.6 * down);
        Fly(down);
    }

    private void Fly(double p)
    {
        bool flying = p is > 0.001 and < 0.999 && _player.ShowsCover && !_mini.Hidden;
        if (flying && _flight.Hidden) _flight.Image = _player.CoverImage;
        _flight.Hidden = !flying;
        _player.CoverFrame.Hidden = _cover.Hidden = flying;
        if (!flying) return;
        var big = _player.CoverFrame;
        var from = View!.ConvertRectFromView(big.Bounds, big);
        from.Y -= (nfloat)(Height * p);                                  // место на открытом плеере
        double x = _mini.Frame.X + _cover.Center.X, y = _mini.Center.Y - _mini.Bounds.Height / 2 + _cover.Center.Y;
        double size = 1 - Math.Pow(1 - p, 1.5), side = from.Width + (48 - from.Width) * size;
        Skin.Put(_flight, from.GetMidX() + (x - from.GetMidX()) * p - side / 2, from.GetMidY() + (y - from.GetMidY()) * p - side / 2, side, side);
        _flight.Layer.CornerRadius = (nfloat)(5 * p);
    }

    // ─── мини-плеер ──────────────────────────────────────────────────────────
    private void Refresh()
    {
        var track = _p.Current;
        (_title.Text, _artist.Text) = (track?.FileTitle, track?.Artist);
        _cover.Image = Skin.Thumb(track?.Cover);
        _play.SetAsset(_p.IsPlaying ? "pause" : "play");
        if (_mini.Hidden != (track is null)) View!.SetNeedsLayout();
        if (track is null && _open) Go(false);
        Progress();
    }

    private void Progress() => _progress.Frame = new CGRect(0, 0, _mini.Bounds.Width * (_p.Duration > 0 ? Math.Clamp(_p.Position / _p.Duration, 0, 1) : 0), 2);

    private void Failed(string text)
    {
        var alert = UIAlertController.Create(Tr.S("open_failed").Split('\n')[0].Replace("{0}", "").Trim(), text, UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("OK", UIAlertActionStyle.Default, null));
        UIViewController top = this;
        while (top.PresentedViewController is { } next) top = next;
        top.PresentViewController(alert, true, null);
    }
}
