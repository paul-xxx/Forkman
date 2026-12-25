using System;
using System.Collections.Generic;
using System.Linq;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Cassette;
using Hoditman.Core.Library;
using Hoditman.Core.Sound;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>Окно на весь экран: градиент, шапка 56 с крестиком, под ней карточки.</summary>
public abstract class PageController : UIViewController
{
    protected const int Side = 16;
    protected readonly Player P = Player.I;
    protected readonly UIStackView Cards = Skin.Column(12);
    protected readonly PageScroll Scroll = new();
    private readonly string _heading;

    protected PageController(string title)
    {
        _heading = title;
        ModalPresentationStyle = UIModalPresentationStyle.OverFullScreen;
        ModalTransitionStyle = UIModalTransitionStyle.CrossDissolve;
    }

    protected abstract void Build();

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var view = View!;
        Skin.Fill(GradientView.Page(), view);
        var title = Skin.Label(_heading, 20, Skin.Text, UIFontWeight.Medium);
        title.TranslatesAutoresizingMaskIntoConstraints = false;
        var close = Skin.Sized(new IconButton(Icon.Close, Tr.S("cancel")), 40, 40);
        close.Clicked += () => DismissViewController(true, null);
        Scroll.TranslatesAutoresizingMaskIntoConstraints = false;
        view.AddSubviews(title, close, Scroll);
        Scroll.AddSubview(Cards);
        var safe = view.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            title.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor, 20), title.CenterYAnchor.ConstraintEqualTo(safe.TopAnchor, 28),
            close.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor, -8), close.CenterYAnchor.ConstraintEqualTo(safe.TopAnchor, 28),
            Scroll.TopAnchor.ConstraintEqualTo(safe.TopAnchor, 56), Scroll.BottomAnchor.ConstraintEqualTo(view.BottomAnchor),
            Scroll.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor), Scroll.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor),
            Cards.TopAnchor.ConstraintEqualTo(Scroll.ContentLayoutGuide.TopAnchor, 4), Cards.BottomAnchor.ConstraintEqualTo(Scroll.ContentLayoutGuide.BottomAnchor, -12),
            Cards.LeadingAnchor.ConstraintEqualTo(Scroll.ContentLayoutGuide.LeadingAnchor, Side), Cards.TrailingAnchor.ConstraintEqualTo(Scroll.ContentLayoutGuide.TrailingAnchor, -Side),
            Cards.WidthAnchor.ConstraintEqualTo(Scroll.FrameLayoutGuide.WidthAnchor, 1, -2 * Side)
        });
        Build();
    }

    // ─── кирпичики карточек ──────────────────────────────────────────────────
    protected void Section(string text)
    {
        var label = Skin.Label(text, 12, Skin.Accent, UIFontWeight.Medium);
        var row = Skin.Column(0, label);
        row.LayoutMarginsRelativeArrangement = true;
        row.DirectionalLayoutMargins = new NSDirectionalEdgeInsets(10, 4, 0, 0);
        Cards.AddArrangedSubview(row);
    }

    protected UIStackView AddCard(params UIView[] views)
    {
        var card = Skin.Card(12, views);
        Cards.AddArrangedSubview(card);
        return card;
    }

    /// <summary>Заголовок, подпись под ним и что-то справа.</summary>
    protected static UIStackView TitleRow(string title, string? note, UIView? right, double size = 16)
    {
        var text = Skin.Column(3, Skin.Note(title, (nfloat)size, size < 16 ? Skin.White(0xCC) : Skin.Text));
        if (!string.IsNullOrEmpty(note)) text.AddArrangedSubview(Skin.Note(note, size < 16 ? 11 : 12, size < 16 ? Skin.Text3 : Skin.Half));
        text.SetContentHuggingPriority(1, UILayoutConstraintAxis.Horizontal);
        text.SetContentCompressionResistancePriority(400, UILayoutConstraintAxis.Horizontal);
        return right is null ? Skin.Row(16, text) : Skin.Row(16, text, right);
    }

    protected ToggleSwitch Switch(bool on, Action<bool> set)
    {
        var toggle = new ToggleSwitch(on);
        toggle.Toggled += value => { set(value); P.Apply(); };
        return toggle;
    }

    /// <summary>Подпись, значение акцентом и ползунок под ними.</summary>
    protected UIStackView Slide(string caption, double min, double max, double step, double now, Func<double, string> show, Action<double> set, string? note = null)
    {
        var value = Skin.Label(show(now), 13, Skin.Accent, UIFontWeight.Regular, UITextAlignment.Right);
        value.SetContentHuggingPriority(800, UILayoutConstraintAxis.Horizontal);
        var slider = new TrackSlider(min, max) { Step = step, Value = now };
        slider.Changing += v => { set(v); value.Text = show(v); P.Engine.ApplySettings(); };
        slider.Committed += _ => P.Apply();
        var body = Skin.Column(4, Skin.Row(8, Skin.Label(caption, 13, Skin.White(0xCC)), value), slider);
        if (note is not null) body.AddArrangedSubview(Skin.Note(note, 11, Skin.Text3));
        return body;
    }

    protected static UIView Link(UIStackView card, Action tap)
    {
        Skin.Tap(card, tap);
        return card;
    }

    protected static UIView Chevron() => Skin.Sized(new IconView(Icon.Chevron, Skin.White(0x66)), 16, 16);

    /// <summary>Сменился цвет или язык: собрать все экраны заново.</summary>
    protected static void RebuildWindow()
    {
        foreach (var scene in UIApplication.SharedApplication.ConnectedScenes)
        {
            if (scene is not UIWindowScene { Delegate: SceneDelegate window }) continue;
            if (window.Window?.RootViewController is { PresentedViewController: not null } root) root.DismissViewController(false, window.Rebuild);
            else window.Rebuild();
        }
    }
}

public sealed class SettingsController : PageController
{
    public SettingsController() : base(Tr.S("settings_title")) { }

    protected override void Build()
    {
        var s = P.Settings;
        Section(Tr.S("sec_playback"));
        AddCard(TitleRow(Tr.S("resume"), Tr.S("resume_desc"), Switch(s.ResumePosition, on => s.ResumePosition = on)));
        AddCard(TitleRow(Tr.S("autoplay"), Tr.S("autoplay_desc"), Switch(s.AutoPlay, on => s.AutoPlay = on)));

        var join = new DarkCombo();
        var hint = Skin.Note("", 11, Skin.Text2);
        var fade = Skin.Column(10, Slide(Tr.S("join_length"), 1, 15, 1, s.CrossfadeSeconds, v => Tr.F("join_seconds", (int)Math.Round(v)), v => s.CrossfadeSeconds = (int)Math.Round(v)),
            TitleRow(Tr.S("join_albums"), Tr.S("join_albums_hint"), Switch(s.AlbumsGapless, on => s.AlbumsGapless = on)));
        void ShowJoin()
        {
            hint.Text = Tr.S(s.Join switch { JoinMode.Off => "join_off_hint", JoinMode.Gapless => "join_gapless_hint", _ => "join_crossfade_hint" });
            fade.Hidden = s.Join != JoinMode.Crossfade;
        }
        join.SetItems(new[] { Tr.S("join_off"), Tr.S("join_gapless"), Tr.S("join_crossfade") }, (int)s.Join);
        join.SelectionChanged += i => { s.Join = (JoinMode)i; P.Apply(); ShowJoin(); };
        AddCard(TitleRow(Tr.S("join_title"), null, null), join, hint, fade);
        ShowJoin();

        Section(Tr.S("sec_screen"));
        Link(AddCard(TitleRow(Tr.S("themes_title"), Tr.S("themes_desc"), Chevron())), () => PresentViewController(new ThemesController(), true, null));

        Section(Tr.S("sec_library"));
        var rescan = new Pill(Tr.S("rescan"), () => _ = P.ScanAsync(), 13, 14, 9, 10);
        AddCard(TitleRow(Tr.F("status_library_count", Tr.Tracks(P.Library.Count)), null, rescan));

        Section(Tr.S("sec_experiments"));
        AddCard(TitleRow(Tr.S("shake_title"), Tr.S("shake_phone_desc"), Switch(s.ShakeChews, on => s.ShakeChews = on)));
        AddCard(TitleRow(Tr.S("reel_title"), Tr.S("reel_desc"), Switch(s.ReelTouch, on => s.ReelTouch = on)));

        Section(Tr.S("sec_language"));
        var language = Skin.Sized(new DarkCombo(), 190, 0);
        language.SetItems(Tr.Languages.Select(l => l.Name).Prepend(Tr.S("language_system")).ToArray(), Array.FindIndex(Tr.Languages, l => l.Tag == s.Language) + 1);
        language.SelectionChanged += i =>
        {
            s.Language = i == 0 ? "" : Tr.Languages[i - 1].Tag;
            Tr.Set(s.Language);
            P.Apply();
            NSTimer.CreateScheduledTimer(0.12, _ => RebuildWindow());          // даём списку закрыться
        };
        AddCard(TitleRow(Tr.S("language"), null, language));

        Section(Tr.S("sec_about"));
        AddCard(TitleRow("HODITMAN " + NSBundle.MainBundle.InfoDictionary["CFBundleShortVersionString"], Tr.S("about_text"), null));
    }
}

/// <summary>Темы: «Визуализатор» — витрина кассет, «Плеер» — цвет акцента.</summary>
public sealed class ThemesController : PageController
{
    /// <summary>Смена цвета пересоздаёт экраны: после неё снова открыть «Темы» на вкладке «Плеер».</summary>
    public static bool Reopen { get; set; }

    private readonly UILabel[] _tabs = new UILabel[2];
    private readonly UIView[] _lines = new UIView[2];
    private readonly UIStackView _visualizer = Skin.Column(12), _player = Skin.Column(12), _dots = Skin.Row(5);
    private readonly Pill[] _makers = new Pill[Enum.GetValues<CassetteMaker>().Length];
    private readonly CassetteShowcase _show = new();
    private readonly UILabel _name = Skin.Label(18, Skin.Text, UIFontWeight.Medium, UITextAlignment.Center), _place = Skin.Label(13, Skin.Half, UIFontWeight.Regular, UITextAlignment.Center), _how = Skin.Note("", 12, Skin.Half);
    private PageScroll _makerRow = null!;
    private Pill _take = null!;
    private ToggleSwitch _pin = null!;
    private CassetteMaker _maker;                   // серия на витрине, не обязательно выбранная
    private CassetteKind[] _kinds = Array.Empty<CassetteKind>();
    private int _front, _startTab;

    public ThemesController(int tab = 0) : base(Tr.S("themes_title")) => _startTab = tab;

    protected override void Build()
    {
        var tabs = Skin.Row(24);
        foreach (var (key, i) in new[] { ("theme_visualizer", 0), ("theme_player", 1) })
        {
            _tabs[i] = Skin.Label(Tr.S(key), (nfloat)14.5, Skin.Text);
            _lines[i] = Skin.Sized(new UIView { BackgroundColor = Skin.Accent }, 0, 2);
            var cell = Skin.Column(8, _tabs[i], _lines[i]);
            Skin.Tap(cell, () => ShowTab(i));
            tabs.AddArrangedSubview(cell);
        }
        tabs.AddArrangedSubview(new UIView());
        // вкладки под заголовком окна, а не под краем карточек
        tabs.LayoutMarginsRelativeArrangement = true;
        tabs.DirectionalLayoutMargins = new NSDirectionalEdgeInsets(0, 4, 0, 0);
        Cards.AddArrangedSubview(tabs);
        Cards.AddArrangedSubview(_visualizer);
        Cards.AddArrangedSubview(_player);

        // ── визуализатор ───────────────────────────────────────────────────
        var kinds = Skin.Row(8, Chip(Tr.S("visual_cassette"), true, () => { }));
        foreach (string later in new[] { Tr.S("visual_vinyl"), "Milkdrop 2" })
        {
            var chip = Chip(later + "  ·  " + Tr.S("visual_soon"), false, () => { });
            Skin.Enable(chip, false);
            kinds.AddArrangedSubview(chip);
        }
        Wide(kinds);
        var makers = Skin.Row(8);
        foreach (var maker in Enum.GetValues<CassetteMaker>()) makers.AddArrangedSubview(_makers[(int)maker] = Chip(CassetteChoice.Name(maker), false, () => Open(maker, 0)));
        _makerRow = Wide(makers);

        _show.Turned += index => { _front = index; ShowFront(); };
        _show.Picked += Take;
        Edge(_show);
        _visualizer.SetCustomSpacing(0, _makerRow.Superview!);
        _visualizer.SetCustomSpacing(0, _show.Superview!);
        _visualizer.AddArrangedSubview(_name);
        _visualizer.SetCustomSpacing(2, _name);
        _visualizer.AddArrangedSubview(_place);
        Middle(_dots);
        _take = new Pill("", Take, 14.5, 30, 11, 21);
        _take.Label.Font = UIFont.SystemFontOfSize((nfloat)14.5, UIFontWeight.Medium);
        Middle(_take);
        _visualizer.SetCustomSpacing(18, _take.Superview!);

        _pin = new ToggleSwitch(CassetteChoice.Pinned is not null);
        _pin.Toggled += on => { if (on) Choose(_maker, _kinds[_front]); else Choose(P.Settings.CassetteMaker, null); };
        _visualizer.AddArrangedSubview(Skin.Card(6, TitleRow(Tr.S("cassette_pin"), null, _pin), _how));
        _visualizer.AddArrangedSubview(Skin.Card(0, TitleRow(Tr.S("open_cassette"), Tr.S("open_cassette_desc"), Switch(P.Settings.StartOnCassette, on => P.Settings.StartOnCassette = on))));
        // кому спасибо за картинки
        var site = Skin.Label("Project C-90  ·  c-90.org", 14, Skin.Accent, UIFontWeight.Medium, UITextAlignment.Center);
        Skin.Tap(site, () => UIApplication.SharedApplication.OpenUrl(new NSUrl("http://www.c-90.org/catalogue/tapes"), new UIApplicationOpenUrlOptions(), null));
        _visualizer.AddArrangedSubview(Skin.Column(8, Skin.Note(Tr.S("cassette_credit"), 12, Skin.Text2, UITextAlignment.Center), site));

        // ── плеер ──────────────────────────────────────────────────────────
        var swatches = Skin.Row(8);
        foreach (var (key, rgb) in AccentTheme.All)
        {
            bool current = key == P.Settings.Accent;
            var ring = Skin.Sized(new UIView(), 42, 42);
            if (current) Skin.Round(ring, UIColor.Clear, 21, Skin.Text);
            var dot = new UIView { Frame = new CGRect(5, 5, 32, 32), BackgroundColor = Skin.Rgb(rgb) };
            dot.Layer.CornerRadius = 16;
            ring.AddSubview(dot);
            Skin.Tap(ring, () =>
            {
                if (current) return;
                P.Settings.Accent = key;
                P.Apply();
                Reopen = true;
                RebuildWindow();
            });
            swatches.AddArrangedSubview(ring);
        }
        swatches.AddArrangedSubview(new UIView());
        _player.AddArrangedSubview(Skin.Card(14, TitleRow(Tr.S("theme_accent"), Tr.S("theme_accent_desc"), null), swatches));
        ShowTab(_startTab);

        var chosen = P.Settings.CassetteMaker;
        var kind = CassetteChoice.Pinned ?? CassetteChoice.Dress(P.Current?.Cassette ?? CassetteKind.Ucx, chosen);
        Open(chosen, Array.IndexOf(CassetteChoice.Series(chosen), kind));
    }

    private static Pill Chip(string text, bool on, Action tap)
    {
        var chip = new Pill(text, tap, 13.5, 15, 8, 18);
        Mark(chip, on);
        return chip;
    }

    private static void Mark(Pill chip, bool on) => chip.Paint(on ? Skin.AccentA(0x30) : Skin.PillBg, Skin.AccentA(0x4D), on ? Skin.Text : Skin.White(0xC0), on ? Skin.Accent : Skin.PillBorder);

    /// <summary>Во всю ширину экрана, мимо полей страницы.</summary>
    private void Edge(UIView view)
    {
        var holder = new UIView();
        view.TranslatesAutoresizingMaskIntoConstraints = false;
        holder.AddSubview(view);
        _visualizer.AddArrangedSubview(holder);
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            view.TopAnchor.ConstraintEqualTo(holder.TopAnchor), view.BottomAnchor.ConstraintEqualTo(holder.BottomAnchor),
            view.LeadingAnchor.ConstraintEqualTo(holder.LeadingAnchor, -Side), view.TrailingAnchor.ConstraintEqualTo(holder.TrailingAnchor, Side)
        });
    }

    /// <summary>Ряд, который уезжает вбок за край экрана.</summary>
    private PageScroll Wide(UIStackView row)
    {
        var scroll = new PageScroll();
        scroll.AddSubview(row);
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            row.LeadingAnchor.ConstraintEqualTo(scroll.ContentLayoutGuide.LeadingAnchor, Side), row.TrailingAnchor.ConstraintEqualTo(scroll.ContentLayoutGuide.TrailingAnchor, -Side),
            row.TopAnchor.ConstraintEqualTo(scroll.ContentLayoutGuide.TopAnchor), row.BottomAnchor.ConstraintEqualTo(scroll.ContentLayoutGuide.BottomAnchor),
            row.HeightAnchor.ConstraintEqualTo(scroll.FrameLayoutGuide.HeightAnchor)
        });
        Edge(scroll);
        return scroll;
    }

    private void Middle(UIView view)
    {
        var column = Skin.Column(0, view);
        column.Alignment = UIStackViewAlignment.Center;
        _visualizer.AddArrangedSubview(column);
    }

    private void Choose(CassetteMaker maker, CassetteKind? pinned)
    {
        P.Settings.CassetteMaker = maker;
        P.Settings.PinnedCassette = pinned is { } one ? CassetteChoice.FileName(one) : "";
        P.Apply();
        ShowFront();
    }

    /// <summary>«Выбрать»: одна на все файлы или вся серия, по качеству файла.</summary>
    private void Take() => Choose(_maker, _pin.Checked ? _kinds[_front] : null);

    private void Open(CassetteMaker maker, int front)
    {
        _maker = maker;
        _kinds = CassetteChoice.Series(maker);
        _front = Math.Clamp(front, 0, _kinds.Length - 1);
        for (int i = 0; i < _makers.Length; i++) Mark(_makers[i], i == (int)maker);
        CenterMaker(true);
        _show.Show(_kinds, _front);
        ShowFront();
    }

    private void CenterMaker(bool animated)
    {
        nfloat room = _makerRow.ContentSize.Width - _makerRow.Bounds.Width;
        if (_makerRow.Bounds.Width > 0 && room > 0)
            _makerRow.SetContentOffset(new CGPoint(Math.Clamp(_makers[(int)_maker].Frame.GetMidX() + Side - _makerRow.Bounds.Width / 2, 0, room), 0), animated);
    }

    public override void ViewDidAppear(bool animated) { base.ViewDidAppear(animated); CenterMaker(false); }

    private void ShowFront()
    {
        if (_kinds.Length == 0) return;
        var kind = _kinds[_front];
        var pinned = CassetteChoice.Pinned;
        string maker = CassetteChoice.Name(_maker);
        _name.Text = CassetteChoice.Title(kind);
        _place.Text = $"{maker} · {_front + 1} / {_kinds.Length}";
        foreach (var old in _dots.ArrangedSubviews) old.RemoveFromSuperview();
        for (int i = 0; i < _kinds.Length; i++)
        {
            var dot = Skin.Sized(new UIView { BackgroundColor = i == _front ? Skin.Accent : Skin.White(0x40) }, i == _front ? 14 : 5, 5);
            dot.Layer.CornerRadius = 2.5f;
            _dots.AddArrangedSubview(dot);
        }
        bool taken = pinned is { } one ? one == kind : _maker == P.Settings.CassetteMaker;
        string word = Tr.S(taken ? "visual_chosen" : "visual_choose");
        _take.Text = pinned is null ? word + " · " + maker : word;             // без закрепления выбирается вся серия
        if (taken) _take.Paint(Skin.White(0x1F), Skin.White(0x1F), Skin.Text, null);
        else _take.Paint(Skin.Accent, Skin.AccentA(0xB0), Skin.Rgb(0x17130A), null);
        _how.Text = Tr.S(pinned is null ? "cassette_maker_desc" : "cassette_pin_desc");
    }

    private void ShowTab(int tab)
    {
        for (int i = 0; i < 2; i++) { _tabs[i].TextColor = i == tab ? Skin.Text : Skin.Half; _lines[i].Alpha = i == tab ? 1 : 0; }
        (_visualizer.Hidden, _player.Hidden) = (tab != 0, tab != 1);
    }
}

/// <summary>Лист снизу: сцена под ним темнеет, панель выезжает; вниз пальцем или мимо — закрыть.</summary>
public abstract class SheetController : UIViewController
{
    protected readonly Player P = Player.I;
    protected readonly UIView Panel = new() { ClipsToBounds = true };
    private readonly UIControl _dim = new() { BackgroundColor = UIColor.Black, Alpha = 0 };
    private bool _shown;

    protected SheetController() => ModalPresentationStyle = UIModalPresentationStyle.OverFullScreen;
    protected abstract void Build();
    protected abstract double PanelHeight { get; }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.AddSubview(_dim);
        View.AddSubview(Panel);
        _dim.TouchUpInside += (_, _) => Close();
        Panel.Layer.CornerRadius = 18;
        Panel.Layer.MaskedCorners = CoreAnimation.CACornerMask.MinXMinYCorner | CoreAnimation.CACornerMask.MaxXMinYCorner;
        Build();
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        double w = View!.Bounds.Width, h = View.Bounds.Height, high = Math.Min(PanelHeight, h);
        _dim.Frame = View.Bounds;
        Skin.Put(Panel, 0, h - high, w, high);
        if (!_shown) Panel.Transform = CGAffineTransform.MakeTranslation(0, (nfloat)high);
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        if (_shown) return;
        _shown = true;
        UIView.Animate(0.32, 0, UIViewAnimationOptions.CurveEaseOut, () => { Panel.Transform = CGAffineTransform.MakeIdentity(); _dim.Alpha = 0.45f; }, () => { });
    }

    protected virtual void Close() => UIView.Animate(0.22, 0, UIViewAnimationOptions.CurveEaseIn,
        () => { Panel.Transform = CGAffineTransform.MakeTranslation(0, Panel.Bounds.Height); _dim.Alpha = 0; }, () => DismissViewController(false, null));

    /// <summary>За эту часть лист тянут вниз.</summary>
    protected void Grip(UIView handle) => handle.AddGestureRecognizer(new UIPanGestureRecognizer(g =>
    {
        double y = Math.Max(0, g.TranslationInView(View).Y);
        if (g.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed) Panel.Transform = CGAffineTransform.MakeTranslation(0, (nfloat)y);
        else if (g.State == UIGestureRecognizerState.Ended && (y > 120 || g.VelocityInView(View).Y > 900)) Close();
        else UIView.Animate(0.2, () => Panel.Transform = CGAffineTransform.MakeIdentity());
    }));
}

/// <summary>Очередь: полупрозрачный лист со строками, как в библиотеке.</summary>
public sealed class QueueController : SheetController, IUITableViewDataSource, IUITableViewDelegate
{
    private readonly UITableView _table = new(CGRect.Empty, UITableViewStyle.Plain);
    private readonly UILabel _count = Skin.Label(13, Skin.Text3);

    protected override double PanelHeight => Math.Min(620, View!.Bounds.Height * 0.78);

    protected override void Build()
    {
        Panel.BackgroundColor = Skin.Argb(0xB8101010);
        Skin.Fill(new UIVisualEffectView(UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemUltraThinMaterialDark)), Panel);
        var handle = new UIView { BackgroundColor = Skin.White(0x4D) };
        handle.Layer.CornerRadius = 2;
        var close = new IconButton(Icon.Close, Tr.S("cancel"), Skin.White(0xCC));
        close.Clicked += Close;
        var head = Skin.Row(10, Skin.Label(Tr.S("queue_title"), 20, Skin.Text, UIFontWeight.Medium), _count, new UIView(), Skin.Sized(close, 40, 40));
        var top = Skin.Column(8, head, Skin.Row(8, new Pill(Tr.S("clear"), () => { P.ClearQueue(); Refresh(); }), new UIView()));
        Grip(top);
        _table.TranslatesAutoresizingMaskIntoConstraints = false;
        _table.BackgroundColor = UIColor.Clear;
        _table.SeparatorStyle = UITableViewCellSeparatorStyle.None;
        _table.ShowsVerticalScrollIndicator = false;
        _table.RowHeight = 62;
        (_table.DataSource, _table.Delegate) = (this, this);
        Skin.Sized(handle, 36, 4);
        Panel.AddSubviews(handle, top, _table);
        var safe = Panel.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            handle.TopAnchor.ConstraintEqualTo(Panel.TopAnchor, 8), handle.CenterXAnchor.ConstraintEqualTo(Panel.CenterXAnchor),
            top.TopAnchor.ConstraintEqualTo(handle.BottomAnchor, 6), top.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor, 20), top.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor, -10),
            _table.TopAnchor.ConstraintEqualTo(top.BottomAnchor, 8), _table.BottomAnchor.ConstraintEqualTo(Panel.BottomAnchor),
            _table.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor), _table.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor)
        });
        P.TrackChanged += Refresh;
        Refresh();
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        if (P.Index > 0 && P.Index < P.Queue.Count) _table.ScrollToRow(NSIndexPath.FromRowSection(P.Index - 1, 0), UITableViewScrollPosition.Top, false);
    }

    public override void ViewDidDisappear(bool animated) { base.ViewDidDisappear(animated); P.TrackChanged -= Refresh; }

    private void Refresh()
    {
        _count.Text = P.Queue.Count == 0 ? Tr.S("queue_empty") : Tr.Tracks(P.Queue.Count);
        _table.ReloadData();
    }

    public nint RowsInSection(UITableView tableView, nint section) => P.Queue.Count;

    public UITableViewCell GetCell(UITableView tableView, NSIndexPath path)
    {
        var row = tableView.DequeueReusableCell(RowCell.Id) as RowCell ?? new RowCell();
        var track = P.Queue[path.Row];
        row.Bind(track, path.Row == P.Index, track.Subtitle);
        return row;
    }

    [Export("tableView:didSelectRowAtIndexPath:")]
    public void RowSelected(UITableView tableView, NSIndexPath path) => P.PlayList(P.Queue, path.Row);
}
