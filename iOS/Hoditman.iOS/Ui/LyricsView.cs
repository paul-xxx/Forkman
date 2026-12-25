using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Library;
using Hoditman.Droid.Core;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>
/// Текст песни, как на Android: поющаяся строка светится и держится посередине, соседние подтягиваются за ней,
/// у краёв текст гаснет, нажатие на строку перематывает. Пока листают пальцем, караоке не мешает и возвращается через 4 секунды.
/// </summary>
public sealed class LyricsView : UIView
{
    private static readonly UIColor Bright = UIColor.White, Dim = Skin.White(0x66), Unsung = Skin.White(0x8C), Reading = Skin.White(0xE6), Second = Skin.Rgb(0xF0D595);

    private readonly UIScrollView _scroll = new() { ShowsVerticalScrollIndicator = false, Bounces = false, ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Never };
    private readonly CAGradientLayer _fade = new() { Colors = new[] { UIColor.Clear.CGColor, UIColor.Black.CGColor, UIColor.Black.CGColor, UIColor.Clear.CGColor } };
    private readonly List<UILabel> _lines = new();
    private readonly List<(double Top, double Height)> _places = new();
    private Lyrics? _lyrics;
    private LibraryTrack? _track;
    private int _active = -1, _sung = -1;
    private long _manualUntil;
    private CGSize _laid;

    public bool HasText => _lyrics is not null;
    public event Action? Loaded;

    public LyricsView()
    {
        AddSubview(_scroll);
        Layer.Mask = _fade;
        _scroll.Scrolled += (_, _) => { if (_scroll.Dragging || _scroll.Decelerating) _manualUntil = Environment.TickCount64 + 4000; };
    }

    public async void Load(LibraryTrack? track)
    {
        if (ReferenceEquals(track, _track)) return;
        _track = track;
        if (track is null) { Show(null); return; }
        var found = await Task.Run(() =>
        {
            try { using var file = File.OpenRead(Player.PathOf(track)); return LyricsReader.Read(file); }
            catch (Exception) { return null; }
        });
        // прежний текст стоит, пока не прочитан новый: иначе между песнями мелькала бы обложка
        if (ReferenceEquals(track, _track)) Show(found);
    }

    private void Show(Lyrics? lyrics)
    {
        _lyrics = lyrics;
        _active = _sung = -1;
        _manualUntil = 0;
        foreach (var old in _lines) old.RemoveFromSuperview();
        _lines.Clear();
        _places.Clear();
        _laid = CGSize.Empty;
        _scroll.ContentOffset = CGPoint.Empty;
        for (int i = 0; lyrics is not null && i < lyrics.Lines.Count; i++)
        {
            var line = lyrics.Lines[i];
            var label = Skin.Note(line.Text.Length > 0 ? line.Text : lyrics.Synced ? "♪" : " ", lyrics.Synced ? 21 : 16, lyrics.Synced ? Dim : Reading, UITextAlignment.Center);
            if (lyrics.Synced)
            {
                double start = line.Start;
                Skin.Tap(label, () => { _manualUntil = 0; Player.I.Seek(start); Update(); });
            }
            _lines.Add(label);
            _scroll.AddSubview(label);
        }
        SetNeedsLayout();
        Loaded?.Invoke();
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _fade.Frame = Bounds;
        double edge = Math.Min(0.45, 56 / Math.Max(1, (double)Bounds.Height));
        _fade.Locations = new NSNumber[] { 0, edge, 1 - edge, 1 };
        CATransaction.Commit();
        _scroll.Frame = Bounds;
        if (_laid == Bounds.Size || _lines.Count == 0 || Bounds.Width < 60) return;
        _laid = Bounds.Size;
        // у караоке сверху и снизу пусто, чтобы первая и последняя строки тоже вставали посередине
        bool synced = _lyrics!.Synced;
        double half = synced ? Math.Max(0, Bounds.Height / 2 - 24) : 40, y = half, gap = synced ? 8 : 3, width = Bounds.Width - 52;
        _places.Clear();
        foreach (var label in _lines)
        {
            double height = Math.Ceiling(label.SizeThatFits(new CGSize(width, 10_000)).Height);
            Skin.Put(label, 26, y + gap, width, height);
            _places.Add((y, height + 2 * gap));
            y += height + 2 * gap;
        }
        _scroll.ContentSize = new CGSize(Bounds.Width, y + half);
        Update(false);
    }

    /// <summary>Подсветить то, что поют сейчас, и подвести строку к середине.</summary>
    public void Update(bool animated = true)
    {
        if (_lyrics is not { Synced: true } lyrics || Superview is { Hidden: true }) return;
        double seconds = Player.I.Position;
        int at = lyrics.LineAt(seconds);
        if (at != _active)
        {
            if (_active >= 0) Paint(_active, -1);
            (_active, _sung) = (at, -1);
        }
        if (at >= 0)
        {
            int sung = Lyrics.Sung(lyrics.Lines[at], seconds);
            if (sung != _sung) Paint(at, _sung = sung);
        }
        if (Environment.TickCount64 >= _manualUntil) Follow(animated);
    }

    /// <param name="sung">−1 — не поют, иначе сколько букв уже спето.</param>
    private void Paint(int index, int sung)
    {
        var (label, line) = (_lines[index], _lyrics!.Lines[index]);
        var lit = line.Voice > 1 ? Second : Bright;                  // второй голос дуэта теплее первого
        string text = line.Text.Length > 0 ? line.Text : "♪";
        if (sung < 0 || line.Text.Length == 0 || sung >= text.Length)
        {
            label.AttributedText = new NSAttributedString(text, label.Font, sung < 0 ? Dim : lit);
            return;
        }
        var words = new NSMutableAttributedString(text, label.Font, Unsung);
        if (sung > 0) words.AddAttribute(UIStringAttributeKey.ForegroundColor, lit, new NSRange(0, sung));
        label.AttributedText = words;
    }

    private void Follow(bool animated)
    {
        if (_places.Count == 0) return;
        double view = _scroll.Bounds.Height;
        var (top, height) = _places[Math.Max(0, _active)];
        double target = Math.Clamp(top + height / 2 - view / 2, 0, Math.Max(0, _scroll.ContentSize.Height - view)), moved = target - _scroll.ContentOffset.Y;
        if (Math.Abs(moved) < 2) return;
        _scroll.SetContentOffset(new CGPoint(0, target), false);

        // список уже на новом месте, а строки туда съезжаются: каждая следующая трогается чуть позже предыдущей
        double limit = view * 0.7, shift = Math.Clamp(moved, -limit, limit);
        for (int i = 0; i < _lines.Count; i++)
        {
            var label = _lines[i];
            double now = label.Layer.PresentationLayer is { } shown && label.Layer.AnimationKeys is { Length: > 0 } ? shown.AffineTransform.Ty : 0;
            bool near = _places[i].Top + _places[i].Height > target - limit - 80 && _places[i].Top < target + view + limit + 80;
            label.Layer.RemoveAllAnimations();
            label.Transform = CGAffineTransform.MakeIdentity();
            if (!animated || !near) continue;
            label.Transform = CGAffineTransform.MakeTranslation(0, (nfloat)Math.Clamp(now + shift, -limit, limit));
            int behind = Math.Clamp(moved > 0 ? i - _active + 1 : _active + 1 - i, 0, 12);
            Animate(0.58, behind * 0.026, UIViewAnimationOptions.CurveEaseOut | UIViewAnimationOptions.AllowUserInteraction, () => label.Transform = CGAffineTransform.MakeIdentity(), () => { });
        }
    }
}
