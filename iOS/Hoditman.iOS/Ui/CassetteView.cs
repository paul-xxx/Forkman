using System;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Cassette;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>
/// Экран кассеты: картинка корпуса, надписи и катушки в координатах 720×1280, вписанные по корпусу.
/// Две катушки — половины одной картинки: у порванной плёнки верхняя крутится, нижняя стоит.
/// </summary>
public sealed class CassetteView : UIView
{
    private static readonly CGRect Body = new(0, 104, 720, 1148);
    private readonly ReelAnimator _animator = new();
    private readonly UIView _canvas = new(new CGRect(0, 0, 720, 1280)), _clip = new() { ClipsToBounds = true };
    private readonly UIImageView _picture = new(new CGRect(0, 0, 720, 1280));
    private readonly UILabel _title = new(), _artist = new();
    private readonly CALayer _top = new(), _bottom = new();
    private CGImage?[] _frames = Array.Empty<CGImage?>();
    private string _style = "";
    private CassetteKind? _kind;
    private CADisplayLink? _link;
    private int _drawn = -1;
    private bool _torn;

    /// <summary>Во сколько раз катушки быстрее обычного: палец тормозит, мотор подтягивает.</summary>
    public Func<double>? Rate { get; set; }
    public bool ReelsTouchable { get; set; }
    /// <summary>Палец на катушке: сила 0…1; 0 — отпустили.</summary>
    public event Action<float>? ReelHeld;

    public CassetteView()
    {
        AddSubview(_clip);
        _clip.Layer.CornerRadius = 12;
        _clip.AddSubview(_canvas);
        _canvas.AddSubview(_picture);
        _canvas.AddSubview(_title);
        _canvas.AddSubview(_artist);
        var r = CassetteLayout.ReelFrame;
        _top.Frame = new CGRect(r.Left, r.Top, r.Width, r.Height / 2.0);
        _bottom.Frame = new CGRect(r.Left, r.Top + r.Height / 2.0, r.Width, r.Height / 2.0);
        _top.ContentsRect = new CGRect(0, 0, 1, 0.5);
        _bottom.ContentsRect = new CGRect(0, 0.5, 1, 0.5);
        _canvas.Layer.AddSublayer(_top);
        _canvas.Layer.AddSublayer(_bottom);

        var hold = new UILongPressGestureRecognizer(Held) { MinimumPressDuration = 0.16, AllowableMovement = 12 };
        hold.ShouldBegin = g => ReelsTouchable && OnReels(g.LocationInView(_canvas));
        AddGestureRecognizer(hold);
    }

    private static bool OnReels(CGPoint p)
    {
        var r = CassetteLayout.ReelFrame;
        return p.X > r.Left - 40 && p.X < r.Right + 40 && p.Y > r.Top - 20 && p.Y < r.Bottom + 20;
    }

    private NSTimer? _press;

    private void Held(UILongPressGestureRecognizer g)
    {
        if (g.State == UIGestureRecognizerState.Began)
        {
            double from = CAAnimation.CurrentMediaTime();
            // силы нажатия у экрана нет: чем дольше держат, тем сильнее тормозит
            _press = NSTimer.CreateRepeatingScheduledTimer(0.05, _ => ReelHeld?.Invoke((float)Math.Min(1, 0.35 + 0.65 * (CAAnimation.CurrentMediaTime() - from) / 1.4)));
        }
        else if (g.State is UIGestureRecognizerState.Ended or UIGestureRecognizerState.Cancelled or UIGestureRecognizerState.Failed)
        {
            _press?.Invalidate();
            _press = null;
            ReelHeld?.Invoke(0);
        }
    }

    public bool Torn
    {
        get => _torn;
        set { if (_torn != value) { _torn = value; _drawn = -1; ShowFrame(); } }
    }

    public void Show(CassetteKind kind, string title, string artist)
    {
        if (_kind != kind)
        {
            _kind = kind;
            _picture.Image = UIImage.FromFile(Files.Asset("cassette/pictures/" + CassetteChoice.FileName(kind) + ".jpg"));
            string style = CassetteChoice.ReelStyle(kind);
            if (style != _style)
            {
                _style = style;
                _frames = new CGImage?[CassetteLayout.FrameCount];
                for (int i = 0; i < _frames.Length; i++) _frames[i] = UIImage.FromFile(Files.Asset($"cassette/reels/{style}/frame_{i:00}.jpg"))?.CGImage;
            }
            _drawn = -1;
        }
        var model = CassetteLayout.TextModelFor(kind);
        Write(_title, model, title, model.TitleBaseline);
        Write(_artist, model, artist, model.ArtistBaseline);
        ShowFrame();
    }

    /// <summary>Надпись снизу вверх: базовая линия отсчитывается вправо от левого края рамки.</summary>
    private static void Write(UILabel label, CassetteTextModel model, string text, int? baseline)
    {
        label.Hidden = baseline is null;
        if (baseline is null) return;
        label.Transform = CGAffineTransform.MakeIdentity();
        label.Font = UIFont.SystemFontOfSize(model.TextSize, UIFontWeight.Medium);
        label.TextColor = Skin.Rgb(model.Color);
        label.Text = string.IsNullOrWhiteSpace(text) ? CassetteLayout.UnknownTitle : text.ToUpperInvariant();
        label.LineBreakMode = UILineBreakMode.TailTruncation;
        nfloat height = label.Font.LineHeight;
        label.Bounds = new CGRect(0, 0, model.Frame.Height, height);
        label.Center = new CGPoint(model.Frame.Left + baseline.Value - label.Font.Ascender + height / 2, model.Frame.Top + model.Frame.Height / 2.0);
        label.Transform = CGAffineTransform.MakeRotation(-(nfloat)Math.PI / 2);
    }

    public void SetPlaying(bool playing)
    {
        _animator.SetState(playing ? PlayState.Playing : PlayState.Paused);
        if (playing && _link is null)
        {
            _link = CADisplayLink.Create(() =>
            {
                _animator.Rate = _torn ? 1 : Rate?.Invoke() ?? 1;
                if (Window is not null && _animator.Advance(ReelAnimator.Now)) ShowFrame();
            });
            _link.PreferredFrameRateRange = CAFrameRateRange.Create(20, 60, 60);
            _link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
        }
        else if (!playing) { _link?.Invalidate(); _link = null; }
    }

    private void ShowFrame()
    {
        if (_drawn == _animator.Level || _frames.Length == 0) return;
        _drawn = _animator.Level;
        CATransaction.Begin();
        CATransaction.DisableActions = true;                    // без плавного перехода между кадрами
        _top.Contents = _frames[_drawn];
        if (!_torn) _bottom.Contents = _frames[_drawn];
        CATransaction.Commit();
    }

    /// <summary>Плёнку зажевало: корпус вздрагивает.</summary>
    public void Jolt(float power)
    {
        var shake = CAKeyFrameAnimation.FromKeyPath("transform.translation.x");
        nfloat way = 7 * (0.5f + power);
        shake.Values = new NSObject[] { new NSNumber(0), new NSNumber(way), new NSNumber(-way * 0.7), new NSNumber(way * 0.4), new NSNumber(-way * 0.2), new NSNumber(0) };
        shake.Duration = 0.38;
        _clip.Layer.AddAnimation(shake, "jolt");
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        if (Bounds.Width < 4 || Bounds.Height < 4) return;
        nfloat k = (nfloat)Math.Min(Bounds.Width / Body.Width, Bounds.Height / Body.Height);
        _clip.Bounds = new CGRect(0, 0, Body.Width * k, Body.Height * k);
        _clip.Center = new CGPoint(Bounds.GetMidX(), Bounds.GetMidY());
        _canvas.Transform = CGAffineTransform.MakeScale(k, k);
        _canvas.Center = new CGPoint(360 * k, (640 - Body.Y) * k);
    }
}
