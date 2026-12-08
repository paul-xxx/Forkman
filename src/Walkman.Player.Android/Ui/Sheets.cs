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
    protected readonly FrameLayout Panel;
    protected readonly LinearLayout Body;

    public FrameLayout Root { get; }

    protected Sheet(Activity host, float heightPercent = 0.78f, bool gradientBackground = false)
    {
        Host = host;

        var backdrop = new View(host);
        backdrop.SetBackgroundColor(new Color(unchecked((int)0xA6000000)));
        backdrop.Clickable = true;
        backdrop.Click += (_, _) => Hide();

        var bg = new GradientDrawable();
        if (gradientBackground)
        {
            bg.SetGradientType(GradientType.LinearGradient);
            bg.SetColors(new[] { unchecked((int)0xFF1E1E1E), unchecked((int)0xFF0B0B0B), unchecked((int)0xFF000000) });
            bg.SetOrientation(GradientDrawable.Orientation.TopBottom);
        }
        else bg.SetColor(unchecked((int)0xFF121212));
        bg.SetCornerRadii(new[] { (float)Skin.Dp(18), (float)Skin.Dp(18), (float)Skin.Dp(18), (float)Skin.Dp(18),
                                  0f, 0f, 0f, 0f });

        Panel = new FrameLayout(host);
        Panel.Background = bg;
        Panel.ClipToOutline = true;

        Body = Skin.Column();
        var bodyLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                  ViewGroup.LayoutParams.MatchParent);
        bodyLp.TopMargin = Skin.Dp(56);
        Panel.AddView(Body, bodyLp);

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
        int height = Panel.Height > 0 ? Panel.Height : Skin.Dp(600);
        Panel.TranslationY = height * 0.12f;
        Panel.Animate()!.Cancel();
        Root.Animate()!.Alpha(1f).SetDuration(180).Start();
        Panel.Animate()!.TranslationY(0f).SetDuration(260).Start();
    }

    public virtual void Hide()
    {
        Panel.Animate()!.Cancel();
        Panel.Animate()!.TranslationY(Skin.Dp(40)).SetDuration(150)
            .WithEndAction(new Java.Lang.Runnable(() =>
            {
                Root.Visibility = ViewStates.Gone;
                Panel.TranslationY = 0f;
                Root.Alpha = 1f;
            }))!.Start();
    }

    // ── шапка 56 dp, как в Windows-окнах ─────────────────────────────────────
    protected LinearLayout Header(string title, bool redClose = false)
    {
        var row = Skin.Row2();
        row.SetPadding(Skin.Dp(20), 0, Skin.Dp(12), 0);
        var tv = Skin.Label(title, 20, Skin.Text, Skin.Medium);
        row.AddView(tv, Skin.Lp(0, Skin.Dp(56), 1f));

        var close = new FrameLayout(Host);
        close.Background = Skin.Circle(redClose ? unchecked((int)0xD9C42B1C) : unchecked((int)0x1FFFFFFF));
        close.Clickable = true;
        var glyph = new GlyphButton(Host, Glyph.Close, 24, 14, unchecked((int)0xE6FFFFFF));
        glyph.Clicked += (_, _) => Hide();
        close.AddView(glyph, new FrameLayout.LayoutParams(Skin.Dp(24), Skin.Dp(24), GravityFlags.Center));
        row.AddView(close, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        row.LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(56),
                                                            GravityFlags.Top);
        Panel.AddView(row);
        return row;
    }

    // ── карточка и текст карточки (Card / CardTitle / CardText) ──────────────
    protected static LinearLayout Card() => Skin.Card();

    protected static TextView CardTitle(string text) => Skin.Label(text, 16, Skin.Text, Skin.Medium);

    protected static TextView CardText(string text, float size = 12f, int color = unchecked((int)0x80FFFFFF))
        => Skin.Label(text, size, color);

    protected LinearLayout TitleRow(string title, string? subtitle, View? right)
    {
        var row = Skin.Row2();
        var text = Skin.Column();
        text.AddView(CardTitle(title));
        if (!string.IsNullOrEmpty(subtitle))
        {
            var hint = CardText(subtitle);
            hint.SetPadding(0, Skin.Dp(3), Skin.Dp(60), 0);
            text.AddView(hint);
        }
        row.AddView(text, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        if (right is not null) row.AddView(right, Skin.Lp(ViewGroup.LayoutParams.WrapContent,
                                                          ViewGroup.LayoutParams.WrapContent));
        return row;
    }

    protected ToggleSwitch Switch(bool value, Action<bool> changed)
    {
        var sw = new ToggleSwitch(Host) { Checked = value };
        sw.Toggled += on => changed(on);
        return sw;
    }

    /// <summary>Строка «заголовок + золотое значение» (например «Сила … 0 дБ»).</summary>
    protected LinearLayout ValueRow(string title, string value, out TextView valueLabel)
    {
        var row = Skin.Row2();
        row.AddView(Skin.Label(title, 13, unchecked((int)0xCCFFFFFF)), Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        valueLabel = Skin.Label(value, 13, Skin.Accent, Skin.Medium);
        row.AddView(valueLabel);
        return row;
    }

    protected void Choose(string title, IList<string> items, Action<int> picked)
    {
        var builder = new AlertDialog.Builder(Host);
        builder.SetTitle(title);
        var sequence = items.Select(i => (Java.Lang.ICharSequence)new Java.Lang.String(i)).ToArray();
        builder.SetItems(sequence, (_, e) => picked(e.Which));
        builder.Show();
    }

    protected static string Db(float value)
    {
        int v = (int)Math.Round(value);
        return v > 0 ? "+" + v + " дБ" : v + " дБ";
    }
}

/// <summary>Очередь воспроизведения: «+ Файл», «+ Папка», «Очистить» и список треков.</summary>
public sealed class QueueSheet : Sheet
{
    private readonly ListView _list;
    private readonly TextView _title;

    public event Action? AddFileRequested;
    public event Action? AddFolderRequested;

    public QueueSheet(Activity host) : base(host, 0.72f)
    {
        var head = Header("Очередь");
        _title = (TextView)head.GetChildAt(0);

        var actions = Skin.Row2();
        actions.SetPadding(Skin.Dp(20), 0, Skin.Dp(20), Skin.Dp(10));
        actions.AddView(Skin.Pill("+ Файл", () => AddFileRequested?.Invoke()));
        actions.AddView(Skin.Pill("+ Папка", () => AddFolderRequested?.Invoke()));
        actions.AddView(Skin.Pill("Очистить", () =>
        {
            Hub.Queue.Clear();
            Hub.StopPlayback();
            Refresh();
        }));
        Body.AddView(actions, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                           ViewGroup.LayoutParams.WrapContent));

        _list = new ListView(host)
        {
            Divider = null,
            DividerHeight = 0,
            CacheColorHint = Color.Transparent,
            VerticalScrollBarEnabled = false,
            ItemsCanFocus = false
        };
        _list.SetBackgroundColor(Color.Transparent);
        _list.ItemClick += (_, e) => _ = Hub.LoadIndexAsync(e.Position, play: true);
        _list.LayoutParameters = Skin.Lp(ViewGroup.LayoutParams.MatchParent, 0, 1f);
        Body.AddView(_list);
    }

    public override void Show()
    {
        Refresh();
        base.Show();
    }

    public void Refresh()
    {
        _title.Text = "Очередь · " + Hub.Queue.Count + " " + Skin.Tracks(Hub.Queue.Count);
        var adapter = new QueueAdapter(this);
        _list.Adapter = adapter;
        _list.SetSelection(Math.Max(0, Hub.CurrentIndex - 1));
        Files.Log($"queue: items={Hub.Queue.Count}, adapter={adapter.Count}, panel={Panel.Height}");
        _list.Post(() => Files.Log($"queue layout: list={_list.Height}x{_list.Width}, " +
                                   $"children={_list.ChildCount}, vis={_list.Visibility}, adapterCount={_list.Adapter?.Count ?? -1}"));
    }

    /// <summary>Строка очереди: обложка 40, название 14, «исполнитель · вид» 11.5; играющий — золотом.</summary>
    private sealed class QueueAdapter : BaseAdapter
    {
        private readonly QueueSheet _sheet;

        public QueueAdapter(QueueSheet sheet) { _sheet = sheet; }

        public override int Count => _sheet.Hub.Queue.Count;

        public override Java.Lang.Object? GetItem(int position) => null;

        public override long GetItemId(int position) => position;

        public override View? GetView(int position, View? convertView, ViewGroup? parent)
        {
            if (position < 0 || position >= Count) return null;
            var track = _sheet.Hub.Queue[position];
            bool current = position == _sheet.Hub.CurrentIndex;

            var row = Skin.Row2();
            row.SetPadding(Skin.Dp(20), Skin.Dp(8), Skin.Dp(18), Skin.Dp(8));
            if (current) row.Background = Skin.Round(unchecked((int)0x14FFFFFF), 10);

            var cover = new ImageView(_sheet.Host);
            cover.SetScaleType(ImageView.ScaleType.CenterCrop);
            var bmp = LibraryScreen.LoadBitmap(track.Cover);
            cover.SetImageBitmap(bmp ?? Assets.Bitmap("ui/no_track.png"));
            cover.ClipToOutline = true;
            cover.OutlineProvider = new CoverOutline();
            var coverLp = Skin.Lp(Skin.Dp(40), Skin.Dp(40));
            coverLp.RightMargin = Skin.Dp(14);
            row.AddView(cover, coverLp);

            var text = Skin.Column();
            var title = Skin.Label(track.FileTitle, 14, current ? Skin.Accent : Skin.Text, Skin.Regular);
            title.SetSingleLine(true);
            title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
            var sub = Skin.Label(track.Subtitle, 11.5f, unchecked((int)0x80FFFFFF));
            sub.SetSingleLine(true);
            sub.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
            text.AddView(title);
            text.AddView(sub);
            row.AddView(text, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));

            if (current)
            {
                var bars = new GlyphButton(_sheet.Host, Glyph.PlayBars, 20, 14, Skin.Accent);
                row.AddView(bars, Skin.Lp(Skin.Dp(20), Skin.Dp(32)));
            }

            row.LayoutParameters = new AbsListView.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(56));
            return row;
        }
    }

    private sealed class CoverOutline : ViewOutlineProvider
    {
        public override void GetOutline(View? view, Outline? outline)
        {
            if (view is null || outline is null) return;
            outline.SetRoundRect(0, 0, view.Width, view.Height, Skin.Dp(5));
            outline.Alpha = 1f;
        }
    }
}

/// <summary>
/// «Sound adjustment» — повторяет SoundWindow.xaml: карточки Card, заголовки 16 sp,
/// текст 12 sp, свитчи 42×24, слайдеры-линии 28 dp, выпадающие списки 36 dp.
/// </summary>
public sealed class SoundSheet : Sheet
{
    private readonly LinearLayout _content;
    private readonly EqBoard _board;
    private readonly PickerButton _preset;
    private readonly Action _vptRequested;

    public SoundSheet(Activity host, Action vptRequested) : base(host, 0.94f, gradientBackground: true)
    {
        _vptRequested = vptRequested;
        Header("Sound adjustment", redClose: true);

        var scroll = new ScrollView(host) { VerticalScrollBarEnabled = false };
        _content = Skin.Column();
        _content.SetPadding(Skin.Dp(16), Skin.Dp(4), Skin.Dp(16), Skin.Dp(8));
        scroll.AddView(_content, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                             ViewGroup.LayoutParams.WrapContent));
        scroll.LayoutParameters = Skin.Lp(ViewGroup.LayoutParams.MatchParent, 0, 1f);
        Body.AddView(scroll);

        // ── эквалайзер ────────────────────────────────────────────────────────
        var eq = Card();
        var eqHead = Skin.Row2();
        eqHead.AddView(CardTitle("Эквалайзер"), Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        _preset = new PickerButton(host, EqPresets.Name(Hub.Sound.EqPreset));
        _preset.Picked += ChoosePreset;
        eqHead.AddView(_preset, Skin.Lp(Skin.Dp(170), Skin.Dp(36)));
        eq.AddView(eqHead);

        var eqInner = Skin.Column();
        eqInner.Background = Skin.Round(unchecked((int)0x0FFFFFFF), 10);
        eqInner.SetPadding(Skin.Dp(10), Skin.Dp(10), Skin.Dp(10), Skin.Dp(6));
        _board = new EqBoard(host);
        eqInner.AddView(_board, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(140)));
        _board.Changed += (band, db) =>
        {
            var gains = Hub.Sound.EqGains;
            gains[band] = db;
            Hub.Sound.EqGains = gains;
            Hub.Sound.EqualizerEnabled = true;
            Hub.Sound.EqPreset = EqPreset.Custom1;
            _preset.Text = EqPresets.Name(EqPreset.Custom1);
            Hub.ApplySound();
        };
        var eqLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        eqLp.TopMargin = Skin.Dp(14);
        eq.AddView(eqInner, eqLp);

        var eqHint = CardText("10 полос от 31 Гц до 16 кГц, шаг 1 дБ, ±20 дБ");
        eqHint.SetPadding(Skin.Dp(2), Skin.Dp(8), 0, 0);
        eq.AddView(eqHint);
        _content.AddView(eq);

        // ── Clear Bass ────────────────────────────────────────────────────────
        var bass = Card();
        var bassHead = Skin.Row2();
        bassHead.AddView(CardTitle("Clear Bass"), Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var bassValue = Skin.Label(Db(Hub.Sound.ClearBassLevel), 14, Skin.Accent);
        bassHead.AddView(bassValue);
        bass.AddView(bassHead);

        var bassSlider = new LineSlider(host, -10, 10) { Value = Hub.Sound.ClearBassLevel };
        bassSlider.ValueChanged += v =>
        {
            Hub.Sound.ClearBassLevel = v;
            bassValue.Text = Db(v);
            Hub.ApplySound();
        };
        var bassLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        bassLp.TopMargin = Skin.Dp(8);
        bass.AddView(bassSlider, bassLp);

        var bassScale = Skin.Row2();
        bassScale.AddView(CardText("−10"), Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var plus10 = CardText("+10");
        plus10.Gravity = GravityFlags.Right;
        bassScale.AddView(plus10, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        bass.AddView(bassScale);
        _content.AddView(bass);

        // ── DSEE Ultimate · AI ────────────────────────────────────────────────
        var dsee = Card();
        var dseeSwitch = Switch(Hub.Sound.DseeEnabled, on => { Hub.Sound.DseeEnabled = on; Hub.ApplySound(); });
        dsee.AddView(TitleRow("DSEE Ultimate · AI", "Восстанавливает верха сжатых файлов (сеть из прошивки)", dseeSwitch));

        var dseeBody = Skin.Column();
        var dseeStrength = ValueRow("Сила", Db(Hub.Sound.DseeLevelDb), out var dseeValue);
        var strengthLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        strengthLp.TopMargin = Skin.Dp(12);
        dseeBody.AddView(dseeStrength, strengthLp);
        var dseeSlider = new LineSlider(host, -12, 12) { Value = (int)Math.Round(Hub.Sound.DseeLevelDb) };
        dseeSlider.ValueChanged += v =>
        {
            Hub.Sound.DseeLevelDb = v;
            dseeValue.Text = Db(v);
            Hub.ApplySound();
        };
        var dseeSliderLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        dseeSliderLp.TopMargin = Skin.Dp(4);
        dseeBody.AddView(dseeSlider, dseeSliderLp);
        dseeBody.AddView(CardText(string.IsNullOrEmpty(Hub.DseeDescription)
            ? "8 моделей stdres + 1 highres, 12 свёрток, 24 полосы"
            : Hub.DseeDescription, 11f, unchecked((int)0x61FFFFFF)));
        dsee.AddView(dseeBody);
        Apply(dseeBody, Hub.Sound.DseeEnabled);
        dseeSwitch.Toggled += on => Apply(dseeBody, on);
        _content.AddView(dsee);

        // ── Vinyl Processor ───────────────────────────────────────────────────
        var vinyl = Card();
        var vinylSwitch = Switch(Hub.Sound.VinylEnabled, on => { Hub.Sound.VinylEnabled = on; Hub.ApplySound(); });
        vinyl.AddView(TitleRow("Vinyl Processor", "Тёплый звук проигрывателя: резонанс тонарма, шум поверхности", vinylSwitch));

        var vinylBody = Skin.Column();
        var vinylPicker = new PickerButton(host, VinylName(Hub.Sound.VinylType));
        vinylPicker.Picked += () =>
        {
            var values = Enum.GetValues<VinylType>();
            Choose("Vinyl Processor", values.Select(VinylName).ToArray(), i =>
            {
                Hub.Sound.VinylType = values[i];
                vinylPicker.Text = VinylName(values[i]);
                Hub.ApplySound();
            });
        };
        var vinylPickerLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(36));
        vinylPickerLp.TopMargin = Skin.Dp(12);
        vinylBody.AddView(vinylPicker, vinylPickerLp);

        var vinylAmount = ValueRow("Выраженность", Hub.Sound.VinylAmount + " %", out var vinylValue);
        var vinylAmountLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        vinylAmountLp.TopMargin = Skin.Dp(12);
        vinylBody.AddView(vinylAmount, vinylAmountLp);
        var vinylSlider = new LineSlider(host, 0, 100) { Value = Hub.Sound.VinylAmount };
        vinylSlider.ValueChanged += v =>
        {
            Hub.Sound.VinylAmount = v;
            vinylValue.Text = v + " %";
            Hub.ApplySound();
        };
        var vinylSliderLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        vinylSliderLp.TopMargin = Skin.Dp(4);
        vinylBody.AddView(vinylSlider, vinylSliderLp);
        vinylBody.AddView(CardText("0 % — строго как в прошивке (очень тонко). Больше — ярче верха, сильнее окраска, шум и щелчки",
            11f, unchecked((int)0x61FFFFFF)));
        vinyl.AddView(vinylBody);
        Apply(vinylBody, Hub.Sound.VinylEnabled);
        vinylSwitch.Toggled += on => Apply(vinylBody, on);
        _content.AddView(vinyl);

        // ── DC Phase Linearizer ───────────────────────────────────────────────
        var phase = Card();
        var phaseSwitch = Switch(Hub.Sound.DcPhaseEnabled, on => { Hub.Sound.DcPhaseEnabled = on; Hub.ApplySound(); });
        phase.AddView(TitleRow("DC Phase Linearizer", "Фазовая коррекция низких частот, 9 типов", phaseSwitch));
        var phaseBody = Skin.Column();
        var phasePicker = new PickerButton(host, PhaseName(Hub.Sound.DcPhaseType));
        phasePicker.Picked += () =>
        {
            var values = Enum.GetValues<DcPhaseType>();
            Choose("DC Phase Linearizer", values.Select(PhaseName).ToArray(), i =>
            {
                Hub.Sound.DcPhaseType = values[i];
                phasePicker.Text = PhaseName(values[i]);
                Hub.ApplySound();
            });
        };
        var phasePickerLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(36));
        phasePickerLp.TopMargin = Skin.Dp(12);
        phaseBody.AddView(phasePicker, phasePickerLp);
        phase.AddView(phaseBody);
        Apply(phaseBody, Hub.Sound.DcPhaseEnabled);
        phaseSwitch.Toggled += on => Apply(phaseBody, on);
        _content.AddView(phase);

        // ── Окружение (VPT) ───────────────────────────────────────────────────
        var vpt = Card();
        var vptRow = Skin.Row2();
        vptRow.AddView(CardTitle("Окружение (VPT)"), Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var vptValue = Skin.Label(VptName(Hub.Sound.VptMode), 13, Skin.Accent, Skin.Medium);
        vptRow.AddView(vptValue);
        vptRow.Clickable = true;
        vptRow.Click += (_, _) => _vptRequested();
        vpt.AddView(vptRow);
        vpt.AddView(CardText("Студия / Клуб / Концертный зал — виртуальные колонки для наушников"));
        _content.AddView(vpt);
        _vptValue = vptValue;

        // ── ClearPhase ────────────────────────────────────────────────────────
        var clear = Card();
        var clearSwitch = Switch(Hub.Sound.ClearPhaseEnabled, on => { Hub.Sound.ClearPhaseEnabled = on; Hub.ApplySound(); });
        clear.AddView(TitleRow("ClearPhase", "Коррекция под комплектные наушники", clearSwitch));
        var clearBody = Skin.Column();
        var hpPicker = new PickerButton(host, HeadphoneName(Hub.Sound.Headphones));
        hpPicker.Picked += () => Choose("Наушники", new[] { "Другие", "IER-NW500N", "IER-NW510N" }, i =>
        {
            Hub.Sound.Headphones = (HeadphoneType)i;
            hpPicker.Text = HeadphoneName(Hub.Sound.Headphones);
            Hub.ApplySound();
        });
        var hpLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(36));
        hpLp.TopMargin = Skin.Dp(12);
        clearBody.AddView(hpPicker, hpLp);
        clearBody.AddView(CardText("Коэффициенты прошивки .lps: сетка 100 Гц, 1 кГц, 10 кГц", 11f, unchecked((int)0x61FFFFFF)));
        clear.AddView(clearBody);
        Apply(clearBody, Hub.Sound.ClearPhaseEnabled);
        clearSwitch.Toggled += on => Apply(clearBody, on);
        _content.AddView(clear);

        // ── Dynamic Normalizer ────────────────────────────────────────────────
        var norm = Card();
        norm.AddView(TitleRow("Dynamic Normalizer", "Выравнивает громкость между треками",
            Switch(Hub.Sound.NormalizerEnabled, on => { Hub.Sound.NormalizerEnabled = on; Hub.ApplySound(); })));
        _content.AddView(norm);

        // ── Direct Source ─────────────────────────────────────────────────────
        var direct = Card();
        direct.AddView(TitleRow("Direct Source", "Звук без обработки: все эффекты выключены",
            Switch(Hub.Sound.DirectSource, on => { Hub.Sound.DirectSource = on; Hub.ApplySound(); })));
        _content.AddView(direct);
    }

    private TextView? _vptValue;

    private static void Apply(View body, bool enabled)
    {
        body.Enabled = enabled;
        body.Alpha = enabled ? 1f : 0.45f;
    }

    public override void Show()
    {
        _preset.Text = EqPresets.Name(Hub.Sound.EqPreset);
        _board.Gains = Hub.Sound.EqGains;
        if (_vptValue is not null) _vptValue.Text = VptName(Hub.Sound.VptMode);
        base.Show();
    }

    private void ChoosePreset()
    {
        var presets = Enum.GetValues<EqPreset>();
        Choose("Эквалайзер", presets.Select(p => EqPresets.Name(p)).ToArray(), i =>
        {
            var preset = presets[i];
            Hub.Sound.EqPreset = preset;
            var curve = EqPresets.Curve(preset);
            if (curve is not null)
            {
                Hub.Sound.EqGains = curve;
                _board.Gains = curve;
            }
            Hub.Sound.EqualizerEnabled = preset != EqPreset.Off;
            _preset.Text = EqPresets.Name(preset);
            Hub.ApplySound();
        });
    }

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
    private int _saved;

    public SpatialSheet(Activity host) : base(host, 0.86f, gradientBackground: true)
    {
        Header("Окружение (VPT)");

        _scene = new VptSceneView(host);
        var sceneLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f);
        sceneLp.LeftMargin = Skin.Dp(20);
        sceneLp.RightMargin = Skin.Dp(20);
        Body.AddView(_scene, sceneLp);

        _name = Skin.Label("", 18, Skin.Text, Skin.Medium);
        _name.Gravity = GravityFlags.Center;
        _name.SetPadding(0, Skin.Dp(12), 0, Skin.Dp(4));
        Body.AddView(_name);

        _description = Skin.Label("", 12.5f, Skin.Text2);
        _description.Gravity = GravityFlags.Center;
        _description.SetPadding(Skin.Dp(30), 0, Skin.Dp(30), Skin.Dp(10));
        Body.AddView(_description);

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
        Body.AddView(nav);

        var hint = Skin.Label("Листайте — звук меняется сразу · «Применить» сохраняет", 11.5f, Skin.Text3);
        hint.Gravity = GravityFlags.Center;
        hint.SetPadding(0, Skin.Dp(8), 0, Skin.Dp(14));
        Body.AddView(hint);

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
        buttons.AddView(cancel, new LinearLayout.LayoutParams(0, Skin.Dp(52), 1f));
        buttons.AddView(apply, new LinearLayout.LayoutParams(0, Skin.Dp(52), 1f));
        Body.AddView(buttons, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(52)));
    }

    private static void Style(Button button, bool transparent)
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
