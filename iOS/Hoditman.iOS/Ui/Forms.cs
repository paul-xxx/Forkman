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

/// <summary>Страница настроек: разделы из строк-переключателей, списков, ползунков и ссылок.</summary>
public abstract class FormController : UITableViewController
{
    protected readonly Player P = Player.I;
    private readonly List<(string Title, string Note, List<Func<UITableViewCell>> Rows)> _sections = new();
    private readonly Dictionary<(int, int), Action> _taps = new();

    protected FormController(string title) : base(UITableViewStyle.InsetGrouped) => Title = title;

    protected abstract void Build();

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        if (NavigationController?.ViewControllers?.Length == 1)
            NavigationItem.RightBarButtonItem = new UIBarButtonItem(UIBarButtonSystemItem.Close, (_, _) => DismissViewController(true, null));
        Rebuild();
    }

    protected void Rebuild()
    {
        _sections.Clear();
        _taps.Clear();
        Build();
        TableView.ReloadData();
    }

    protected void Section(string title = "", string note = "") => _sections.Add((title, note, new()));

    private void Row(Func<UITableViewCell> make, Action? tap = null)
    {
        var rows = _sections[^1].Rows;
        if (tap is not null) _taps[(_sections.Count - 1, rows.Count)] = tap;
        rows.Add(make);
    }

    protected static UITableViewCell Cell(string text, string note = "", UIColor? color = null)
    {
        var c = UIListContentConfiguration.SubtitleCellConfiguration;
        (c.Text, c.SecondaryText) = (text, note.Length > 0 ? note : null);
        c.TextProperties.Color = color ?? UIColor.White;
        c.SecondaryTextProperties.Color = Skin.Dim;
        return new UITableViewCell(UITableViewCellStyle.Default, null) { ContentConfiguration = c, SelectionStyle = UITableViewCellSelectionStyle.None };
    }

    protected void Switch(string text, string note, Func<bool> get, Action<bool> set) => Row(() =>
    {
        var cell = Cell(text, note);
        var on = new UISwitch { On = get(), OnTintColor = Skin.Accent };
        on.ValueChanged += (_, _) => { set(on.On); P.Apply(); Rebuild(); };
        cell.AccessoryView = on;
        return cell;
    });

    protected void Choice(string text, string[] names, Func<int> get, Action<int> set) => Row(() =>
    {
        var cell = Cell(text);
        var b = UIButton.FromType(UIButtonType.System);
        var items = names.Select((n, i) =>
        {
            var action = UIAction.Create(n, null, null, _ => { set(i); P.Apply(); Rebuild(); });
            action.State = i == get() ? UIMenuElementState.On : UIMenuElementState.Off;
            return (UIMenuElement)action;
        }).ToArray();
        b.Menu = UIMenu.Create("", items);
        b.ShowsMenuAsPrimaryAction = true;
        b.SetTitle(names[Math.Clamp(get(), 0, names.Length - 1)] + " ▾", UIControlState.Normal);
        b.TintColor = Skin.Accent;
        b.SizeToFit();
        cell.AccessoryView = b;
        return cell;
    });

    protected void Slide(string text, int min, int max, Func<int> get, Action<int> set, string suffix = " %") => Row(() =>
    {
        var cell = new UITableViewCell(UITableViewCellStyle.Default, null) { SelectionStyle = UITableViewCellSelectionStyle.None };
        var name = Skin.Label(15, UIColor.White);
        var value = Skin.Label(14, Skin.Accent, UIFontWeight.Medium, UITextAlignment.Right);
        name.Text = text;
        value.Text = get() + suffix;
        var slider = new UISlider { MinValue = min, MaxValue = max, Value = get(), MinimumTrackTintColor = Skin.Accent };
        slider.ValueChanged += (_, _) =>
        {
            int v = (int)Math.Round(slider.Value);
            if (v == get()) return;
            set(v);
            value.Text = v + suffix;
            P.Engine.ApplySettings();
        };
        slider.TouchUpInside += (_, _) => P.Apply();
        slider.TouchUpOutside += (_, _) => P.Apply();
        Skin.Fill(Skin.Stack(UILayoutConstraintAxis.Vertical, 4, Skin.Stack(UILayoutConstraintAxis.Horizontal, 8, name, value), slider), cell.ContentView, 14);
        return cell;
    });

    protected void Link(string text, string note, Func<UIViewController> page) => Row(() =>
    {
        var cell = Cell(text, note);
        cell.Accessory = UITableViewCellAccessory.DisclosureIndicator;
        return cell;
    }, () => NavigationController!.PushViewController(page(), true));

    protected void Button(string text, Action tap) => Row(() => Cell(text, "", Skin.Accent), tap);
    protected void Custom(Func<UITableViewCell> make, Action? tap = null) => Row(make, tap);

    public override nint NumberOfSections(UITableView tableView) => _sections.Count;
    public override nint RowsInSection(UITableView tableView, nint section) => _sections[(int)section].Rows.Count;
    public override string? TitleForHeader(UITableView tableView, nint section) => _sections[(int)section].Title is { Length: > 0 } t ? t : null;
    public override string? TitleForFooter(UITableView tableView, nint section) => _sections[(int)section].Note is { Length: > 0 } t ? t : null;
    public override UITableViewCell GetCell(UITableView tableView, NSIndexPath path) => _sections[path.Section].Rows[path.Row]();
    public override void RowSelected(UITableView tableView, NSIndexPath path) { if (_taps.TryGetValue((path.Section, path.Row), out var tap)) tap(); }

    protected static void RebuildWindow()
    {
        foreach (var scene in UIApplication.SharedApplication.ConnectedScenes)
            if (scene is UIWindowScene { Delegate: SceneDelegate window }) window.Rebuild();
    }
}

public sealed class SettingsController : FormController
{
    public SettingsController() : base(Tr.S("settings_title")) { }

    protected override void Build()
    {
        var s = P.Settings;
        Section();
        Link(Tr.S("themes_title"), Tr.S("themes_desc"), () => new ThemesController());
        Link(Tr.S("sound_title"), "", () => new SoundController());

        string hint = Tr.S(s.Join switch { JoinMode.Off => "join_off_hint", JoinMode.Gapless => "join_gapless_hint", _ => "join_crossfade_hint" });
        Section(Tr.S("sec_playback"), hint);
        Choice(Tr.S("join_title"), new[] { Tr.S("join_off"), Tr.S("join_gapless"), Tr.S("join_crossfade") }, () => (int)s.Join, i => s.Join = (JoinMode)i);
        if (s.Join == JoinMode.Crossfade)
        {
            Slide(Tr.S("join_length"), 1, 15, () => s.CrossfadeSeconds, v => s.CrossfadeSeconds = v, "");
            Switch(Tr.S("join_albums"), Tr.S("join_albums_hint"), () => s.AlbumsGapless, on => s.AlbumsGapless = on);
        }

        Section(Tr.S("sec_experiments"));
        Switch(Tr.S("shake_title"), Tr.S("shake_phone_desc"), () => s.ShakeChews, on => s.ShakeChews = on);
        Switch(Tr.S("reel_title"), Tr.S("reel_desc"), () => s.ReelTouch, on => s.ReelTouch = on);

        Section(Tr.S("sec_language"));
        var names = Tr.Languages.Select(l => l.Name).Prepend(Tr.S("language_system")).ToArray();
        Choice(Tr.S("language"), names, () => Math.Max(0, Array.FindIndex(Tr.Languages, l => l.Tag == s.Language) + 1), i =>
        {
            s.Language = i == 0 ? "" : Tr.Languages[i - 1].Tag;
            Tr.Set(s.Language);
            CoreFoundation.DispatchQueue.MainQueue.DispatchAsync(RebuildWindow);
        });

        Section("", "HODITMAN " + NSBundle.MainBundle.InfoDictionary["CFBundleShortVersionString"]);
    }
}

/// <summary>Темы: вкладки «Визуализатор» (серия кассет) и «Плеер» (цвет акцента).</summary>
public sealed class ThemesController : FormController
{
    private readonly UISegmentedControl _tabs = new(Tr.S("theme_visualizer"), Tr.S("theme_player")) { SelectedSegment = 0 };

    public ThemesController() : base(Tr.S("themes_title"))
    {
        NavigationItem.TitleView = _tabs;
        _tabs.ValueChanged += (_, _) => Rebuild();
    }

    protected override void Build()
    {
        if (_tabs.SelectedSegment == 0)
        {
            Section("", Tr.S("cassette_maker_desc"));
            Maker(CassetteMaker.Sony, "SONY", CassetteKind.Chf, CassetteKind.Ahf, CassetteKind.UcxS, CassetteKind.Metal);
            Maker(CassetteMaker.Basf, "BASF", CassetteKind.BasfSuper, CassetteKind.BasfChrome, CassetteKind.BasfReference, CassetteKind.BasfMetal);
            return;
        }
        Section(Tr.S("theme_accent"), Tr.S("theme_accent_desc"));
        Custom(() =>
        {
            var cell = Cell("");
            var row = Skin.Stack(UILayoutConstraintAxis.Horizontal, 10);
            row.Distribution = UIStackViewDistribution.EqualSpacing;
            foreach (var (key, rgb) in AccentTheme.All)
            {
                var dot = Skin.Icon(key == P.Settings.Accent ? "checkmark.circle.fill" : "circle.fill", 32, key, () =>
                {
                    P.Settings.Accent = key;
                    P.Apply();
                    RebuildWindow();
                });
                dot.TintColor = Skin.Rgb(rgb);
                row.AddArrangedSubview(dot);
            }
            Skin.Fill(row, cell.ContentView, 10);
            return cell;
        });
    }

    private void Maker(CassetteMaker maker, string name, params CassetteKind[] kinds) => Custom(() =>
    {
        bool on = P.Settings.CassetteMaker == maker;
        var cell = new UITableViewCell(UITableViewCellStyle.Default, null) { SelectionStyle = UITableViewCellSelectionStyle.None };
        var title = Skin.Label(17, on ? Skin.Accent : UIColor.White, UIFontWeight.Semibold);
        title.Text = (on ? "✓ " : "") + name;
        var column = Skin.Stack(UILayoutConstraintAxis.Vertical, 8, title);
        for (int i = 0; i < 4; i += 2)
        {
            var pair = Skin.Stack(UILayoutConstraintAxis.Horizontal, 8, Picture(kinds[i]), Picture(kinds[i + 1]));
            pair.Distribution = UIStackViewDistribution.FillEqually;
            column.AddArrangedSubview(pair);
        }
        Skin.Fill(column, cell.ContentView, 14);
        return cell;
    }, () => { P.Settings.CassetteMaker = maker; P.Apply(); Rebuild(); });

    /// <summary>Кассета лёжа, без чёрных полей.</summary>
    private static UIImageView Picture(CassetteKind kind)
    {
        var view = new UIImageView { ContentMode = UIViewContentMode.ScaleAspectFit, ClipsToBounds = true };
        view.Layer.CornerRadius = 5;
        if (UIImage.FromFile(Files.Asset("cassette/pictures/" + CassetteChoice.FileName(kind) + ".jpg"))?.CGImage?.WithImageInRect(new CGRect(0, 104, 720, 1148)) is { } body)
            view.Image = UIImage.FromImage(body, 1, UIImageOrientation.Right).GetImageByPreparingThumbnail(new CGSize(574, 360));
        view.HeightAnchor.ConstraintEqualTo(view.WidthAnchor, 720f / 1148).Active = true;
        return view;
    }
}

public sealed class SoundController : FormController
{
    public SoundController() : base(Tr.S("sound_title")) { }

    protected override void Build()
    {
        var s = P.Sound;
        Section("", Tr.S("direct_desc"));
        Switch("Direct", "", () => s.DirectSource, on => s.DirectSource = on);
        if (s.DirectSource) return;

        var presets = new[] { EqPreset.Bright, EqPreset.Excited, EqPreset.Mellow, EqPreset.Relaxed, EqPreset.Vocal, EqPreset.Custom1, EqPreset.Custom2 };
        Section(Tr.S("equalizer"));
        Switch(Tr.S("equalizer"), Tr.S("eq_hint"), () => s.EqualizerEnabled, on =>
        {
            s.EqualizerEnabled = on;
            if (on && s.EqPreset == EqPreset.Off) s.EqPreset = EqPreset.Bright;
        });
        if (s.EqualizerEnabled)
        {
            Choice("Preset", presets.Select(EqPresets.Name).ToArray(), () => Math.Max(0, Array.IndexOf(presets, s.EqPreset)), i => s.EqPreset = presets[i]);
            if (s.EqPreset is EqPreset.Custom1 or EqPreset.Custom2)
            {
                string[] bands = { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };
                for (int i = 0; i < 10; i++) { int band = i; Slide(bands[i], -20, 20, () => s.EqGains[band], v => s.EqGains[band] = v, " dB"); }
            }
        }
        Slide("Deep Bass", 0, 10, () => s.DeepBassLevel, v => s.DeepBassLevel = v, "");

        Section("HFX · AI", Tr.S("hfx_desc"));
        Switch("HFX", "", () => s.HfxEnabled, on => s.HfxEnabled = on);
        if (s.HfxEnabled) Slide(Tr.S("strength"), 0, 100, () => (int)Math.Round(s.HfxStrength * 100), v => s.HfxStrength = v / 100f);

        var rooms = new[] { RxtMode.Off, RxtMode.Studio, RxtMode.Club, RxtMode.Hall };
        Section(Tr.S("rxt_title"), Tr.S("rxt_desc"));
        Choice(Tr.S("rxt_title"), new[] { Tr.S("rxt_off"), Tr.S("rxt_studio"), Tr.S("rxt_club"), Tr.S("rxt_hall") }, () => Array.IndexOf(rooms, s.RxtMode), i => s.RxtMode = rooms[i]);

        Section(Tr.S("tape_title"), Tr.S("tape_desc"));
        Switch(Tr.S("tape_title"), "", () => s.TapeEnabled, on => s.TapeEnabled = on);
        if (s.TapeEnabled)
        {
            Slide(Tr.S("tape_wear"), 0, 100, () => s.TapeWear, v => s.TapeWear = v);
            Switch(Tr.S("tape_wow"), "", () => s.TapeWow, on => s.TapeWow = on);
            Switch(Tr.S("tape_hiss"), "", () => s.TapeHiss, on => s.TapeHiss = on);
            Switch(Tr.S("tape_dropouts"), "", () => s.TapeDropouts, on => s.TapeDropouts = on);
            Switch(Tr.S("tape_by_cassette"), Tr.S("cassette_maker_desc"), () => s.TapeByCassette, on => s.TapeByCassette = on);
            Switch(Tr.S("tape_romantik"), Tr.S("tape_romantik_hint"), () => s.TapeRomantik, on => s.TapeRomantik = on);
            Switch(Tr.S("tape_side_b"), Tr.S("tape_side_b_hint"), () => s.TapeSideB, on => s.TapeSideB = on);
        }

        // износ и дефекты трека, который играет
        var wear = P.Engine.Wear;
        var defects = new List<string>();
        if (wear.TornAt is { } torn) defects.Add(Tr.F("track_torn", Skin.Time(torn)));
        if (wear.ScarCount > 0) defects.Add(Tr.F("track_scars", wear.ScarCount));
        if (wear.SpliceCount > 0) defects.Add(Tr.F("track_splices", wear.SpliceCount));
        Section(Tr.S("track_wear"), string.Join(" · ", defects));
        Switch(Tr.S("track_wear"), Tr.F("track_wear_state", wear.Plays, (int)Math.Round(TapeEmulator.Worn(wear.Plays) * 100)), () => s.TrackWear, on => s.TrackWear = on);
        if (wear.TornAt is not null) Button(Tr.S("splice_tape"), () => { wear.Splice(); P.Apply(); Rebuild(); });
        if (s.TrackWear || defects.Count > 0) Button(Tr.S("track_wear_renew"), () => { wear.Renew(); P.Apply(); Rebuild(); });

        Section("Vinyl", Tr.S("vinyl_desc"));
        Switch("Vinyl", "", () => s.VinylEnabled, on => s.VinylEnabled = on);
        if (s.VinylEnabled)
        {
            Slide(Tr.S("amount"), 0, 100, () => s.VinylAmount, v => s.VinylAmount = v);
            Slide(Tr.S("vinyl_clicks"), 0, 100, () => s.VinylClicks, v => s.VinylClicks = v);
        }

        Section(Tr.S("tube_title"), Tr.S("tube_desc"));
        Switch(Tr.S("tube_title"), "", () => s.TubeEnabled, on => s.TubeEnabled = on);
        if (s.TubeEnabled) Slide(Tr.S("tube_heat"), 0, 100, () => s.TubeHeat, v => s.TubeHeat = v);

        Section("Normalizer", Tr.S("normalizer_desc"));
        Switch("Normalizer", "", () => s.NormalizerEnabled, on => s.NormalizerEnabled = on);
    }
}

public sealed class QueueController : FormController
{
    public QueueController() : base(Tr.S("queue_title")) { }

    protected override void Build()
    {
        Section();
        for (int i = 0; i < P.Queue.Count; i++)
        {
            int index = i;
            var track = P.Queue[i];
            Custom(() => Cell(track.FileTitle, track.Subtitle, index == P.Index ? Skin.Accent : null), () => { P.PlayList(P.Queue, index); Rebuild(); });
        }
    }
}
