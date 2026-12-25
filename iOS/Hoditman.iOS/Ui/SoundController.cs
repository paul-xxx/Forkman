using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CoreGraphics;
using Hoditman.Core.Sound;
using Hoditman.Droid;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>«Настройка звука»: те же карточки, что на Android. Всё применяется на лету.</summary>
public sealed class SoundController : PageController
{
    private static readonly string[] BandNames = { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };
    private readonly EqPreset[] _presets = Enum.GetValues<EqPreset>();
    private readonly DarkCombo _preset = new();
    private readonly EqCurve _curve = new();
    private readonly EqSlider[] _bands = new EqSlider[10];
    private readonly UILabel[] _values = new UILabel[10];
    private readonly UILabel _wear = Skin.Note("", 13, Skin.Accent), _scars = Skin.Note("", 13, Skin.Accent), _room = Skin.Label(13, Skin.Accent);
    private readonly RxtSceneView _thumb = new();
    private Pill _assemble = null!, _splice = null!, _renew = null!;

    private SoundSettings S => P.Sound;

    public SoundController() : base(Tr.S("sound_title")) { }

    private static string Db(double v) { int n = (int)Math.Round(v); return Tr.F("db", n > 0 ? "+" + n : n.ToString()); }
    private static string Percent(double v) => (int)Math.Round(v) + " %";

    /// <summary>Карточка с выключателем: пока выключено, начинка блёклая.</summary>
    private void Effect(string title, string note, bool on, Action<bool> set, params UIView[] body)
    {
        var inside = Skin.Column(12, body);
        Skin.Enable(inside, on);
        var card = AddCard(TitleRow(title, note, Switch(on, value => { set(value); Skin.Enable(inside, value); })));
        if (body.Length > 0) card.AddArrangedSubview(inside);
    }

    private UIView Option(string key, string? note, bool on, Action<bool> set) => TitleRow(Tr.S(key), note is null ? null : Tr.S(note), Switch(on, set), 13);

    private DarkCombo Pick(string[] names, int now, Action<int> set)
    {
        var combo = new DarkCombo();
        combo.SetItems(names, now);
        combo.SelectionChanged += i => { set(i); P.Apply(); };
        return combo;
    }

    protected override void Build()
    {
        // ── эквалайзер ─────────────────────────────────────────────────────
        _preset.SetItems(_presets.Select(EqPresets.Name).ToArray(), Array.IndexOf(_presets, S.EqPreset));
        _preset.SelectionChanged += i => ApplyPreset(_presets[i]);
        var bands = Skin.Stack(UILayoutConstraintAxis.Horizontal, 0);
        bands.Distribution = UIStackViewDistribution.FillEqually;
        for (int i = 0; i < 10; i++)
        {
            int band = i;
            _bands[i] = Skin.Sized(new EqSlider(Equalizer10.MinGain, Equalizer10.MaxGain), 0, 150);
            _bands[i].Changed += db => OnBand(band, db);
            _values[i] = Skin.Label("0", (nfloat)10.5, Skin.Accent, UIFontWeight.Regular, UITextAlignment.Center);
            var column = Skin.Column(1, _bands[i], Skin.Label(BandNames[i], (nfloat)10.5, Skin.Text2, UIFontWeight.Regular, UITextAlignment.Center), _values[i]);
            column.SetCustomSpacing(4, _bands[i]);
            bands.AddArrangedSubview(column);
        }
        var board = Skin.Column(10, Skin.Sized(_curve, 0, 140), bands);
        board.LayoutMarginsRelativeArrangement = true;
        board.DirectionalLayoutMargins = new NSDirectionalEdgeInsets(10, 10, 6, 10);
        Skin.Round(board, Skin.White(0x0F), 10);
        AddCard(TitleRow(Tr.S("equalizer"), null, Skin.Sized(_preset, 170, 0)), board, Skin.Note(Tr.S("eq_hint"), 12, Skin.Half));
        SyncBands();

        AddCard(Slide("Deep Bass", DeepBass.MinLevel, DeepBass.MaxLevel, 1, S.DeepBassLevel, Db, v => S.DeepBassLevel = (int)Math.Round(v)));

        Effect("HFX · AI", Tr.S("hfx_desc"), S.HfxEnabled, on => S.HfxEnabled = on,
            Slide(Tr.S("strength"), -12, 12, 1, S.HfxLevelDb, Db, v => S.HfxLevelDb = (float)Math.Round(v), Tr.S("hfx_info")));

        var vinyls = Enum.GetValues<VinylType>();
        Effect("Vinyl", Tr.S("vinyl_desc"), S.VinylEnabled, on => S.VinylEnabled = on,
            Pick(vinyls.Select(VinylName).ToArray(), Array.IndexOf(vinyls, S.VinylType), i => S.VinylType = vinyls[i]),
            Slide(Tr.S("amount"), 0, 100, 5, S.VinylAmount, Percent, v => S.VinylAmount = (int)Math.Round(v), Tr.S("vinyl_hint")),
            Slide(Tr.S("vinyl_clicks"), 0, 100, 5, S.VinylClicks, Percent, v => S.VinylClicks = (int)Math.Round(v), Tr.S("vinyl_clicks_hint")));

        // ── плёнка ─────────────────────────────────────────────────────────
        Effect(Tr.S("tape_title"), Tr.S("tape_desc"), S.TapeEnabled, on => S.TapeEnabled = on,
            Slide(Tr.S("tape_wear"), 0, 100, 5, S.TapeWear, Percent, v => S.TapeWear = (int)Math.Round(v)),
            Option("tape_wow", null, S.TapeWow, on => S.TapeWow = on),
            Option("tape_hiss", null, S.TapeHiss, on => S.TapeHiss = on),
            Option("tape_dropouts", null, S.TapeDropouts, on => S.TapeDropouts = on),
            Option("tape_by_cassette", "tape_by_cassette_hint", S.TapeByCassette, on => S.TapeByCassette = on),
            Option("tape_romantik", "tape_romantik_hint", S.TapeRomantik, on => S.TapeRomantik = on),
            Option("tape_side_b", "tape_side_b_hint", S.TapeSideB, on => S.TapeSideB = on));

        // ── износ трека, который играет ────────────────────────────────────
        var worn = Skin.Column(4, _wear, Skin.Note(Tr.S("track_wear_hint"), 11, Skin.Text3));
        Skin.Enable(worn, S.TrackWear);
        _assemble = new Pill(Tr.S("assemble_tape"), () => { P.Assemble(); ShowWear(); });
        _splice = new Pill(Tr.S("splice_tape"), () => { P.Engine.Wear.Splice(); P.Apply(); ShowWear(); });
        _renew = new Pill(Tr.S("track_wear_renew"), () => { P.Engine.Wear.Renew(); P.Apply(); ShowWear(); });
        var pills = Skin.Column(8, _assemble, _splice, _renew);
        pills.Alignment = UIStackViewAlignment.Leading;
        AddCard(TitleRow(Tr.S("track_wear"), Tr.S("track_wear_desc"), Switch(S.TrackWear, on => { S.TrackWear = on; P.Engine.ApplySettings(); Skin.Enable(worn, on); ShowWear(); })), worn, _scars, pills);
        ShowWear();

        Effect(Tr.S("tube_title"), Tr.S("tube_desc"), S.TubeEnabled, on => S.TubeEnabled = on,
            Slide(Tr.S("tube_heat"), 0, 100, 5, S.TubeHeat, Percent, v => S.TubeHeat = (int)Math.Round(v)));

        var phases = Enum.GetValues<BassPhaseType>();
        Effect("Bass Phase", Tr.S("dc_desc"), S.BassPhaseEnabled, on => S.BassPhaseEnabled = on,
            Pick(phases.Select(PhaseName).ToArray(), Array.IndexOf(phases, S.BassPhaseType), i => S.BassPhaseType = phases[i]));

        // ── окружение ──────────────────────────────────────────────────────
        var text = Skin.Column(4, Skin.Label(Tr.S("rxt_title"), 16, Skin.Text), Skin.Note(Tr.S("rxt_desc"), 12, Skin.Half), _room);
        text.SetContentHuggingPriority(1, UILayoutConstraintAxis.Horizontal);
        Link(AddCard(Skin.Row(8, text, Skin.Sized(_thumb, 96, 60), Chevron())), () => PresentViewController(new RxtController(ShowRoom), false, null));
        ShowRoom();

        Effect("Normalizer", Tr.S("normalizer_desc"), S.NormalizerEnabled, on => S.NormalizerEnabled = on);
        Effect("Direct", Tr.S("direct_desc"), S.DirectSource, on => S.DirectSource = on);
    }

    private void ShowRoom() { _room.Text = RxtScene.Name(S.RxtMode); _thumb.Mode = S.RxtMode; }

    /// <summary>«Прослушано раз: 12 · износ: 26 %» и дефекты плёнки; они бывают и без счёта прослушиваний.</summary>
    private void ShowWear()
    {
        var wear = P.Engine.Wear;
        _wear.Text = Tr.F("track_wear_state", wear.Plays, (int)Math.Round(TapeEmulator.Worn(wear.Plays) * 100));
        var parts = new List<string>();
        if (wear.TornAt is { } torn) parts.Add(Tr.F("track_torn", Skin.Time(torn)));
        if (wear.ScarCount > 0) parts.Add(Tr.F("track_scars", wear.ScarCount));
        if (wear.SpliceCount > 0) parts.Add(Tr.F("track_splices", wear.SpliceCount));
        _scars.Text = string.Join(" · ", parts);
        _scars.Hidden = parts.Count == 0;
        _splice.Hidden = wear.TornAt is null;
        _assemble.Hidden = !wear.Apart;
        Skin.Enable(_renew, S.TrackWear || parts.Count > 0 || wear.Apart);
    }

    // ─── эквалайзер ──────────────────────────────────────────────────────────
    private void SyncBands()
    {
        for (int i = 0; i < 10; i++)
        {
            int g = i < S.EqGains.Length ? S.EqGains[i] : 0;
            _bands[i].Value = g;
            _values[i].Text = g > 0 ? "+" + g : g.ToString();
        }
        _curve.Gains = S.EqGains;
    }

    /// <summary>Свой пресет хранит свои десять полос.</summary>
    private int[] Slot(EqPreset preset)
    {
        var s = P.Settings;
        if (preset == EqPreset.Custom2) return s.EqCustom2.Length == Equalizer10.Bands ? s.EqCustom2 : s.EqCustom2 = new int[Equalizer10.Bands];
        return s.EqCustom1.Length == Equalizer10.Bands ? s.EqCustom1 : s.EqCustom1 = new int[Equalizer10.Bands];
    }

    private void OnBand(int band, int db)
    {
        var gains = new int[Equalizer10.Bands];
        Array.Copy(S.EqGains, gains, Math.Min(gains.Length, S.EqGains.Length));
        gains[band] = db;
        // правка заводского пресета переводит в Custom 1
        if (S.EqPreset is not (EqPreset.Custom1 or EqPreset.Custom2))
        {
            S.EqPreset = EqPreset.Custom1;
            _preset.SelectedIndex = Array.IndexOf(_presets, EqPreset.Custom1);
        }
        Array.Copy(gains, Slot(S.EqPreset), gains.Length);
        (S.EqGains, S.EqualizerEnabled) = (gains, true);
        _values[band].Text = db > 0 ? "+" + db : db.ToString();
        _curve.Gains = gains;
        P.Engine.ApplySettings();
    }

    private void ApplyPreset(EqPreset preset)
    {
        S.EqPreset = preset;
        S.EqGains = preset == EqPreset.Off ? new int[Equalizer10.Bands] : (int[])(EqPresets.Curve(preset) ?? Slot(preset)).Clone();
        S.EqualizerEnabled = preset != EqPreset.Off;
        SyncBands();
        P.Apply();
    }

    public override void ViewDidDisappear(bool animated) { base.ViewDidDisappear(animated); P.SaveSession(); }

    private static string VinylName(VinylType type) => type switch
    {
        VinylType.ArmResonance => "Arm resonance",
        VinylType.Turntable => "Turntable",
        VinylType.SurfaceNoise => "Surface noise",
        _ => "Standard"
    };

    private static string PhaseName(BassPhaseType type)
    {
        var m = Regex.Match(type.ToString(), "^Type([ABC])(.+)$");
        return m.Success ? $"Type {m.Groups[1].Value} {m.Groups[2].Value.ToUpperInvariant()}" : type.ToString();
    }
}

/// <summary>Лист «Окружение»: сцена, название, «‹ 1 / 4 ›». Звук меняется сразу, «Отмена» возвращает прежний.</summary>
public sealed class RxtController : SheetController
{
    private readonly Action _done;
    private readonly RxtMode _saved;
    private readonly RxtSceneView _scene = new();
    private readonly UILabel _name = Skin.Label(18, Skin.Text, UIFontWeight.Medium, UITextAlignment.Center), _desc = Skin.Note("", (nfloat)12.5, Skin.Text2, UITextAlignment.Center),
        _pos = Skin.Label(14, Skin.Accent, UIFontWeight.Medium, UITextAlignment.Center);
    private int _index;

    public RxtController(Action done) => (_done, _saved) = (done, P.Sound.RxtMode);

    protected override double PanelHeight => 478 + View!.SafeAreaInsets.Bottom;

    protected override void Build()
    {
        Skin.Fill(new GradientView(0xFF242424, 0xFF101010), Panel);
        _index = Math.Max(0, Array.IndexOf(RxtScene.Pages, _saved));
        IconButton left = new(Icon.Back, Tr.S("prev"), Skin.Text2), right = new(Icon.Chevron, Tr.S("next"), Skin.Text2);
        left.Clicked += () => Step(-1);
        right.Clicked += () => Step(1);
        var nav = Skin.Row(0, Skin.Sized(left, 40, 40), Skin.Sized(_pos, 90, 40), Skin.Sized(right, 40, 40));
        var middle = Skin.Column(0, nav);
        middle.Alignment = UIStackViewAlignment.Center;
        var title = Skin.Sized(Skin.Label(Tr.S("rxt_title"), 20, Skin.Text, UIFontWeight.Medium), 0, 56);
        var body = Skin.Column(8, title, Skin.Sized(_scene, 0, 196), _name, _desc, middle, Skin.Label(Tr.S("rxt_hint"), (nfloat)11.5, Skin.Text3, UIFontWeight.Regular, UITextAlignment.Center));
        body.SetCustomSpacing(0, title);
        Pill cancel = new(Tr.S("cancel"), Close, 14, 8, 20, 0), apply = new(Tr.S("apply"), () => { P.Apply(); Leave(); }, 14, 8, 20, 0);
        cancel.Paint(Skin.White(0x0D), Skin.White(0x29), Skin.Text, null);
        apply.Paint(Skin.AccentA(0x1A), Skin.AccentA(0x4D), Skin.Accent, null);
        var buttons = Skin.Stack(UILayoutConstraintAxis.Horizontal, 0, cancel, apply);
        buttons.Distribution = UIStackViewDistribution.FillEqually;
        Panel.AddSubviews(body, buttons);
        var safe = Panel.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            body.TopAnchor.ConstraintEqualTo(Panel.TopAnchor), body.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor, 20), body.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor, -20),
            buttons.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor), buttons.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor), buttons.BottomAnchor.ConstraintEqualTo(safe.BottomAnchor)
        });
        Grip(title);
        title.UserInteractionEnabled = true;
        foreach (var (way, step) in new[] { (UISwipeGestureRecognizerDirection.Left, 1), (UISwipeGestureRecognizerDirection.Right, -1) })
            Panel.AddGestureRecognizer(new UISwipeGestureRecognizer(() => Step(step)) { Direction = way });
        Update(0);
    }

    /// <summary>Закрыли без «Применить»: вернуть прежнее.</summary>
    protected override void Close() { P.Sound.RxtMode = _saved; P.Apply(); Leave(); }
    private void Leave() { _done(); base.Close(); }

    private void Step(int delta)
    {
        int next = Math.Clamp(_index + delta, 0, RxtScene.Pages.Length - 1);
        if (next == _index) return;
        _index = next;
        P.Sound.RxtMode = RxtScene.Pages[next];
        P.Engine.ApplySettings();
        Update(delta);
    }

    private void Update(int direction)
    {
        var mode = RxtScene.Pages[_index];
        _scene.Mode = mode;
        (_name.Text, _desc.Text, _pos.Text) = (RxtScene.Name(mode), RxtScene.Description(mode), $"{_index + 1} / {RxtScene.Pages.Length}");
        if (direction == 0) return;
        foreach (var part in new UIView[] { _scene, _name, _desc })
        {
            part.Transform = CGAffineTransform.MakeTranslation(direction * 36, 0);
            part.Alpha = 0.3f;
            UIView.Animate(0.24, () => { part.Transform = CGAffineTransform.MakeIdentity(); part.Alpha = 1; });
        }
    }
}

/// <summary>Сцены «Окружения», нарисованные кодом на холсте 320×200, как на Android и Windows.</summary>
public static class RxtScene
{
    public const float W = 320, H = 200;
    public static readonly RxtMode[] Pages = { RxtMode.Off, RxtMode.Studio, RxtMode.Club, RxtMode.Hall };

    private static string Key(RxtMode m) => m switch { RxtMode.Studio => "rxt_studio", RxtMode.Club => "rxt_club", RxtMode.Hall => "rxt_hall", _ => "rxt_off" };
    public static string Name(RxtMode m) => Tr.S(Key(m));
    public static string Description(RxtMode m) => Tr.S(Key(m) + "_desc");

    private sealed record Iso(double Cx, double Cy, double Scale)
    {
        public CGPoint P(double x, double y, double z) => new(Cx + (x - y) * 0.8660254 * Scale, Cy + (x + y) * 0.5 * Scale - z * Scale);
    }

    private readonly record struct Ink(int R, int G, int B, int A = 255)
    {
        public Ink Shade(double k) => new((int)Math.Clamp(R * k, 0, 255), (int)Math.Clamp(G * k, 0, 255), (int)Math.Clamp(B * k, 0, 255), A);
        public UIColor Color => UIColor.FromRGBA((byte)R, (byte)G, (byte)B, (byte)A);
    }

    private static void Poly(CGContext g, Ink c, params CGPoint[] p)
    {
        c.Color.SetFill();
        g.AddLines(p);
        g.ClosePath();
        g.FillPath();
    }

    private static void Box(CGContext g, Iso i, double x, double y, double z, double w, double d, double h, Ink c)
    {
        Poly(g, c.Shade(0.78), i.P(x, y + d, z), i.P(x + w, y + d, z), i.P(x + w, y + d, z + h), i.P(x, y + d, z + h));
        Poly(g, c.Shade(0.55), i.P(x + w, y, z), i.P(x + w, y + d, z), i.P(x + w, y + d, z + h), i.P(x + w, y, z + h));
        Poly(g, c, i.P(x, y, z + h), i.P(x + w, y, z + h), i.P(x + w, y + d, z + h), i.P(x, y + d, z + h));
    }

    private static void Floor(CGContext g, Iso i, double from, double to, Ink c) => Poly(g, c, i.P(from, from, 0), i.P(to, from, 0), i.P(to, to, 0), i.P(from, to, 0));

    private static void Speaker(CGContext g, Iso i, double x, double y)
    {
        Box(g, i, x, y, 0, 0.55, 0.55, 1.9, new(0xE4, 0xE9, 0xEE));
        new Ink(0x4A, 0x55, 0x60).Color.SetStroke();
        g.SetLineWidth(2.2f);
        for (int n = 0; n < 3; n++)
        {
            var c = i.P(x + 0.275, y + 0.55, 1.9 * (0.78 - n * 0.26));
            double r = 0.13 * i.Scale;
            g.StrokeEllipseInRect(new CGRect(c.X - r * 0.62, c.Y - r, r * 1.24, r * 2));
        }
    }

    private static void Glow(CGContext g, Ink c, double x, double y, double r)
    {
        using var rgb = CGColorSpace.CreateDeviceRGB();
        using var fade = new CGGradient(rgb, new[] { (c with { A = 150 }).Color.CGColor, (c with { A = 0 }).Color.CGColor }, new nfloat[] { 0, 1 });
        g.DrawRadialGradient(fade, new CGPoint(x, y), 0, new CGPoint(x, y), (nfloat)r, CGGradientDrawingOptions.None);
    }

    private static void Line(CGContext g, Ink c, double width, CGPoint a, CGPoint b)
    {
        c.Color.SetStroke();
        g.SetLineWidth((nfloat)width);
        g.AddLines(new[] { a, b });
        g.StrokePath();
    }

    private static void Dot(CGContext g, Ink c, double x, double y, double rx, double ry)
    {
        c.Color.SetFill();
        g.FillEllipseInRect(new CGRect(x - rx, y - ry, 2 * rx, 2 * ry));
    }

    public static void Draw(CGContext g, RxtMode mode)
    {
        UIColor.Black.SetFill();
        g.FillRect(new CGRect(0, 0, W, H));
        var iso = new Iso(W / 2, 52, 30);
        switch (mode)
        {
            case RxtMode.Studio:
                Glow(g, new(0x1D, 0x5B, 0x78), W / 2, 92, 120);
                Floor(g, iso, -0.3, 4.4, new(0x1A, 0x27, 0x30));
                Speaker(g, iso, 0.2, 2.6);
                Speaker(g, iso, 2.6, 0.2);
                var red = new Ink(0xE2, 0x2B, 0x3A);
                Box(g, iso, 2.0, 2.0, 0, 1.0, 2.2, 0.5, red);
                Box(g, iso, 2.0, 2.0, 0.5, 0.35, 2.2, 0.55, red.Shade(0.9));
                Box(g, iso, 2.35, 2.0, 0, 1.1, 0.35, 0.8, red);
                Box(g, iso, 2.35, 2.35, 0, 1.1, 1.5, 0.5, red.Shade(1.08));
                Box(g, iso, 2.35, 3.85, 0, 1.1, 0.35, 0.8, red);
                break;
            case RxtMode.Club:
                Poly(g, new(0x13, 0x5E, 0x70, 200), new(70, 10), new(48, 168), new(150, 140));
                Poly(g, new(0x5E, 0x1B, 0x63, 200), new(250, 10), new(272, 168), new(170, 140));
                Floor(g, iso, -0.3, 4.6, new(0x1C, 0x29, 0x31));
                Speaker(g, iso, 0.1, 2.9);
                Speaker(g, iso, 2.9, 0.1);
                Box(g, iso, 1.2, 1.2, 0, 2.0, 2.0, 0.95, new(0x7A, 0x60, 0x82));
                foreach (double a in new[] { 1.75, 2.55 }) { var p = iso.P(a, a, 0.95); Dot(g, new(0x14, 0x0F, 0x18), p.X, p.Y, 9, 5); }
                Line(g, new(0x2E, 0xE6, 0xF0), 2.6, iso.P(1.2, 3.2, 0.62), iso.P(3.2, 3.2, 0.62));
                Line(g, new(0xF0, 0x5A, 0xD8), 2.6, iso.P(3.2, 3.2, 0.62), iso.P(3.2, 1.2, 0.62));
                for (int i = 0; i < 7; i++)
                {
                    int odd = i % 2;
                    var p = iso.P(3.9 - 0.15 * odd, 0.4 + i * 0.6, 0);
                    Dot(g, odd == 0 ? new(0x3E, 0x7C, 0x98) : new(0x9A, 0x4F, 0x98), p.X - 6 + 3 * odd, p.Y + 8 + 6 * odd, 6.5, 6.5);
                }
                break;
            case RxtMode.Hall:
                iso = new Iso(W / 2, 78, 23);
                Floor(g, iso, -0.2, 5.2, new(0x4F, 0x23, 0x1C));
                Floor(g, iso, 0.2, 4.0, new(0x9C, 0x62, 0x3E));
                for (int i = 0; i < 5; i++) Box(g, iso, 0.35 + i * 0.75, 0.35, 0, 0.42, 0.42, 3.0 - i * 0.18, new(0xD9, 0xA9, 0x72));
                for (int row = 0; row < 3; row++)
                    for (int k = 0; k < 5; k++) Box(g, iso, 1.5 + k * 0.72, 3.0 + row * 0.62, 0, 0.55, 0.48, 0.38, new Ink(0xE0, 0x3A, 0x4A).Shade(1 - row * 0.06));
                break;
            default:
                Glow(g, new(0x1D, 0x3C, 0x4E), W / 2, 100, 110);
                iso = new Iso(W / 2, 40, 30);
                Speaker(g, iso, 0.4, 2.9);
                Speaker(g, iso, 2.9, 0.4);
                Line(g, new(0x8E, 0x93, 0x99), 4.5, new(108, 52), new(212, 150));
                Line(g, new(0x8E, 0x93, 0x99), 4.5, new(212, 52), new(108, 150));
                break;
        }
    }
}

public sealed class RxtSceneView : UIView
{
    private RxtMode _mode;

    public RxtSceneView()
    {
        BackgroundColor = UIColor.Clear;
        ContentMode = UIViewContentMode.Redraw;
        UserInteractionEnabled = false;
    }

    public RxtMode Mode { set { _mode = value; SetNeedsDisplay(); } }

    public override void Draw(CGRect rect)
    {
        using var g = UIGraphics.GetCurrentContext()!;
        nfloat k = (nfloat)Math.Min(Bounds.Width / RxtScene.W, Bounds.Height / RxtScene.H);
        g.TranslateCTM((Bounds.Width - RxtScene.W * k) / 2, (Bounds.Height - RxtScene.H * k) / 2);
        UIBezierPath.FromRoundedRect(new CGRect(0, 0, RxtScene.W * k, RxtScene.H * k), 10).AddClip();
        g.ScaleCTM(k, k);
        RxtScene.Draw(g, _mode);
    }
}
