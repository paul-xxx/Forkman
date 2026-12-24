using System;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Cassette;
using Hoditman.Core.Sound;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>«Сейчас играет»: обложка, кассета или текст; свайп вбок и кнопки меняют кассету, вниз — свернуть.</summary>
public sealed class PlayerController : UIViewController
{
    private readonly Player _p = Player.I;
    private readonly UIImageView _backdrop = new() { ContentMode = UIViewContentMode.ScaleAspectFill, ClipsToBounds = true };
    private readonly UIView _art = new() { TranslatesAutoresizingMaskIntoConstraints = false }, _slide = new();
    private readonly UIImageView _cover = new() { ContentMode = UIViewContentMode.ScaleAspectFill, ClipsToBounds = true };
    private readonly CassetteView _cassette = new();
    private readonly LyricsView _lyrics = new() { Hidden = true };
    private readonly UILabel _format = Skin.Label(12, Skin.Accent, UIFontWeight.Medium, UITextAlignment.Center), _title = Skin.Label(22, UIColor.White, UIFontWeight.Semibold, UITextAlignment.Center),
        _artist = Skin.Label(15, Skin.Dim, UIFontWeight.Regular, UITextAlignment.Center), _now = Skin.Label(12, Skin.Dim), _total = Skin.Label(12, Skin.Dim, UIFontWeight.Regular, UITextAlignment.Right);
    private readonly UISlider _seek = new() { MinimumTrackTintColor = Skin.Accent, MaximumTrackTintColor = UIColor.FromWhiteAlpha(1, 0.2f) };
    private readonly UISelectionFeedbackGenerator _click = new();
    private readonly UIImpactFeedbackGenerator _hit = new(UIImpactFeedbackStyle.Heavy);
    private UIButton _play = null!, _shuffle = null!, _repeat = null!, _star = null!, _text = null!;
    private bool _seeking, _throwing, _armed;
    private nfloat _side;

    public PlayerController() { ModalPresentationStyle = UIModalPresentationStyle.OverFullScreen; }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var view = View!;
        view.BackgroundColor = UIColor.Black;
        Skin.Fill(_backdrop, view);
        Skin.Fill(new UIVisualEffectView(UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemThickMaterialDark)), view);

        _text = Skin.Icon("quote.bubble", 18, Tr.S("lyrics"), () => ShowLyrics(_lyrics.Hidden));
        var top = Skin.Stack(UILayoutConstraintAxis.Horizontal, 4,
            Skin.Icon("chevron.down", 20, Tr.S("collapse_to_library"), Close), new UIView(), _text,
            Skin.Icon("list.bullet", 18, Tr.S("queue_title"), () => Sheet(new QueueController())),
            Skin.Icon("slider.horizontal.3", 18, Tr.S("sound_title"), () => Sheet(new SoundController())),
            Skin.Icon("gearshape", 18, Tr.S("settings_title"), () => Sheet(new SettingsController())));

        _art.ClipsToBounds = false;
        Skin.Fill(_slide, _art);
        _slide.AddSubview(_cover);
        Skin.Fill(_cassette, _slide);
        Skin.Fill(_lyrics, _art);
        _cover.Layer.CornerRadius = 10;
        _art.AddGestureRecognizer(new UITapGestureRecognizer(() => { if (_lyrics.Hidden) Flip(); }) { CancelsTouchesInView = false });
        var pan = new UIPanGestureRecognizer(Pan) { ShouldBegin = g => _lyrics.Hidden && !_throwing };
        view.AddGestureRecognizer(pan);

        _cassette.Rate = () => { double speed = _p.Engine.Chain.Chew.Speed; return speed < 1 ? Math.Max(0, 1 - (1 - speed) * 3) : 1 + (speed - 1) * 4; };
        _cassette.ReelHeld += force => { _p.HoldReel(force); CheckTorn(force > 0); };

        _star = Skin.Icon("star", 18, Tr.S("tab_favorites"), () => { if (_p.Current is { } t) _p.ToggleFavorite(t); });
        var names = Skin.Stack(UILayoutConstraintAxis.Vertical, 4, _format, _title, _artist);
        var spacer = new UIView();
        spacer.WidthAnchor.ConstraintEqualTo(44).Active = true;
        var middle = Skin.Stack(UILayoutConstraintAxis.Horizontal, 6, spacer, names, _star);
        middle.Alignment = UIStackViewAlignment.Center;

        _seek.TouchDown += (_, _) => _seeking = true;
        _seek.ValueChanged += (_, _) => _now.Text = Skin.Time(_seek.Value);
        void Done(object? s, EventArgs e) { _seeking = false; _p.Seek(_seek.Value); }
        _seek.TouchUpInside += Done;
        _seek.TouchUpOutside += Done;
        _seek.TouchCancel += (_, _) => _seeking = false;
        var times = Skin.Stack(UILayoutConstraintAxis.Horizontal, 0, _now, _total);
        times.Distribution = UIStackViewDistribution.FillEqually;

        _shuffle = Skin.Icon("shuffle", 18, Tr.S("shuffle"), _p.ToggleShuffle);
        _repeat = Skin.Icon("repeat", 18, Tr.S("repeat"), _p.CycleRepeat);
        _play = Skin.Icon("play.circle.fill", 58, Tr.S("play_pause"), _p.Toggle);
        var buttons = Skin.Stack(UILayoutConstraintAxis.Horizontal, 0, _shuffle,
            Skin.Icon("backward.fill", 26, Tr.S("prev"), () => Step(-1)), _play, Skin.Icon("forward.fill", 26, Tr.S("next"), () => Step(1)), _repeat);
        buttons.Distribution = UIStackViewDistribution.EqualSpacing;
        buttons.Alignment = UIStackViewAlignment.Center;

        var column = Skin.Stack(UILayoutConstraintAxis.Vertical, 10, top, _art, middle, _seek, times, buttons);
        view.AddSubview(column);
        var safe = view.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            column.TopAnchor.ConstraintEqualTo(safe.TopAnchor, 4), column.BottomAnchor.ConstraintEqualTo(safe.BottomAnchor, -12),
            column.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor, 16), column.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor, -16)
        });
        _art.SetContentHuggingPriority(1, UILayoutConstraintAxis.Vertical);
        _art.SetContentCompressionResistancePriority(1, UILayoutConstraintAxis.Vertical);

        _lyrics.Loaded += () => { _text.Enabled = _lyrics.HasText; if (!_lyrics.HasText) ShowLyrics(false); };
        _p.TrackChanged += Refresh;
        _p.StateChanged += Transport;
        _p.SettingsChanged += Refresh;
        _p.Tick += Progress;
        _p.Shaken += Shaken;
        Refresh();
    }

    /// <summary>Экран выбросили (смена цвета или языка): он больше не слушает плеер.</summary>
    public void Detach()
    {
        _p.TrackChanged -= Refresh;
        _p.StateChanged -= Transport;
        _p.SettingsChanged -= Refresh;
        _p.Tick -= Progress;
        _p.Shaken -= Shaken;
        _cassette.SetPlaying(false);
    }

    private void Close() => DismissViewController(true, null);
    private void Sheet(UIViewController page) => PresentViewController(new UINavigationController(page), true, null);

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        nfloat side = (nfloat)Math.Min(_art.Bounds.Width * 0.86, _art.Bounds.Height * 0.9);
        _cover.Bounds = new CGRect(0, 0, side, side);
        _cover.Center = new CGPoint(_art.Bounds.GetMidX(), _art.Bounds.GetMidY());
    }

    private void Refresh()
    {
        var track = _p.Current;
        _title.Text = track?.FileTitle ?? Tr.S("nothing_playing");
        _artist.Text = string.Join(" · ", Array.FindAll(new[] { track?.Artist ?? "", track?.Album ?? "" }, s => s.Length > 0));
        _format.Text = _p.FormatLabel;
        var cover = Skin.Cover(track?.Cover);
        (_cover.Image, _backdrop.Image) = (cover, track?.Cover is null ? null : cover);
        _cassette.Show(CassetteChoice.Dress(track?.Cassette ?? CassetteKind.Chf), track?.FileTitle ?? "", track?.Artist ?? "");
        _cassette.ReelsTouchable = _p.Settings.ReelTouch && !_p.Sound.DirectSource;
        (_cover.Hidden, _cassette.Hidden) = (_p.CassetteScreen, !_p.CassetteScreen);
        _lyrics.Load(track);
        Transport();
        Progress();
    }

    private void Transport()
    {
        Skin.SetIcon(_play, _p.IsPlaying ? "pause.circle.fill" : "play.circle.fill", 58);
        _shuffle.TintColor = _p.Shuffle ? Skin.Accent : Skin.Dim;
        _repeat.TintColor = _p.Repeat == RepeatMode.Off ? Skin.Dim : Skin.Accent;
        Skin.SetIcon(_repeat, _p.Repeat == RepeatMode.One ? "repeat.1" : "repeat", 18);
        bool favorite = _p.Current is { } t && _p.IsFavorite(t);
        Skin.SetIcon(_star, favorite ? "star.fill" : "star", 18);
        _star.TintColor = favorite ? Skin.Accent : UIColor.White;
        _cassette.SetPlaying(_p.IsPlaying);
        _format.Text = _p.FormatLabel;
    }

    private void Progress()
    {
        _seek.MaxValue = (float)Math.Max(0.01, _p.Duration);
        if (!_seeking) { _seek.Value = (float)_p.Position; _now.Text = Skin.Time(_p.Position); }
        _total.Text = Skin.Time(_p.Duration);
        _lyrics.Update();
        CheckTorn(false);
    }

    private void CheckTorn(bool held)
    {
        bool torn = _p.TapeTorn;
        if (torn == _cassette.Torn) return;
        if (torn && held) _hit.ImpactOccurred(1);
        _cassette.Torn = torn;
    }

    private void Shaken(float power) { if (power >= TapeChew.StrongShake && !_cassette.Hidden) _cassette.Jolt(power); }

    private void Flip()
    {
        _p.CassetteScreen = !_p.CassetteScreen;
        UIView.Transition(_slide, 0.35, UIViewAnimationOptions.TransitionFlipFromRight,
            () => (_cover.Hidden, _cassette.Hidden) = (_p.CassetteScreen, !_p.CassetteScreen), () => { });
        _p.SaveSession();
    }

    private void ShowLyrics(bool on)
    {
        on &= _lyrics.HasText;
        (_lyrics.Hidden, _slide.Hidden) = (!on, on);
        _text.TintColor = on ? Skin.Accent : UIColor.White;
        if (on) _lyrics.Update(false);
    }

    // ─── свайпы ──────────────────────────────────────────────────────────────
    private void Pan(UIPanGestureRecognizer g)
    {
        var move = g.TranslationInView(View);
        var speed = g.VelocityInView(View);
        if (g.State == UIGestureRecognizerState.Began) _side = Math.Abs(speed.X) > Math.Abs(speed.Y) ? 1 : 0;
        bool sideways = _side > 0;
        nfloat width = View!.Bounds.Width;
        int direction = move.X < 0 ? 1 : -1;
        if (g.State == UIGestureRecognizerState.Changed)
        {
            if (!sideways) { View.Transform = CGAffineTransform.MakeTranslation(0, (nfloat)Math.Max(0, move.Y)); return; }
            // до порога обложка на резинке, дальше срывается и идёт за пальцем
            bool can = _p.CanStep(direction), armed = can && Math.Abs(move.X) > width * 0.28;
            if (armed && !_armed) _click.SelectionChanged();
            _armed = armed;
            Shift(armed ? move.X : move.X * (can ? 0.6f : 0.25f), width);
        }
        else if (g.State is UIGestureRecognizerState.Ended or UIGestureRecognizerState.Cancelled)
        {
            bool ended = g.State == UIGestureRecognizerState.Ended;
            if (!sideways)
            {
                if (ended && (move.Y > View.Bounds.Height * 0.22 || speed.Y > 1100)) { Close(); return; }
                UIView.Animate(0.3, () => View.Transform = CGAffineTransform.MakeIdentity());
                return;
            }
            bool flick = Math.Abs(speed.X) > 900 && Math.Sign(speed.X) == Math.Sign(move.X);
            if (ended && _p.CanStep(direction) && (_armed || flick)) Throw(direction);
            else UIView.AnimateNotify(0.5, 0, 0.6f, 0, UIViewAnimationOptions.AllowUserInteraction, () => Shift(0, width), _ => { });
            _armed = false;
        }
    }

    private void Shift(nfloat x, nfloat width)
    {
        _slide.Transform = CGAffineTransform.MakeTranslation(x, 0);
        _slide.Alpha = 1 - 0.5f * (nfloat)Math.Min(1, Math.Abs(x) / width);
    }

    private void Step(int direction)
    {
        if (_lyrics.Hidden && !_throwing && _p.CanStep(direction)) Throw(direction);
        else if (!_throwing) _p.Step(direction);
    }

    /// <summary>Кассета уезжает в сторону, на её место въезжает следующая.</summary>
    private void Throw(int direction)
    {
        _throwing = true;
        nfloat width = View!.Bounds.Width;
        UIView.Animate(0.15, 0, UIViewAnimationOptions.CurveEaseIn, () => { Shift(-direction * width, width); _slide.Alpha = 0; }, () =>
        {
            _p.Step(direction);
            Shift(direction * width, width);
            _slide.Alpha = 0;
            UIView.AnimateNotify(0.38, 0, 0.85f, 0, UIViewAnimationOptions.AllowUserInteraction, () => Shift(0, width), _ => _throwing = false);
        });
    }

    public override void ViewWillAppear(bool animated)
    {
        base.ViewWillAppear(animated);
        View!.Transform = CGAffineTransform.MakeIdentity();
        Refresh();
    }
}
