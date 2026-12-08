using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Walkman.Core.Sound;
using Walkman.Player.Droid.Core;

using Path = Android.Graphics.Path;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// Общая «шторка» снизу: затемнение на весь экран и панель с округлёнными верхними углами.
/// </summary>
public abstract class Sheet
{
    protected readonly Activity Host;
    protected readonly PlayerHub Hub = PlayerHub.Instance;

    protected readonly LinearLayout Panel;

    public FrameLayout Root { get; }

    protected Sheet(Activity host, float heightPercent = 0.78f)
    {
        Host = host;

        var backdrop = new View(host);
        backdrop.SetBackgroundColor(new Color(unchecked((int)0xA6000000)));
        backdrop.Clickable = true;
        backdrop.Click += (_, _) => Hide();

        var bg = new GradientDrawable();
        bg.SetColor(unchecked((int)0xFF121212));
        bg.SetCornerRadii(new[] { (float)Skin.Dp(18), (float)Skin.Dp(18), (float)Skin.Dp(18), (float)Skin.Dp(18),
                                  0f, 0f, 0f, 0f });

        Panel = Skin.Column();
        Panel.Background = bg;
        Panel.ClipToOutline = true;

        Root = new FrameLayout(host);
        Root.AddView(backdrop, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                            ViewGroup.LayoutParams.MatchParent));
        var panelLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, GravityFlags.Bottom);
        panelLp.Height = (int)(host.Resources!.DisplayMetrics!.HeightPixels * heightPercent);
        Root.AddView(Panel, panelLp);
        Root.Visibility = ViewStates.Gone;
    }

    public bool Visible => Root.Visibility == ViewStates.Visible;

    public virtual void Show()
    {
        Root.Visibility = ViewStates.Visible;
        Root.BringToFront();
        Root.Alpha = 0f;
        Root.Animate()!.Alpha(1f).SetDuration(160).Start();
    }

    public virtual void Hide()
    {
        Root.Visibility = ViewStates.Gone;
    }

    // ── мелкие конструкторы строк ────────────────────────────────────────────
    protected LinearLayout Header(string title, Action? onClose = null)
    {
        var row = Skin.Row2();
        row.SetPadding(Skin.Dp(20), Skin.Dp(16), Skin.Dp(12), Skin.Dp(8));
        var tv = Skin.Label(title, 19, Skin.Text, Skin.Medium);
        row.AddView(tv, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var close = new GlyphButton(Host, Glyph.Close, 40, 16, Skin.Text2);
        close.Clicked += (_, _) => (onClose ?? Hide)();
        row.AddView(close, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        return row;
    }

    protected TextView CardTitle(string text) => Skin.Label(text, 16, Skin.Text, Skin.Medium);

    protected LinearLayout SwitchRow(string title, string? subtitle, bool value, Action<bool> changed)
    {
        var row = Skin.Row2();
        var text = Skin.Column();
        text.AddView(CardTitle(title));
        if (!string.IsNullOrEmpty(subtitle))
        {
            var hint = Skin.Label(subtitle, 11.5f, Skin.Text3);
            hint.SetPadding(0, Skin.Dp(3), 0, 0);
            text.AddView(hint);
        }
        row.AddView(text, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));

        var sw = new Switch(Host) { Checked = value };
        sw.ThumbTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(Skin.Accent));
        sw.TrackTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(unchecked((int)0x66C0A565)));
        sw.CheckedChange += (_, e) => changed(e.IsChecked);
        row.AddView(sw, Skin.Lp(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        return row;
    }

    private readonly List<(TextView Label, Func<string> Text)> _refreshers = new();

    /// <summary>Обновить все «значения» в шторке после внешнего изменения.</summary>
    protected void RefreshValues()
    {
        foreach (var (label, text) in _refreshers) label.Text = text();
    }

    protected LinearLayout SliderRow(string title, string valueText, int min, int max, int value,
                                     Func<int, string> format, Action<int> changed, bool enabled = true)
    {
        var column = Skin.Column();
        var head = Skin.Row2();
        head.AddView(CardTitle(title), Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var valueLabel = Skin.Label(valueText, 13, Skin.Accent, Skin.Medium);
        head.AddView(valueLabel);
        column.AddView(head);

        var bar = new SeekBar(Host) { Max = max - min, Progress = Math.Clamp(value - min, 0, max - min), Enabled = enabled };
        bar.ProgressTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(Skin.Accent));
        bar.ThumbTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(Skin.Accent));
        bar.ProgressBackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(unchecked((int)0x44FFFFFF)));
        bar.ProgressChanged += (_, e) =>
        {
            if (!e.FromUser) return;
            int v = e.Progress + min;
            valueLabel.Text = format(v);
            changed(v);
        };
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        lp.TopMargin = Skin.Dp(6);
        column.AddView(bar, lp);

        var scale = Skin.Row2();
        var left = Skin.Label(format(min), 11, Skin.Text3);
        var right = Skin.Label(format(max), 11, Skin.Text3);
        right.Gravity = GravityFlags.Right;
        scale.AddView(left, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        scale.AddView(right, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        column.AddView(scale);
        return column;
    }

    protected Button Picker(string text, Action click)
    {
        var button = Skin.Pill(text, click);
        button.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent,
                                                                ViewGroup.LayoutParams.WrapContent);
        return button;
    }

    protected void Choose(string title, IList<string> items, int selected, Action<int> picked)
    {
        var dialog = new AlertDialog.Builder(Host);
        dialog.SetTitle(title);
        var sequence = items.Select(i => (Java.Lang.ICharSequence)new Java.Lang.String(i)).ToArray();
        dialog.SetItems(sequence, (s, e) => picked(e.Which));
        var d = dialog.Create()!;
        d.Show();
        _ = selected;
    }

    protected TextView Hint(string text)
    {
        var tv = Skin.Label(text, 11.5f, Skin.Text3);
        tv.SetPadding(0, Skin.Dp(6), 0, 0);
        return tv;
    }
}

/// <summary>Очередь воспроизведения: «+ Файл», «+ Папка», «Очистить» и список треков.</summary>
public sealed class QueueSheet : Sheet
{
    private readonly LinearLayout _list;
    private readonly TextView _title;

    public event Action? AddFileRequested;
    public event Action? AddFolderRequested;

    public QueueSheet(Activity host) : base(host, 0.72f)
    {
        var head = Header("Очередь", Hide);
        _title = (TextView)head.GetChildAt(0);
        Panel.AddView(head);

        var actions = Skin.Row2();
        actions.SetPadding(Skin.Dp(20), 0, Skin.Dp(20), Skin.Dp(10));
        actions.AddView(Picker("+ Файл", () => AddFileRequested?.Invoke()));
        actions.AddView(Picker("+ Папка", () => AddFolderRequested?.Invoke()));
        actions.AddView(Picker("Очистить", () =>
        {
            Hub.Queue.Clear();
            Hub.StopPlayback();
            Refresh();
        }));
        Panel.AddView(actions);

        var scroll = new ScrollView(host) { VerticalScrollBarEnabled = false };
        _list = Skin.Column();
        scroll.AddView(_list, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                          ViewGroup.LayoutParams.WrapContent));
        Panel.AddView(scroll, Skin.LpMatch());
    }

    public override void Show()
    {
        Refresh();
        base.Show();
    }

    public void Refresh()
    {
        _title.Text = "Очередь · " + Hub.Queue.Count + " " + Skin.Tracks(Hub.Queue.Count);
        _list.RemoveAllViews();
        for (int i = 0; i < Hub.Queue.Count; i++)
        {
            var track = Hub.Queue[i];
            bool current = i == Hub.CurrentIndex;

            var row = Skin.Row2();
            row.SetPadding(Skin.Dp(20), Skin.Dp(8), Skin.Dp(20), Skin.Dp(8));
            row.Clickable = true;
            if (current) row.Background = Skin.Round(unchecked((int)0x14FFFFFF), 6);

            var text = Skin.Column();
            var title = Skin.Label(track.FileTitle, 14.5f, current ? Skin.Accent : Skin.Text);
            title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
            text.AddView(title);
            text.AddView(Skin.Label(track.Subtitle, 11.5f, Skin.Text3));
            row.AddView(text, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));

            if (current)
            {
                var bars = new GlyphButton(Host, Glyph.PlayBars, 24, 14, Skin.Accent);
                row.AddView(bars, Skin.Lp(Skin.Dp(24), Skin.Dp(32)));
            }

            int index = i;
            row.Click += (_, _) => _ = Hub.LoadIndexAsync(index, play: true);
            _list.AddView(row);
        }
        _list.AddView(Skin.Spacer(20));
    }
}

/// <summary>«Sound adjustment»: эквалайзер, Clear Bass, DSEE, Vinyl, DC Phase, VPT, ClearPhase, Normalizer.</summary>
public sealed class SoundSheet : Sheet
{
    private readonly LinearLayout _content;
    private readonly EqBoard _board;
    private readonly TextView _presetName;
    private readonly Action _vptRequested;

    public SoundSheet(Activity host, Action vptRequested) : base(host, 0.92f)
    {
        _vptRequested = vptRequested;
        Panel.AddView(Header("Sound adjustment", Hide));

        var scroll = new ScrollView(host) { VerticalScrollBarEnabled = false };
        _content = Skin.Column();
        _content.SetPadding(Skin.Dp(14), 0, Skin.Dp(14), Skin.Dp(24));
        scroll.AddView(_content, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                             ViewGroup.LayoutParams.WrapContent));
        Panel.AddView(scroll, Skin.LpMatch());

        // ── эквалайзер ────────────────────────────────────────────────────────
        var eq = Skin.Card();
        var eqHead = Skin.Row2();
        eqHead.AddView(CardTitle("Эквалайзер"), Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        _presetName = Skin.Label("", 13, Skin.Accent, Skin.Medium);
        _presetName.Clickable = true;
        _presetName.SetPadding(Skin.Dp(10), Skin.Dp(4), Skin.Dp(4), Skin.Dp(4));
        _presetName.Click += (_, _) => ChoosePreset();
        eqHead.AddView(_presetName);
        eq.AddView(eqHead);

        _board = new EqBoard(host);
        eq.AddView(_board, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(190)));
        _board.Changed += (band, db) =>
        {
            var gains = Hub.Sound.EqGains;
            gains[band] = db;
            Hub.Sound.EqGains = gains;
            Hub.Sound.EqualizerEnabled = true;
            Hub.Sound.EqPreset = EqPreset.Custom1;
            _presetName.Text = EqPresets.Name(EqPreset.Custom1);
            Hub.ApplySound();
        };
        eq.AddView(SwitchRow("Включён", null, Hub.Sound.EqualizerEnabled, on =>
        {
            Hub.Sound.EqualizerEnabled = on;
            Hub.ApplySound();
        }));
        eq.AddView(Hint("10 полос от 31 Гц до 16 кГц, шаг 1 дБ, ±20 дБ"));
        _content.AddView(eq);

        // ── Clear Bass ────────────────────────────────────────────────────────
        var bass = Skin.Card();
        bass.AddView(SwitchRow("Clear Bass", "Полка низких частот, ±10 дБ",
            Hub.Sound.ClearBassLevel != 0 || true, _ => { }));
        bass.AddView(SliderRow("Уровень", Db(Hub.Sound.ClearBassLevel), -10, 10, Hub.Sound.ClearBassLevel,
            v => Db(v), v => { Hub.Sound.ClearBassLevel = v; Hub.ApplySound(); }));
        _content.AddView(bass);

        // ── DSEE ──────────────────────────────────────────────────────────────
        var dsee = Skin.Card();
        dsee.AddView(SwitchRow("DSEE Ultimate · AI", "Восстанавливает верха сжатых файлов (сеть из прошивки)",
            Hub.Sound.DseeEnabled, on => { Hub.Sound.DseeEnabled = on; Hub.ApplySound(); }));
        dsee.AddView(SliderRow("Сила", Db((int)Math.Round(Hub.Sound.DseeLevelDb)), -12, 12,
            (int)Math.Round(Hub.Sound.DseeLevelDb),
            v => Db(v), v => { Hub.Sound.DseeLevelDb = v; Hub.ApplySound(); }));
        dsee.AddView(Hint(string.IsNullOrEmpty(Hub.DseeDescription)
            ? "8 моделей stdres + 1 highres, 12 свёрток"
            : Hub.DseeDescription));
        _content.AddView(dsee);

        // ── Vinyl ─────────────────────────────────────────────────────────────
        var vinyl = Skin.Card();
        vinyl.AddView(SwitchRow("Vinyl Processor", "Тёплый звук проигрывателя: резонанс тонарма, шум поверхности",
            Hub.Sound.VinylEnabled, on => { Hub.Sound.VinylEnabled = on; Hub.ApplySound(); }));
        var vinylType = Skin.Label(VinylName(Hub.Sound.VinylType), 13, Skin.Accent, Skin.Medium);
        vinylType.Clickable = true;
        vinylType.SetPadding(0, Skin.Dp(6), 0, Skin.Dp(6));
        vinylType.Click += (_, _) => ChooseVinyl(vinylType);
        vinyl.AddView(vinylType);
        vinyl.AddView(SliderRow("Выраженность", Hub.Sound.VinylAmount + " %", 0, 100, Hub.Sound.VinylAmount,
            v => v + " %", v => { Hub.Sound.VinylAmount = v; Hub.ApplySound(); }));
        _content.AddView(vinyl);

        // ── DC Phase ──────────────────────────────────────────────────────────
        var phase = Skin.Card();
        phase.AddView(SwitchRow("DC Phase Linearizer", "Фазовая коррекция низких частот, 9 типов",
            Hub.Sound.DcPhaseEnabled, on => { Hub.Sound.DcPhaseEnabled = on; Hub.ApplySound(); }));
        var phaseType = Skin.Label(PhaseName(Hub.Sound.DcPhaseType), 13, Skin.Accent, Skin.Medium);
        phaseType.Clickable = true;
        phaseType.SetPadding(0, Skin.Dp(6), 0, Skin.Dp(6));
        phaseType.Click += (_, _) => ChoosePhase(phaseType);
        phase.AddView(phaseType);
        _content.AddView(phase);

        // ── VPT ───────────────────────────────────────────────────────────────
        var vpt = Skin.Card();
        var vptRow = Skin.Row2();
        vptRow.Clickable = true;
        vptRow.AddView(CardTitle("Окружение (VPT)"), Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var vptValue = Skin.Label(VptName(Hub.Sound.VptMode), 13, Skin.Accent, Skin.Medium);
        vptRow.AddView(vptValue);
        vptRow.Click += (_, _) => _vptRequested();
        vpt.AddView(vptRow);
        vpt.AddView(Hint("Студия / Клуб / Концертный зал — виртуальные колонки для наушников"));
        _content.AddView(vpt);

        // ── ClearPhase ────────────────────────────────────────────────────────
        var clear = Skin.Card();
        clear.AddView(SwitchRow("ClearPhase", "Коррекция под комплектные наушники",
            Hub.Sound.ClearPhaseEnabled, on => { Hub.Sound.ClearPhaseEnabled = on; Hub.ApplySound(); }));
        var hp = Skin.Label(HeadphoneName(Hub.Sound.Headphones), 13, Skin.Accent, Skin.Medium);
        hp.Clickable = true;
        hp.SetPadding(0, Skin.Dp(6), 0, Skin.Dp(6));
        hp.Click += (_, _) =>
        {
            Choose("Наушники", new[] { "Другие", "IER-NW500N", "IER-NW510N" },
                (int)Hub.Sound.Headphones, i =>
                {
                    Hub.Sound.Headphones = (HeadphoneType)i;
                    hp.Text = HeadphoneName(Hub.Sound.Headphones);
                    Hub.ApplySound();
                });
        };
        clear.AddView(hp);
        clear.AddView(Hint("Коэффициенты прошивки .lps: сетка 100 Гц, 1 кГц, 10 кГц"));
        _content.AddView(clear);

        // ── Normalizer ────────────────────────────────────────────────────────
        var norm = Skin.Card();
        norm.AddView(SwitchRow("Dynamic Normalizer", "Выравнивает громкость между треками",
            Hub.Sound.NormalizerEnabled, on => { Hub.Sound.NormalizerEnabled = on; Hub.ApplySound(); }));
        _content.AddView(norm);

        // ── Direct Source ─────────────────────────────────────────────────────
        var direct = Skin.Card();
        direct.AddView(SwitchRow("Direct Source", "Звук без обработки: все эффекты выключены",
            Hub.Sound.DirectSource, on => { Hub.Sound.DirectSource = on; Hub.ApplySound(); }));
        _content.AddView(direct);
    }

    public override void Show()
    {
        _presetName.Text = EqPresets.Name(Hub.Sound.EqPreset);
        _board.Gains = Hub.Sound.EqGains;
        base.Show();
    }

    private void ChoosePreset()
    {
        var presets = Enum.GetValues<EqPreset>();
        Choose("Эквалайзер", presets.Select(p => EqPresets.Name(p)).ToArray(), (int)Hub.Sound.EqPreset, i =>
        {
            var preset = presets[i];
            Hub.Sound.EqPreset = preset;
            var curve = EqPresets.Curve(preset);
            if (curve is not null)
            {
                Hub.Sound.EqGains = curve;
                _board.Gains = curve;
            }
            Hub.Sound.EqualizerEnabled = preset != EqPreset.Off && Hub.Sound.EqualizerEnabled;
            _presetName.Text = EqPresets.Name(preset);
            Hub.ApplySound();
        });
    }

    private void ChooseVinyl(TextView label)
    {
        var values = Enum.GetValues<VinylType>();
        Choose("Vinyl Processor", values.Select(VinylName).ToArray(), (int)Hub.Sound.VinylType - 1, i =>
        {
            Hub.Sound.VinylType = values[i];
            label.Text = VinylName(values[i]);
            Hub.ApplySound();
        });
    }

    private void ChoosePhase(TextView label)
    {
        var values = Enum.GetValues<DcPhaseType>();
        Choose("DC Phase Linearizer", values.Select(PhaseName).ToArray(), (int)Hub.Sound.DcPhaseType, i =>
        {
            Hub.Sound.DcPhaseType = values[i];
            label.Text = PhaseName(values[i]);
            Hub.ApplySound();
        });
    }

    private static string Db(int value) => value > 0 ? "+" + value + " дБ" : value + " дБ";

    public static string VinylName(VinylType type) => type switch
    {
        VinylType.ArmResonance => "Arm resonance",
        VinylType.Turntable => "Turntable",
        VinylType.SurfaceNoise => "Surface noise",
        _ => "Standard"
    };

    public static string PhaseName(DcPhaseType type) => "Type " + type.ToString().Replace("Type", "");

    public static string HeadphoneName(HeadphoneType type) => type switch
    {
        HeadphoneType.IerNw500n => "IER-NW500N",
        HeadphoneType.IerNw510n => "IER-NW510N",
        _ => "Другие"
    };

    public static string VptName(VptMode mode) => mode switch
    {
        VptMode.Studio => "Студия",
        VptMode.Club => "Клуб",
        VptMode.Hall => "Концертный зал",
        _ => "Выключено"
    };
}

/// <summary>Экран «Окружение (VPT)»: 4 страницы со сценой и кнопками «Отмена / Применить».</summary>
public sealed class SpatialSheet : Sheet
{
    private static readonly VptMode[] Modes = { VptMode.Off, VptMode.Studio, VptMode.Club, VptMode.Hall };
    private static readonly string[] Descriptions =
    {
        "Исходный звук без добавленного пространства.",
        "Звучание студии звукозаписи.",
        "Звучание клуба.",
        "Звучание концертного зала."
    };

    private readonly VptSceneView _scene;
    private readonly TextView _name;
    private readonly TextView _description;
    private readonly TextView _counter;
    private int _index;

    public SpatialSheet(Activity host) : base(host, 0.86f)
    {
        Panel.AddView(Header("Окружение (VPT)", Hide));

        _scene = new VptSceneView(host);
        var sceneLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f);
        sceneLp.LeftMargin = Skin.Dp(20);
        sceneLp.RightMargin = Skin.Dp(20);
        Panel.AddView(_scene, sceneLp);

        _name = Skin.Label("", 18, Skin.Text, Skin.Medium);
        _name.Gravity = GravityFlags.Center;
        _name.SetPadding(0, Skin.Dp(12), 0, Skin.Dp(4));
        Panel.AddView(_name);

        _description = Skin.Label("", 12.5f, Skin.Text2);
        _description.Gravity = GravityFlags.Center;
        _description.SetPadding(Skin.Dp(30), 0, Skin.Dp(30), Skin.Dp(10));
        Panel.AddView(_description);

        var nav = Skin.Row2();
        nav.SetGravity(GravityFlags.Center);
        var left = new GlyphButton(host, Glyph.Back, 44, 16, Skin.Text2);
        left.Clicked += (_, _) => Step(-1);
        var right = new GlyphButton(host, Glyph.ChevronRight, 44, 16, Skin.Text2);
        right.Clicked += (_, _) => Step(1);
        _counter = Skin.Label("1 / 4", 14, Skin.Accent, Skin.Medium);
        _counter.SetPadding(Skin.Dp(24), 0, Skin.Dp(24), 0);
        nav.AddView(left, Skin.Lp(Skin.Dp(44), Skin.Dp(44)));
        nav.AddView(_counter);
        nav.AddView(right, Skin.Lp(Skin.Dp(44), Skin.Dp(44)));
        Panel.AddView(nav);

        var hint = Skin.Label("Листайте — звук меняется сразу · «Применить» сохраняет", 11.5f, Skin.Text3);
        hint.Gravity = GravityFlags.Center;
        hint.SetPadding(0, Skin.Dp(8), 0, Skin.Dp(14));
        Panel.AddView(hint);

        var buttons = Skin.Row2();
        var cancel = new Button(host) { Text = "Отмена" };
        Style(cancel, transparent: true);
        cancel.Click += (_, _) =>
        {
            Hub.Sound.VptMode = Modes[_saved];
            Hub.ApplySound();
            Hide();
        };
        var apply = new Button(host) { Text = "Применить" };
        Style(apply, transparent: false);
        apply.Click += (_, _) => Hide();
        cancel.SetTextColor(new Color(Skin.Text));
        apply.SetTextColor(new Color(Skin.Text));
        var lpLeft = new LinearLayout.LayoutParams(0, Skin.Dp(52), 1f);
        var lpRight = new LinearLayout.LayoutParams(0, Skin.Dp(52), 1f);
        buttons.AddView(cancel, lpLeft);
        buttons.AddView(apply, lpRight);
        Panel.AddView(buttons, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(52)));
    }

    private int _saved;

    private void Style(Button button, bool transparent)
    {
        button.SetAllCaps(false);
        button.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
        button.SetIncludeFontPadding(false);
        button.StateListAnimator = null;
        button.Background = transparent
            ? (Drawable)Skin.Round(unchecked((int)0xFF1A1A1A), 0)
            : Skin.Round(unchecked((int)0xFF20201C), 0);
    }

    public override void Show()
    {
        _saved = Math.Max(0, Array.IndexOf(Modes, Hub.Sound.VptMode));
        _index = _saved;
        Update();
        base.Show();
    }

    private void Step(int delta)
    {
        _index = Math.Clamp(_index + delta, 0, Modes.Length - 1);
        Hub.Sound.VptMode = Modes[_index];
        Hub.ApplySound();
        Update();
    }

    private void Update()
    {
        _name.Text = SoundSheet.VptName(Modes[_index]);
        _description.Text = Descriptions[_index];
        _counter.Text = (_index + 1) + " / " + Modes.Length;
        _scene.Mode = Modes[_index];
        _scene.Invalidate();
    }
}

/// <summary>Сцена окружения: две колонки и «комната» — рисуется кодом, как VptScene на Windows.</summary>
public sealed class VptSceneView : View
{
    private readonly Paint _room = Skin.Fill(unchecked((int)0xFF101010));
    private readonly Paint _edge = Skin.Stroke(unchecked((int)0x33FFFFFF), 1f);
    private readonly Paint _speaker = Skin.Fill(unchecked((int)0xFFBFC3C7));
    private readonly Paint _speakerShade = Skin.Fill(unchecked((int)0xFF8D9296));
    private readonly Paint _driver = Skin.Fill(unchecked((int)0xFF3A3D40));
    private readonly Paint _sound = Skin.Stroke(Skin.AccentDim, 2f);
    private readonly Paint _glow = Skin.Stroke(unchecked((int)0x33C0A565), 6f);

    public VptSceneView(Context context) : base(context) { }

    public VptMode Mode { get; set; } = VptMode.Off;

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float w = Width, h = Height;
        float pad = Skin.Dp(20);
        var room = new RectF(pad, pad, w - pad, h - pad);
        canvas.DrawRoundRect(room, Skin.Dp(10), Skin.Dp(10), _room);
        canvas.DrawRoundRect(room, Skin.Dp(10), Skin.Dp(10), _edge);

        float bw = Skin.Dp(26), bh = Skin.Dp(74);
        float margin = Skin.Dp(54);
        float leftX = room.Left + margin, rightX = room.Right - margin;
        float bottom = room.CenterY() + bh / 2;

        DrawSpeaker(canvas, leftX, bottom, bw, bh, mirror: false);
        DrawSpeaker(canvas, rightX, bottom, bw, bh, mirror: true);

        if (Mode == VptMode.Off)
        {
            canvas.DrawLine(room.CenterX(), room.Top + Skin.Dp(20), room.CenterX(), room.Bottom - Skin.Dp(20), _edge);
            return;
        }

        float cx = room.CenterX(), cy = room.CenterY();
        float spread = Mode switch
        {
            VptMode.Studio => Skin.Dp(46),
            VptMode.Club => Skin.Dp(72),
            _ => Skin.Dp(104)
        };
        for (int i = -1; i <= 1; i += 2)
        {
            var path = new Path();
            path.MoveTo(cx + i * spread * 0.15f, cy);
            path.QuadTo(cx + i * spread * 0.6f, cy - spread * 0.55f,
                        leftX + (rightX - leftX) * (i > 0 ? 1f : 0f) - i * Skin.Dp(18), bottom - bh * 0.55f);
            canvas.DrawPath(path, _glow);
            canvas.DrawPath(path, _sound);
            path.Dispose();
        }
    }

    private void DrawSpeaker(Canvas canvas, float x, float bottom, float bw, float bh, bool mirror)
    {
        var body = new RectF(x - bw / 2, bottom - bh, x + bw / 2, bottom);
        canvas.DrawRect(body, _speaker);
        canvas.DrawRect(new RectF(body.Left, body.Top, body.Left + bw * 0.32f, body.Bottom), _speakerShade);
        float r = bw * 0.16f;
        for (int i = 0; i < 3; i++)
        {
            float cy = body.Top + bh * (0.22f + i * 0.26f);
            canvas.DrawCircle(x + (mirror ? -bw * 0.1f : bw * 0.1f), cy, r, _driver);
        }
    }
}
