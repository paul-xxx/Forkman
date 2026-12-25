using System;
using System.Threading.Tasks;
using CoreAnimation;
using CoreFoundation;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Cassette;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>Витрина кассет: одна крупно, соседки по бокам, листается пальцем.</summary>
public sealed class CassetteShowcase : UIView
{
    private sealed class Card
    {
        public readonly CALayer Holder = new() { Hidden = true }, Picture = new() { MasksToBounds = true }, Dark = new() { BackgroundColor = UIColor.Black.CGColor };
        public bool Loading;
    }

    private readonly Showcase _show = new();
    private readonly UISelectionFeedbackGenerator _click = new();
    private CassetteKind[] _kinds = Array.Empty<CassetteKind>();
    private Card[] _cards = Array.Empty<Card>();
    private int _set, _front = -1;                  // номер серии: опоздавшие картинки прошлой не нужны
    private double _last, _x;
    private CADisplayLink? _link;
    private nfloat _wide;

    /// <summary>Впереди другая кассета.</summary>
    public event Action<int>? Turned;
    /// <summary>Нажали на переднюю.</summary>
    public event Action? Picked;

    public CassetteShowcase()
    {
        ClipsToBounds = false;
        AddGestureRecognizer(new UIPanGestureRecognizer(Pan) { ShouldBegin = g => { var v = ((UIPanGestureRecognizer)g).VelocityInView(this); return Math.Abs(v.X) > Math.Abs(v.Y); } });
        AddGestureRecognizer(new UITapGestureRecognizer(g =>
        {
            double off = g.LocationInView(this).X - Bounds.Width / 2;
            if (Math.Abs(off) > CardWidth / 2) { _show.Go(_show.Front + Math.Sign(off)); Run(); }
            else Picked?.Invoke();
        }));
    }

    private double CardWidth => Math.Min(Bounds.Width * 0.76, 360);
    public static double HeightFor(double width) => Math.Min(width * 0.76, 360) * Showcase.PictureHeight / Showcase.PictureWidth + 56;
    public override CGSize IntrinsicContentSize => new(NoIntrinsicMetric, HeightFor(Bounds.Width > 0 ? Bounds.Width : 390));

    public void Show(CassetteKind[] kinds, int front)
    {
        _set++;
        foreach (var card in _cards) card.Holder.RemoveFromSuperLayer();
        _kinds = kinds;
        _cards = new Card[kinds.Length];
        for (int i = 0; i < _cards.Length; i++)
        {
            var card = _cards[i] = new Card();
            (card.Holder.ShadowOpacity, card.Holder.ShadowRadius, card.Holder.ShadowOffset) = (0.8f, 14, new CGSize(0, 8));
            card.Holder.AddSublayer(card.Picture);
            card.Picture.AddSublayer(card.Dark);
            Layer.AddSublayer(card.Holder);
        }
        _show.Reset(kinds.Length, front);
        _front = _show.Front;
        Load();
        Place();
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        if (_wide != Bounds.Width) { _wide = Bounds.Width; InvalidateIntrinsicContentSize(); }
        Load();
        Place();
    }

    /// <summary>В памяти передняя и по две с боков, остальные загрузятся, когда до них дойдёт.</summary>
    private void Load()
    {
        if (Bounds.Width < 1) return;
        int set = _set, width = (int)Math.Min(CardWidth * TraitCollection.DisplayScale, 1722);
        for (int i = 0; i < _cards.Length; i++)
        {
            int far = Math.Abs(i - _show.Front);
            var (card, kind) = (_cards[i], _kinds[i]);
            if (far > 3) card.Picture.Contents = null;
            if (far > 2 || card.Loading || card.Picture.Contents is not null) continue;
            card.Loading = true;
            Task.Run(() =>
            {
                var image = Lying(kind, width);
                DispatchQueue.MainQueue.DispatchAsync(() => { card.Loading = false; if (set != _set) return; card.Picture.Contents = image; Place(); });
            });
        }
    }

    /// <summary>Стоячая картинка 720×1280 ложится набок, чёрные поля долой.</summary>
    private static CGImage? Lying(CassetteKind kind, int width)
    {
        try
        {
            using var file = UIImage.FromFile(Files.Asset("cassette/pictures/" + CassetteChoice.FileName(kind) + ".jpg"));
            if (file?.CGImage is not { } picture) return null;
            double k = picture.Width / 720.0;
            using var body = picture.WithImageInRect(new CGRect(Showcase.PictureTop * k, (1280 - Showcase.PictureLeft - Showcase.PictureWidth) * k, Showcase.PictureHeight * k, Showcase.PictureWidth * k));
            if (body is null) return null;
            int high = (int)Math.Round(width * Showcase.PictureHeight / Showcase.PictureWidth);
            using var rgb = CGColorSpace.CreateDeviceRGB();
            using var canvas = new CGBitmapContext(null, width, high, 8, width * 4, rgb, CGImageAlphaInfo.NoneSkipLast);
            canvas.InterpolationQuality = CGInterpolationQuality.High;
            // четверть оборота по часовой: верх картинки уходит вправо
            canvas.TranslateCTM(0, high);
            canvas.RotateCTM(-(nfloat)Math.PI / 2);
            canvas.DrawImage(new CGRect(0, 0, high, width), body);
            return canvas.ToImage();
        }
        catch (Exception ex) { Files.Log("showcase: " + ex.Message); return null; }
    }

    private void Place()
    {
        double width = CardWidth, height = width * Showcase.PictureHeight / Showcase.PictureWidth;
        if (width < 1) return;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        for (int i = 0; i < _cards.Length; i++)
        {
            var card = _cards[i];
            var at = _show.Place(i, width, 0);
            card.Holder.Hidden = at.Opacity <= 0 || card.Picture.Contents is null;
            if (card.Holder.Hidden) continue;
            Showcase.Corner a = at.Corners[0], b = at.Corners[1];
            double cos = (b.X - a.X) / width, sin = (b.Z - a.Z) / width;
            var box = new CGRect(0, 0, width, height);
            if (card.Holder.Bounds != box)
            {
                card.Holder.Transform = CATransform3D.Identity;
                card.Holder.Bounds = card.Picture.Frame = card.Dark.Frame = box;
                card.Picture.CornerRadius = (nfloat)(width / 30);
                card.Holder.ShadowPath = UIBezierPath.FromRoundedRect(box, (nfloat)(width / 30)).CGPath;
            }
            card.Holder.Position = new CGPoint(Bounds.Width / 2, Bounds.Height / 2);
            // поворот вокруг вертикали, сдвиг вбок и вглубь, затем перспектива
            var turn = CATransform3D.Identity;
            (turn.M11, turn.M13, turn.M31, turn.M33) = ((nfloat)cos, (nfloat)sin, (nfloat)(-sin), (nfloat)cos);
            (turn.M41, turn.M43) = ((nfloat)((a.X + b.X) / 2), (nfloat)((a.Z + b.Z) / 2));
            var eye = CATransform3D.Identity;
            eye.M34 = (nfloat)(-1 / Showcase.EyeDistance(width));
            card.Holder.Transform = turn.Concat(eye);
            card.Holder.Opacity = (float)at.Opacity;
            card.Dark.Opacity = (float)(1 - at.Light);
        }
        CATransaction.Commit();
    }

    private void Pan(UIPanGestureRecognizer g)
    {
        double step = Showcase.Stride * CardWidth, x = g.TranslationInView(this).X;
        switch (g.State)
        {
            case UIGestureRecognizerState.Began: Halt(); _show.Grab(); _x = x; break;
            case UIGestureRecognizerState.Changed: _show.Drag((_x - x) / step); _x = x; Follow(); Place(); break;
            default: _show.Release(g.State == UIGestureRecognizerState.Ended ? -g.VelocityInView(this).X / step : 0); Run(); break;
        }
    }

    private void Run()
    {
        if (_link is not null) return;
        _last = CAAnimation.CurrentMediaTime();
        _link = CADisplayLink.Create(() =>
        {
            double now = CAAnimation.CurrentMediaTime(), passed = Math.Clamp(now - _last, 0.001, 0.05);
            _last = now;
            if (!_show.Step(passed)) Halt();
            Follow();
            Place();
        });
        _link.PreferredFrameRateRange = CAFrameRateRange.Create(60, 120, 120);
        _link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
    }

    private void Halt() { _link?.Invalidate(); _link = null; }
    public override void MovedToWindow() { base.MovedToWindow(); if (Window is null) Halt(); }

    private void Follow()
    {
        if (_show.Count == 0 || _show.Front == _front) return;
        _front = _show.Front;
        Load();
        _click.SelectionChanged();
        Turned?.Invoke(_front);
    }
}
