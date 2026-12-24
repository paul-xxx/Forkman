using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Hoditman.Core.Sound;
using Hoditman.Droid.Core;

namespace Hoditman.Droid.Ui;

/// <summary>Слой поверх экрана: затемнение + панель. Наследники — очередь и окна «Звук» / «Настройки».</summary>
public abstract class Overlay
{
    protected readonly Activity Host;
    protected readonly PlayerHub Hub = PlayerHub.Instance;
    protected readonly View Dim;
    protected int InsetTop, InsetBottom;

    public FrameLayout Root { get; }
    public bool Visible => Root.Visibility == ViewStates.Visible;

    /// <summary>Открылся (true) / закрывается (false): MainActivity размывает сцену под очередью.</summary>
    public event Action<bool>? OpenChanged;

    protected Overlay(Activity host, int dimColor)
    {
        Host = host;
        Root = new FrameLayout(host) { Visibility = ViewStates.Gone };
        Dim = new View(host) { Alpha = 0f, Clickable = true };
        Dim.SetBackgroundColor(new Color(dimColor));
        Dim.Click += (_, _) => Hide();
        Root.AddView(Dim, new FrameLayout.LayoutParams(-1, -1));
    }

    public virtual void ApplyInsets(int top, int bottom)
    {
        InsetTop = top;
        InsetBottom = bottom;
    }

    public virtual void Show()
    {
        Root.Visibility = ViewStates.Visible;
        Root.BringToFront();
        OpenChanged?.Invoke(true);
    }

    public virtual void Hide() => OpenChanged?.Invoke(false);

    protected void Gone()
    {
        Root.Visibility = ViewStates.Gone;
    }

    /// <summary>Шапка 56: заголовок 20 medium и ✕ справа.</summary>
    protected FrameLayout Header(string title, out TextView titleView)
    {
        var header = new FrameLayout(Host);
        titleView = Skin.Title(title);
        var lp = new FrameLayout.LayoutParams(-2, -2, GravityFlags.Left | GravityFlags.CenterVertical);
        lp.LeftMargin = Skin.Dp(20);
        header.AddView(titleView, lp);
        var close = new IconButton(Host, Icon.Close);
        close.Clicked += Hide;
        var closeLp = new FrameLayout.LayoutParams(Skin.Dp(40), Skin.Dp(40), GravityFlags.Right | GravityFlags.CenterVertical);
        closeLp.RightMargin = Skin.Dp(8);
        header.AddView(close, closeLp);
        return header;
    }
}

/// <summary>
/// Очередь — «стеклянный» лист снизу (QueueOverlay): затемнение #59000000, лист #A6101010
/// со скруглением 18 и ручкой 36×4, шапка «Очередь · N треков», «+ Файл / + Папка / Очистить»,
/// строки как в библиотеке. Сцена под листом размывается (Android 12+).
/// </summary>
public sealed class QueueSheet : Overlay
{
    private readonly LinearLayout _sheet;
    private readonly TextView _status;
    private readonly ListView _list;
    private readonly QueueAdapter _adapter;
    private readonly RowDragger _dragger;

    public event Action? AddFileRequested;
    public event Action? AddFolderRequested;

    public QueueSheet(Activity host) : base(host, unchecked((int)0x59000000))
    {
        _sheet = Skin.Column();
        bool blur = Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.S;
        var bg = new GradientDrawable();
        bg.SetColor(blur ? unchecked((int)0xB8101010) : unchecked((int)0xEB101010));
        float r = Skin.Dp(18);
        bg.SetCornerRadii(new[] { r, r, r, r, 0f, 0f, 0f, 0f });
        bg.SetStroke(Math.Max(1, Skin.Dp(1)), new Color(unchecked((int)0x2EFFFFFF)));
        _sheet.Background = bg;
        _sheet.Clickable = true;

        var handle = new View(host);
        handle.Background = Skin.Round(unchecked((int)0x4DFFFFFF), 2);
        var handleLp = Skin.Lp(Skin.Dp(36), Skin.Dp(4));
        handleLp.Gravity = GravityFlags.CenterHorizontal;
        handleLp.TopMargin = Skin.Dp(8);
        _sheet.AddView(handle, handleLp);

        var head = new FrameLayout(host);
        var titleRow = Skin.Row2();
        titleRow.AddView(Skin.Title(Tr.S(Resource.String.queue_title)));
        _status = Skin.Label("", 13, Skin.Text3);
        var statusLp = Skin.Lp(-2, -2);
        statusLp.SetMargins(Skin.Dp(10), Skin.Dp(3), 0, 0);
        titleRow.AddView(_status, statusLp);
        head.AddView(titleRow, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Left | GravityFlags.CenterVertical));
        var close = new IconButton(host, Icon.Close, unchecked((int)0xCCFFFFFF));
        close.Clicked += Hide;
        head.AddView(close, new FrameLayout.LayoutParams(Skin.Dp(40), Skin.Dp(40), GravityFlags.Right | GravityFlags.CenterVertical));
        var headLp = Skin.Lp(-1, -2);
        headLp.SetMargins(Skin.Dp(20), Skin.Dp(10), Skin.Dp(10), 0);
        _sheet.AddView(head, headLp);

        var actions = Skin.Row2();
        actions.AddView(Skin.Pill(Tr.S(Resource.String.add_file), () => AddFileRequested?.Invoke()));
        actions.AddView(Skin.Pill(Tr.S(Resource.String.add_folder), () => AddFolderRequested?.Invoke()));
        actions.AddView(Skin.Pill(Tr.S(Resource.String.clear), () =>
        {
            Hub.ClearQueue();
            Refresh();
        }));
        var actionsLp = Skin.Lp(-1, -2);
        actionsLp.SetMargins(Skin.Dp(20), Skin.Dp(10), Skin.Dp(16), Skin.Dp(10));
        _sheet.AddView(actions, actionsLp);

        _list = new ListView(host)
        {
            Divider = null,
            DividerHeight = 0,
            CacheColorHint = Color.Transparent,
            VerticalScrollBarEnabled = false,
            Selector = new ColorDrawable(Color.Transparent)
        };
        _list.SetClipToPadding(false);
        _adapter = new QueueAdapter(this);
        _list.Adapter = _adapter;
        _list.ItemClick += (_, e) => _ = Hub.LoadIndexAsync(e.Position, play: true);
        _dragger = new RowDragger(_list, Root, (from, to) => { if (from != to) Hub.MoveInQueue(from, to); Refresh(); });
        _list.ItemLongClick += (_, e) => _dragger.Lift(e.Position, e.View!);
        _sheet.AddView(_list, Skin.Lp(-1, 0, 1f));

        Root.AddView(_sheet, new FrameLayout.LayoutParams(-1, Skin.Dp(620), GravityFlags.Bottom));
    }

    public override void ApplyInsets(int top, int bottom)
    {
        base.ApplyInsets(top, bottom);
        _list.SetPadding(0, 0, 0, Skin.Dp(10) + bottom);
    }

    public override void Show()
    {
        var lp = (FrameLayout.LayoutParams)_sheet.LayoutParameters!;
        int screen = Host.Resources!.DisplayMetrics!.HeightPixels;
        lp.Height = Math.Min(Skin.Dp(620), (int)(screen * 0.78));
        _sheet.LayoutParameters = lp;
        Refresh();
        base.Show();
        _sheet.TranslationY = lp.Height;
        _sheet.Alpha = 0f;
        Dim.Animate()!.Alpha(1f).SetDuration(320).Start();
        _sheet.Animate()!.TranslationY(0f).Alpha(1f).SetDuration(320).SetInterpolator(new DecelerateInterpolator(2.5f))!.Start();
        _list.SetSelection(Math.Max(0, Hub.CurrentIndex - 1));
    }

    public override void Hide()
    {
        if (!Visible) return;
        base.Hide();
        Dim.Animate()!.Alpha(0f).SetDuration(220).Start();
        _sheet.Animate()!.TranslationY(_sheet.Height).Alpha(0f).SetDuration(220)
            .SetInterpolator(new AccelerateInterpolator(1.5f))!
            .WithEndAction(new Java.Lang.Runnable(Gone))!.Start();
    }

    public void Refresh()
    {
        int n = Hub.Queue.Count;
        _status.Text = n == 0 ? Tr.S(Resource.String.queue_empty) : Tr.Tracks(n);
        _adapter.NotifyDataSetChanged();
    }

    private sealed class QueueAdapter : BaseAdapter
    {
        private readonly QueueSheet _sheet;

        public QueueAdapter(QueueSheet sheet) { _sheet = sheet; }

        public override int Count => _sheet.Hub.Queue.Count;
        public override Java.Lang.Object? GetItem(int position) => null;
        public override long GetItemId(int position) => position;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var row = convertView as LibraryRow ?? new LibraryRow(_sheet.Host);
            var track = _sheet.Hub.Queue[position];
            row.Bind(track, position == _sheet.Hub.CurrentIndex);
            _sheet._dragger.Apply(row, position);
            return row;
        }
    }
}

/// <summary>
/// Окно на весь экран («Sound adjustment», «Настройки»): фон-градиент #1E1E1E → #0B0B0B → чёрный,
/// шапка 56, прокручиваемые карточки с отступом 16. Въезжает снизу, как отдельное окно Windows.
/// </summary>
public abstract class PageScreen : Overlay
{
    protected readonly LinearLayout Page;
    protected readonly LinearLayout Cards;
    protected readonly ScrollView Scroll;

    protected PageScreen(Activity host, string title) : base(host, unchecked((int)0x99000000))
    {
        Page = Skin.Column();
        Page.Background = new GradientDrawable(GradientDrawable.Orientation.TopBottom!,
            new[] { unchecked((int)0xFF1E1E1E), unchecked((int)0xFF0B0B0B), unchecked((int)0xFF000000) });
        Page.Clickable = true;
        Page.AddView(Header(title, out _), Skin.Lp(-1, Skin.Dp(56)));

        Scroll = new ScrollView(host) { VerticalScrollBarEnabled = false, FillViewport = true };
        Cards = Skin.Column();
        Cards.SetPadding(Skin.Dp(16), Skin.Dp(4), Skin.Dp(16), Skin.Dp(8));
        Scroll.AddView(Cards, new FrameLayout.LayoutParams(-1, -2));
        Page.AddView(Scroll, Skin.Lp(-1, 0, 1f));
        Root.AddView(Page, new FrameLayout.LayoutParams(-1, -1));
    }

    public override void ApplyInsets(int top, int bottom)
    {
        base.ApplyInsets(top, bottom);
        Page.SetPadding(0, top, 0, 0);
        Cards.SetPadding(Skin.Dp(16), Skin.Dp(4), Skin.Dp(16), Skin.Dp(8) + bottom);
    }

    public override void Show()
    {
        OnShowing();
        base.Show();
        Dim.Alpha = 1f;
        int h = Root.Height > 0 ? Root.Height : Host.Resources!.DisplayMetrics!.HeightPixels;
        Page.TranslationY = h * 0.08f;
        Page.Alpha = 0f;
        Page.Animate()!.TranslationY(0f).Alpha(1f).SetDuration(280).SetInterpolator(new DecelerateInterpolator(2f))!.Start();
    }

    public override void Hide()
    {
        if (!Visible) return;
        base.Hide();
        Page.Animate()!.TranslationY(Skin.Dp(40)).Alpha(0f).SetDuration(180)
            .SetInterpolator(new AccelerateInterpolator())!
            .WithEndAction(new Java.Lang.Runnable(Gone))!.Start();
    }

    protected virtual void OnShowing() { }

    // ── карточки ────────────────────────────────────────────────────────────────
    protected LinearLayout AddCard()
    {
        var card = Skin.Card();
        Cards.AddView(card);
        return card;
    }

    /// <summary>Заголовок карточки, подпись под ним (с отступом справа 60) и элемент справа.</summary>
    protected FrameLayout TitleRow(string title, string? subtitle, View? right)
    {
        var row = new FrameLayout(Host);
        var text = Skin.Column();
        text.AddView(Skin.CardTitle(title));
        if (!string.IsNullOrEmpty(subtitle))
        {
            var sub = Skin.CardText(subtitle);
            sub.SetPadding(0, Skin.Dp(3), Skin.Dp(60), 0);
            text.AddView(sub);
        }
        row.AddView(text, new FrameLayout.LayoutParams(-1, -2, GravityFlags.CenterVertical));
        if (right is not null)
            row.AddView(right, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Right | GravityFlags.CenterVertical));
        return row;
    }

    /// <summary>Строка «подпись · золотое значение» (Сила … 0 дБ).</summary>
    protected FrameLayout ValueRow(string caption, out TextView value, float size = 13f)
    {
        var row = new FrameLayout(Host);
        row.AddView(Skin.Label(caption, size, unchecked((int)0xCCFFFFFF)), new FrameLayout.LayoutParams(-2, -2, GravityFlags.Left));
        value = Skin.Label("", size, Skin.Accent);
        row.AddView(value, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Right));
        return row;
    }

    protected static LinearLayout.LayoutParams Top(int dp, int height = -2)
    {
        var lp = Skin.Lp(-1, height);
        lp.TopMargin = Skin.Dp(dp);
        return lp;
    }

    /// <summary>Как IsEnabled="{Binding IsChecked}" в XAML: выключенный блок блёклый и не нажимается.</summary>
    protected static void Enable(View view, bool enabled)
    {
        view.Alpha = enabled ? 1f : 0.4f;
        SetEnabledDeep(view, enabled);
    }

    private static void SetEnabledDeep(View view, bool enabled)
    {
        view.Enabled = enabled;
        if (view is ViewGroup group)
            for (int i = 0; i < group.ChildCount; i++) SetEnabledDeep(group.GetChildAt(i)!, enabled);
    }

    protected static string Db(double value)
    {
        int v = (int)Math.Round(value);
        return Tr.F(Resource.String.db, v > 0 ? "+" + v : v.ToString());
    }
}

/// <summary>
/// «Sound adjustment» — перенос SoundWindow.xaml: эквалайзер (пресеты, кривая, 10 ползунков),
/// Deep Bass, HFX · AI, Vinyl Processor, Bass Phase, Окружение (RXT),
/// коррекция наушников (OPRA), Dynamic Normalizer, Direct Source. Всё применяется на лету.
/// </summary>
public sealed class SoundScreen : PageScreen
{
    private static readonly string[] BandLabels = { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };

    private readonly DarkCombo _preset;
    private readonly EqCurve _curve;
    private readonly EqSlider[] _bands = new EqSlider[10];
    private readonly TextView[] _bandValues = new TextView[10];
    private readonly TrackSlider _bass;
    private readonly TextView _bassValue;
    private readonly ToggleSwitch _hfx, _vinyl, _dc, _normalizer, _direct;
    private readonly ToggleSwitch _tape, _tapeWow, _tapeHiss, _tapeDropouts, _tapeByCassette, _tapeRomantik, _tapeSideB, _trackWear, _tube;
    private readonly TrackSlider _hfxAmount, _vinylAmount, _vinylClicks, _tapeWear, _tubeHeat;
    private readonly TextView _hfxValue, _vinylValue, _clicksValue, _tapeValue, _tubeValue, _wearState, _scars, _renew, _splice, _assemble, _hfxInfo, _rxtMode;
    private readonly DarkCombo _vinylType, _dcType;
    private readonly LinearLayout _hfxBody, _vinylBody, _tapeBody, _wearBody, _tubeBody;
    private readonly RxtSceneView _rxtThumb;
    private readonly RxtPanel _rxtPanel;
    private readonly ToggleSwitch _hp;
    private readonly TextView _hpName, _hpAuthor, _hpLevel;
    private readonly DarkCombo _hpProfile;
    private readonly ResponseView _hpCurve;
    private readonly LinearLayout _hpBody;
    private readonly HeadphonePanel _hpPanel;
    private HeadphoneModel? _hpModel;
    private readonly EqPreset[] _presets = Enum.GetValues<EqPreset>();
    private bool _syncing;

    private SoundSettings S => Hub.Sound;

    public SoundScreen(Activity host) : base(host, Tr.S(Resource.String.sound_title))
    {
        // ── эквалайзер ──────────────────────────────────────────────────────────
        var eq = AddCard();
        _preset = new DarkCombo(host);
        _preset.SelectionChanged += i => ApplyPreset(_presets[i]);
        var eqHead = new FrameLayout(host);
        eqHead.AddView(Skin.CardTitle(Tr.S(Resource.String.equalizer)), new FrameLayout.LayoutParams(-2, -2, GravityFlags.CenterVertical));
        eqHead.AddView(_preset, new FrameLayout.LayoutParams(Skin.Dp(170), Skin.Dp(36), GravityFlags.Right));
        eq.AddView(eqHead);

        var board = Skin.Column();
        board.Background = Skin.Round(unchecked((int)0x0FFFFFFF), 10);
        board.SetPadding(Skin.Dp(10), Skin.Dp(10), Skin.Dp(10), Skin.Dp(6));
        _curve = new EqCurve(host);
        board.AddView(_curve, Skin.Lp(-1, Skin.Dp(140)));
        var bands = Skin.Row2();
        for (int i = 0; i < 10; i++)
        {
            int band = i;
            var col = Skin.Column();
            col.SetGravity(GravityFlags.CenterHorizontal);
            var slider = new EqSlider(host, Equalizer10.MinGain, Equalizer10.MaxGain);
            slider.Changed += db => OnBand(band, db);
            col.AddView(slider, Skin.Lp(Skin.Dp(26), Skin.Dp(150)));
            var label = Skin.Label(BandLabels[i], 10.5f, Skin.Text2);
            label.Gravity = GravityFlags.Center;
            col.AddView(label, Top(4));
            var value = Skin.Label("0", 10.5f, Skin.Accent);
            value.Gravity = GravityFlags.Center;
            col.AddView(value, Top(1));
            _bands[i] = slider;
            _bandValues[i] = value;
            bands.AddView(col, Skin.Lp(0, -2, 1f));
        }
        board.AddView(bands, Top(10));
        eq.AddView(board, Top(14));
        var eqHint = Skin.CardText(Tr.S(Resource.String.eq_hint));
        eqHint.SetPadding(Skin.Dp(2), 0, 0, 0);
        eq.AddView(eqHint, Top(8));

        // ── Deep Bass ──────────────────────────────────────────────────────────
        var bass = AddCard();
        _bassValue = Skin.Label(Db(0), 14, Skin.Accent);
        bass.AddView(TitleRow("Deep Bass", null, _bassValue));
        _bass = new TrackSlider(host, DeepBass.MinLevel, DeepBass.MaxLevel) { Step = 1 };
        _bass.Changing += v =>
        {
            if (_syncing) return;
            S.DeepBassLevel = (int)Math.Round(v);
            _bassValue.Text = Db(v);
            Hub.ApplySound();
        };
        bass.AddView(_bass, Top(8));
        var scale = new FrameLayout(host);
        scale.AddView(Skin.CardText("−10"), new FrameLayout.LayoutParams(-2, -2, GravityFlags.Left));
        scale.AddView(Skin.CardText("+10"), new FrameLayout.LayoutParams(-2, -2, GravityFlags.Right));
        bass.AddView(scale);

        // ── HFX · AI ─────────────────────────────────────────────────
        var hfx = AddCard();
        _hfx = new ToggleSwitch(host);
        _hfx.Toggled += on => { S.HfxEnabled = on; Enable(_hfxBody!, on); Hub.ApplySound(); };
        hfx.AddView(TitleRow("HFX · AI", Tr.S(Resource.String.hfx_desc), _hfx));
        _hfxBody = Skin.Column();
        _hfxBody.AddView(ValueRow(Tr.S(Resource.String.strength), out _hfxValue));
        _hfxAmount = new TrackSlider(host, -12, 12) { Step = 1 };
        _hfxAmount.Changing += v =>
        {
            if (_syncing) return;
            S.HfxLevelDb = (float)Math.Round(v);
            _hfxValue.Text = Db(v);
            Hub.ApplySound();
        };
        _hfxBody.AddView(_hfxAmount, Top(4));
        _hfxInfo = Skin.CardText("", 11, unchecked((int)0x61FFFFFF));
        _hfxBody.AddView(_hfxInfo);
        hfx.AddView(_hfxBody, Top(12));

        // ── Vinyl Processor ────────────────────────────────────────────────────
        var vinyl = AddCard();
        _vinyl = new ToggleSwitch(host);
        _vinyl.Toggled += on => { S.VinylEnabled = on; Enable(_vinylType!, on); Enable(_vinylBody!, on); Hub.ApplySound(); };
        vinyl.AddView(TitleRow("Vinyl", Tr.S(Resource.String.vinyl_desc), _vinyl));
        _vinylType = new DarkCombo(host);
        var vinylTypes = Enum.GetValues<VinylType>();
        _vinylType.SelectionChanged += i => { S.VinylType = vinylTypes[i]; Hub.ApplySound(); };
        vinyl.AddView(_vinylType, Top(12, Skin.Dp(36)));
        _vinylBody = Skin.Column();
        _vinylBody.AddView(ValueRow(Tr.S(Resource.String.amount), out _vinylValue));
        _vinylAmount = new TrackSlider(host, 0, 100) { Step = 5 };
        _vinylAmount.Changing += v =>
        {
            if (_syncing) return;
            S.VinylAmount = (int)Math.Round(v);
            _vinylValue.Text = S.VinylAmount + " %";
            Hub.ApplySound();
        };
        _vinylBody.AddView(_vinylAmount, Top(4));
        _vinylBody.AddView(Skin.CardText(Tr.S(Resource.String.vinyl_hint),
                                         11, unchecked((int)0x61FFFFFF)));
        _vinylClicks = Percent(_vinylBody, Resource.String.vinyl_clicks, Resource.String.vinyl_clicks_hint, out _clicksValue,
                               v => S.VinylClicks = v, 12);
        vinyl.AddView(_vinylBody, Top(12));

        // ── плёнка ─────────────────────────────────────────────────────────────
        var tape = AddCard();
        _tape = new ToggleSwitch(host);
        _tape.Toggled += on => { S.TapeEnabled = on; Enable(_tapeBody!, on); Hub.ApplySound(); };
        tape.AddView(TitleRow(Tr.S(Resource.String.tape_title), Tr.S(Resource.String.tape_desc), _tape));
        _tapeBody = Skin.Column();
        _tapeWear = Percent(_tapeBody, Resource.String.tape_wear, 0, out _tapeValue, v => S.TapeWear = v, 0);
        _tapeWow = Option(_tapeBody, Resource.String.tape_wow, 0, on => S.TapeWow = on);
        _tapeHiss = Option(_tapeBody, Resource.String.tape_hiss, 0, on => S.TapeHiss = on);
        _tapeDropouts = Option(_tapeBody, Resource.String.tape_dropouts, 0, on => S.TapeDropouts = on);
        _tapeByCassette = Option(_tapeBody, Resource.String.tape_by_cassette, Resource.String.tape_by_cassette_hint, on => S.TapeByCassette = on);
        _tapeRomantik = Option(_tapeBody, Resource.String.tape_romantik, Resource.String.tape_romantik_hint, on => S.TapeRomantik = on);
        _tapeSideB = Option(_tapeBody, Resource.String.tape_side_b, Resource.String.tape_side_b_hint, on => S.TapeSideB = on);
        tape.AddView(_tapeBody, Top(12));

        // ── износ трека ────────────────────────────────────────────────────────
        var worn = AddCard();
        _trackWear = new ToggleSwitch(host);
        _trackWear.Toggled += on => { S.TrackWear = on; Enable(_wearBody!, on); Hub.ApplySound(); ShowWear(); };
        worn.AddView(TitleRow(Tr.S(Resource.String.track_wear), Tr.S(Resource.String.track_wear_desc), _trackWear));
        _wearBody = Skin.Column();
        _wearState = Skin.Label("", 13, Skin.Accent);
        _wearBody.AddView(_wearState);
        _wearBody.AddView(Skin.CardText(Tr.S(Resource.String.track_wear_hint), 11, unchecked((int)0x61FFFFFF)), Top(4));
        worn.AddView(_wearBody, Top(12));
        // зажёванные встряской места есть и без счёта прослушиваний
        _scars = Skin.Label("", 13, Skin.Accent);
        worn.AddView(_scars, Top(8));
        _renew = Skin.Pill(Tr.S(Resource.String.track_wear_renew), () => { Hub.Engine.Wear.Renew(); Hub.ApplySound(); ShowWear(); });
        _splice = Skin.Pill(Tr.S(Resource.String.splice_tape), () => { Hub.SpliceTape(); ShowWear(); });
        var pills = Skin.Row2();
        _assemble = Skin.Pill(Tr.S(Resource.String.assemble_tape), () => { Hub.Assemble(); ShowWear(); });
        pills.AddView(_assemble);
        pills.AddView(_splice);
        pills.AddView(_renew);
        var renewLp = Skin.Lp(-2, -2);
        renewLp.TopMargin = Skin.Dp(12);
        worn.AddView(pills, renewLp);

        // ── ламповый усилитель ─────────────────────────────────────────────────
        var tube = AddCard();
        _tube = new ToggleSwitch(host);
        _tube.Toggled += on => { S.TubeEnabled = on; Enable(_tubeBody!, on); Hub.ApplySound(); };
        tube.AddView(TitleRow(Tr.S(Resource.String.tube_title), Tr.S(Resource.String.tube_desc), _tube));
        _tubeBody = Skin.Column();
        _tubeHeat = Percent(_tubeBody, Resource.String.tube_heat, 0, out _tubeValue, v => S.TubeHeat = v, 0);
        tube.AddView(_tubeBody, Top(12));

        // ── Bass Phase ────────────────────────────────────────────────
        var dc = AddCard();
        _dc = new ToggleSwitch(host);
        _dc.Toggled += on => { S.BassPhaseEnabled = on; Enable(_dcType!, on); Hub.ApplySound(); };
        dc.AddView(TitleRow("Bass Phase", Tr.S(Resource.String.dc_desc), _dc));
        _dcType = new DarkCombo(host);
        var dcTypes = Enum.GetValues<BassPhaseType>();
        _dcType.SelectionChanged += i => { S.BassPhaseType = dcTypes[i]; Hub.ApplySound(); };
        dc.AddView(_dcType, Top(12, Skin.Dp(36)));

        // ── Окружение (RXT) ────────────────────────────────────────────────────
        var rxt = AddCard();
        _rxtMode = Skin.Label("", 13, Skin.Accent);
        var rxtRow = Skin.Row2();
        var rxtText = Skin.Column();
        rxtText.AddView(Skin.CardTitle(Tr.S(Resource.String.rxt_title)));
        var rxtSub = Skin.CardText(Tr.S(Resource.String.rxt_desc));
        rxtSub.SetPadding(0, Skin.Dp(3), 0, 0);
        rxtText.AddView(rxtSub);
        rxtText.AddView(_rxtMode, Top(6));
        rxtRow.AddView(rxtText, Skin.Lp(0, -2, 1f));
        _rxtThumb = new RxtSceneView(host);
        rxtRow.AddView(_rxtThumb, Skin.Lp(Skin.Dp(96), Skin.Dp(60)));
        var chevron = new IconView(host, Icon.Chevron, unchecked((int)0x66FFFFFF));
        var chevLp = Skin.Lp(Skin.Dp(16), Skin.Dp(16));
        chevLp.LeftMargin = Skin.Dp(8);
        rxtRow.AddView(chevron, chevLp);
        rxt.AddView(rxtRow);
        rxt.Background = Skin.Pressable(Skin.Round(Skin.CardBg, 14, 1, Skin.CardBorder),
                                        Skin.Round(unchecked((int)0x1FFFFFFF), 14, 1, Skin.AccentA(0x66)));
        rxt.Clickable = true;
        rxt.Click += (_, _) => _rxtPanel!.Show();

        // ── коррекция под свои наушники: база OPRA ─────────────────────────────
        var hp = AddCard();
        _hp = new ToggleSwitch(host);
        _hp.Toggled += on =>
        {
            if (on && S.HeadphoneProfile is null)      // сначала надо выбрать модель
            {
                _hp.Checked = false;
                _hpPanel!.Show(null);
                return;
            }
            S.HeadphoneEqEnabled = on;
            Hub.ApplySound();
            SyncHeadphones();
        };
        hp.AddView(TitleRow(Tr.S(Resource.String.hp_title), Tr.S(Resource.String.hp_desc), _hp));
        _hpName = Skin.CardButton("", () => _hpPanel!.Show(S.HeadphoneProfile?.Headphones));
        _hpName.SetSingleLine(true);
        _hpName.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        hp.AddView(_hpName, Top(12));
        _hpBody = Skin.Column();
        _hpProfile = new DarkCombo(host);
        _hpProfile.SelectionChanged += i => { if (_hpModel is not null) SetHeadphoneProfile(_hpModel.Profiles[i]); };
        _hpBody.AddView(_hpProfile, Top(12, Skin.Dp(36)));
        var hpBoard = new FrameLayout(host) { Background = Skin.Round(unchecked((int)0x0FFFFFFF), 10) };
        hpBoard.SetPadding(Skin.Dp(10), Skin.Dp(8), Skin.Dp(10), Skin.Dp(8));
        _hpCurve = new ResponseView(host);
        hpBoard.AddView(_hpCurve, new FrameLayout.LayoutParams(-1, Skin.Dp(96)));
        _hpBody.AddView(hpBoard, Top(12));
        _hpAuthor = Skin.Label("", 14, Skin.Text);
        _hpBody.AddView(_hpAuthor, Top(10));
        var via = Skin.CardText(Tr.S(Resource.String.hp_via), 11, Skin.Accent);
        via.SetPadding(0, Skin.Dp(2), 0, Skin.Dp(6));
        via.Clickable = true;
        via.Click += (_, _) => HeadphoneCatalog.OpenProject(host);
        _hpBody.AddView(via);
        _hpLevel = Skin.CardText("", 11, unchecked((int)0x61FFFFFF));
        _hpBody.AddView(_hpLevel);
        hp.AddView(_hpBody);

        // ── Dynamic Normalizer / Direct Source ─────────────────────────────────
        _normalizer = new ToggleSwitch(host);
        _normalizer.Toggled += on => { S.NormalizerEnabled = on; Hub.ApplySound(); };
        AddCard().AddView(TitleRow("Normalizer", Tr.S(Resource.String.normalizer_desc), _normalizer));
        _direct = new ToggleSwitch(host);
        _direct.Toggled += on => { S.DirectSource = on; Hub.ApplySound(); };
        AddCard().AddView(TitleRow("Direct", Tr.S(Resource.String.direct_desc), _direct));

        _rxtPanel = new RxtPanel(host, this);
        Root.AddView(_rxtPanel.Root, new FrameLayout.LayoutParams(-1, -1));
        _hpPanel = new HeadphonePanel(host);
        _hpPanel.Picked += model => { _hpModel = model; SetHeadphoneProfile(model.Profiles[0]); };
        Root.AddView(_hpPanel.Root, new FrameLayout.LayoutParams(-1, -1));
    }

    private void SetHeadphoneProfile(HeadphoneProfile profile)
    {
        S.HeadphoneProfile = profile;
        S.HeadphoneEqEnabled = true;
        Hub.ApplySound();
        SyncHeadphones();
    }

    /// <summary>Карточка наушников — из настроек; список профилей модели — из базы, когда она прочитается.</summary>
    private async void SyncHeadphones()
    {
        var p = S.HeadphoneProfile;
        _hp.Checked = S.HeadphoneEqActive;
        _hpName.Text = p?.Headphones ?? Tr.S(Resource.String.hp_choose);
        _hpBody.Visibility = p is null ? ViewStates.Gone : ViewStates.Visible;
        if (p is null) return;
        _hpCurve.Profile = p;
        _hpCurve.Alpha = S.HeadphoneEqActive ? 1f : 0.4f;
        _hpAuthor.Text = Tr.F(Resource.String.hp_by, p.Author);
        _hpLevel.Text = Tr.F(Resource.String.hp_quieter, HeadphoneEq.Preamp(p).ToString("0.#"));
        if (_hpModel?.Name != p.Headphones)
        {
            _hpProfile.SetItems(new[] { p.Source }, 0);
            var model = (await HeadphoneCatalog.LoadAsync())?.Find(p.Headphones);
            if (model is null || S.HeadphoneProfile != p) return;
            _hpModel = model;
        }
        _hpProfile.SetItems(_hpModel!.Profiles.Select(x => x.Source).ToArray(),
                            Math.Max(0, _hpModel.Profiles.ToList().FindIndex(x => x.Id == p.Id)));
    }

    public bool Back()
    {
        if (_hpPanel.Visible) { _hpPanel.Hide(); return true; }
        if (_rxtPanel.Visible) { _rxtPanel.Cancel(); return true; }
        return false;
    }

    public override void ApplyInsets(int top, int bottom)
    {
        base.ApplyInsets(top, bottom);
        _rxtPanel.ApplyInsets(bottom);
        _hpPanel.ApplyInsets(top, bottom);
    }

    protected override void OnShowing() => Sync();

    /// <summary>Подпись, проценты и ползунок 0…100 (подсказка — по желанию).</summary>
    private TrackSlider Percent(LinearLayout body, int caption, int hint, out TextView value, Action<int> set, int top)
    {
        body.AddView(ValueRow(Tr.S(caption), out var label), Top(top));
        value = label;
        var slider = new TrackSlider(Host, 0, 100) { Step = 5 };
        slider.Changing += v =>
        {
            if (_syncing) return;
            int percent = (int)Math.Round(v);
            set(percent);
            label.Text = percent + " %";
            Hub.ApplySound();
        };
        body.AddView(slider, Top(4));
        if (hint != 0) body.AddView(Skin.CardText(Tr.S(hint), 11, unchecked((int)0x61FFFFFF)));
        return slider;
    }

    /// <summary>«Прослушано раз: 12 · износ: 26 %» — про трек, который играет.</summary>
    private void ShowWear()
    {
        int plays = Hub.Engine.Wear.Plays;
        _wearState.Text = Tr.F(Resource.String.track_wear_state, plays, (int)Math.Round(TapeEmulator.Worn(plays) * 100));
        // дефекты плёнки от экспериментов есть и без счёта прослушиваний
        var wear = Hub.Engine.Wear;
        var parts = new List<string>();
        if (wear.TornAt is { } torn) parts.Add(Tr.F(Resource.String.track_torn, Skin.Time(torn)));
        if (wear.ScarCount > 0) parts.Add(Tr.F(Resource.String.track_scars, wear.ScarCount));
        if (wear.SpliceCount > 0) parts.Add(Tr.F(Resource.String.track_splices, wear.SpliceCount));
        _scars.Text = string.Join(" · ", parts);
        _scars.Visibility = parts.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
        _splice.Visibility = wear.TornAt is null ? ViewStates.Gone : ViewStates.Visible;
        _assemble.Visibility = wear.Apart ? ViewStates.Visible : ViewStates.Gone;
        Enable(_renew, S.TrackWear || parts.Count > 0 || wear.Apart);
    }

    /// <summary>Переключатель внутри карточки.</summary>
    private ToggleSwitch Option(LinearLayout body, int caption, int hint, Action<bool> set)
    {
        var toggle = new ToggleSwitch(Host);
        toggle.Toggled += on => { set(on); Hub.ApplySound(); };
        var row = new FrameLayout(Host);
        var text = Skin.Column();
        text.AddView(Skin.Label(Tr.S(caption), 13, unchecked((int)0xCCFFFFFF)));
        if (hint != 0) text.AddView(Skin.CardText(Tr.S(hint), 11, unchecked((int)0x61FFFFFF)));
        var lp = new FrameLayout.LayoutParams(-1, -2, GravityFlags.Left | GravityFlags.CenterVertical);
        lp.RightMargin = Skin.Dp(60);
        row.AddView(text, lp);
        row.AddView(toggle, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Right | GravityFlags.CenterVertical));
        body.AddView(row, Top(12));
        return toggle;
    }

    /// <summary>Все элементы — из текущих настроек (окно открывается с верными значениями).</summary>
    private void Sync()
    {
        _syncing = true;
        try
        {
            // переход со старой версии: текущая кривая своего пресета становится содержимым его слота
            if ((S.EqPreset == EqPreset.Custom1 || S.EqPreset == EqPreset.Custom2)
                && Slot(S.EqPreset).All(g => g == 0) && S.EqGains.Any(g => g != 0))
                Array.Copy(S.EqGains, Slot(S.EqPreset), Equalizer10.Bands);
            _preset.SetItems(_presets.Select(EqPresets.Name).ToArray(), Array.IndexOf(_presets, S.EqPreset));
            SyncBands();
            _bass.Value = S.DeepBassLevel;
            _bassValue.Text = Db(S.DeepBassLevel);

            _hfx.Checked = S.HfxEnabled;
            _hfxAmount.Value = S.HfxLevelDb;
            _hfxValue.Text = Db(S.HfxLevelDb);
            _hfxInfo.Text = Tr.S(Resource.String.hfx_info);
            Enable(_hfxBody, S.HfxEnabled);

            _vinyl.Checked = S.VinylEnabled;
            var vinylTypes = Enum.GetValues<VinylType>();
            _vinylType.SetItems(vinylTypes.Select(VinylName).ToArray(), Array.IndexOf(vinylTypes, S.VinylType));
            _vinylAmount.Value = S.VinylAmount;
            _vinylValue.Text = S.VinylAmount + " %";
            Enable(_vinylType, S.VinylEnabled);
            _vinylClicks.Value = S.VinylClicks;
            _clicksValue.Text = S.VinylClicks + " %";
            Enable(_vinylBody, S.VinylEnabled);

            _tape.Checked = S.TapeEnabled;
            _tapeWear.Value = S.TapeWear;
            _tapeValue.Text = S.TapeWear + " %";
            _tapeWow.Checked = S.TapeWow;
            _tapeHiss.Checked = S.TapeHiss;
            _tapeDropouts.Checked = S.TapeDropouts;
            _tapeByCassette.Checked = S.TapeByCassette;
            _tapeRomantik.Checked = S.TapeRomantik;
            _tapeSideB.Checked = S.TapeSideB;
            Enable(_tapeBody, S.TapeEnabled);
            _trackWear.Checked = S.TrackWear;
            Enable(_wearBody, S.TrackWear);
            ShowWear();
            _tube.Checked = S.TubeEnabled;
            _tubeHeat.Value = S.TubeHeat;
            _tubeValue.Text = S.TubeHeat + " %";
            Enable(_tubeBody, S.TubeEnabled);

            _dc.Checked = S.BassPhaseEnabled;
            var dcTypes = Enum.GetValues<BassPhaseType>();
            _dcType.SetItems(dcTypes.Select(PhaseName).ToArray(), Array.IndexOf(dcTypes, S.BassPhaseType));
            Enable(_dcType, S.BassPhaseEnabled);

            UpdateRxt();

            SyncHeadphones();

            _normalizer.Checked = S.NormalizerEnabled;
            _direct.Checked = S.DirectSource;
        }
        finally { _syncing = false; }
    }

    private void SyncBands()
    {
        var gains = S.EqGains;
        for (int i = 0; i < 10; i++)
        {
            int g = i < gains.Length ? gains[i] : 0;
            _bands[i].Value = g;
            _bandValues[i].Text = g > 0 ? "+" + g : g.ToString();
        }
        _curve.Gains = gains;
    }

    /// <summary>Слот своего пресета (Custom 1 / Custom 2) — свои 10 полос, хранятся в настройках.</summary>
    private int[] Slot(EqPreset preset)
    {
        var settings = Hub.Settings;
        if (preset == EqPreset.Custom2)
        {
            if (settings.EqCustom2 is null || settings.EqCustom2.Length != Equalizer10.Bands) settings.EqCustom2 = new int[Equalizer10.Bands];
            return settings.EqCustom2;
        }
        if (settings.EqCustom1 is null || settings.EqCustom1.Length != Equalizer10.Bands) settings.EqCustom1 = new int[Equalizer10.Bands];
        return settings.EqCustom1;
    }

    private void OnBand(int band, int db)
    {
        var gains = (int[])S.EqGains.Clone();
        gains[band] = db;
        // правка заводского пресета (или Off) переводит в Custom 1: текущая кривая + правка становятся его значениями
        if (S.EqPreset != EqPreset.Custom1 && S.EqPreset != EqPreset.Custom2)
        {
            S.EqPreset = EqPreset.Custom1;
            _preset.SelectedIndex = Array.IndexOf(_presets, EqPreset.Custom1);
        }
        Array.Copy(gains, Slot(S.EqPreset), Equalizer10.Bands);
        S.EqGains = gains;
        S.EqualizerEnabled = true;
        _bandValues[band].Text = db > 0 ? "+" + db : db.ToString();
        _curve.Gains = gains;
        Hub.ApplySound();
    }

    private void ApplyPreset(EqPreset preset)
    {
        S.EqPreset = preset;
        var curve = EqPresets.Curve(preset);
        if (curve is not null) S.EqGains = (int[])curve.Clone();   // пресет — общая таблица, не правим её
        else if (preset == EqPreset.Off) S.EqGains = new int[Equalizer10.Bands];   // Off — все полосы в ноль
        else S.EqGains = (int[])Slot(preset).Clone();                               // Custom 1 / 2 — свои значения
        S.EqualizerEnabled = preset != EqPreset.Off;
        SyncBands();
        Hub.ApplySound();
    }

    public void UpdateRxt()
    {
        _rxtMode.Text = RxtScene.Name(S.RxtMode);
        _rxtThumb.Mode = S.RxtMode;
    }

    public static string VinylName(VinylType type) => type switch
    {
        VinylType.ArmResonance => "Arm resonance",
        VinylType.Turntable => "Turntable",
        VinylType.SurfaceNoise => "Surface noise",
        _ => "Standard"
    };

    public static string PhaseName(BassPhaseType type)
    {
        string s = type.ToString();               // TypeALow → Type A LOW
        var m = System.Text.RegularExpressions.Regex.Match(s, "^Type([ABC])(.+)$");
        return m.Success ? $"Type {m.Groups[1].Value} {m.Groups[2].Value.ToUpperInvariant()}" : s;
    }

    /// <summary>
    /// Лист «Окружение (RXT)» внутри окна звука (RxtSheet): сцена 196, название, описание,
    /// «‹ 1 / 4 ›», подсказка и кнопки «Отмена / Применить». Звук меняется сразу при листании.
    /// </summary>
    private sealed class RxtPanel
    {
        private readonly PlayerHub _hub = PlayerHub.Instance;
        private readonly SoundScreen _owner;
        private readonly View _dim;
        private readonly LinearLayout _panel;
        private readonly RxtSceneView _scene;
        private readonly TextView _name, _desc, _pos;
        private RxtMode _saved;
        private int _index;
        private float _downX;

        public FrameLayout Root { get; }
        public bool Visible => Root.Visibility == ViewStates.Visible;

        public RxtPanel(Activity host, SoundScreen owner)
        {
            _owner = owner;
            Root = new FrameLayout(host) { Visibility = ViewStates.Gone };
            _dim = new View(host) { Clickable = true };
            _dim.SetBackgroundColor(new Color(unchecked((int)0x8C000000)));
            _dim.Click += (_, _) => Cancel();
            Root.AddView(_dim, new FrameLayout.LayoutParams(-1, -1));

            _panel = Skin.Column();
            var bg = new GradientDrawable(GradientDrawable.Orientation.TopBottom!,
                new[] { unchecked((int)0xFF242424), unchecked((int)0xFF101010) });
            float r = Skin.Dp(18);
            bg.SetCornerRadii(new[] { r, r, r, r, 0f, 0f, 0f, 0f });
            _panel.Background = bg;
            _panel.Clickable = true;

            var header = new FrameLayout(host);
            var title = Skin.Title(Tr.S(Resource.String.rxt_title));
            var titleLp = new FrameLayout.LayoutParams(-2, -2, GravityFlags.Left | GravityFlags.CenterVertical);
            titleLp.LeftMargin = Skin.Dp(20);
            header.AddView(title, titleLp);
            _panel.AddView(header, Skin.Lp(-1, Skin.Dp(56)));

            _scene = new RxtSceneView(host);
            var sceneLp = Skin.Lp(-1, Skin.Dp(196));
            sceneLp.SetMargins(Skin.Dp(20), 0, Skin.Dp(20), 0);
            _panel.AddView(_scene, sceneLp);
            _scene.Touch += (_, e) =>
            {
                if (e.Event is null) return;
                if (e.Event.ActionMasked == MotionEventActions.Down) _downX = e.Event.GetX();
                else if (e.Event.ActionMasked == MotionEventActions.Up)
                {
                    float dx = e.Event.GetX() - _downX;
                    if (Math.Abs(dx) > Skin.Dp(40)) Step(dx < 0 ? 1 : -1);
                }
                e.Handled = true;
            };

            _name = Skin.Label("", 18, Skin.Text, Skin.Medium);
            _name.Gravity = GravityFlags.Center;
            _panel.AddView(_name, Top(14));
            _desc = Skin.Label("", 12.5f, Skin.Text2);
            _desc.Gravity = GravityFlags.Center;
            _panel.AddView(_desc, Top(4));

            var nav = Skin.Row2();
            nav.SetGravity(GravityFlags.Center);
            var left = new IconButton(host, Icon.Back, Skin.Text2);
            left.Clicked += () => Step(-1);
            nav.AddView(left, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
            _pos = Skin.Label("1 / 4", 14, Skin.Accent, Skin.Medium);
            _pos.SetPadding(Skin.Dp(24), 0, Skin.Dp(24), 0);
            nav.AddView(_pos);
            var right = new IconButton(host, Icon.Chevron, Skin.Text2);
            right.Clicked += () => Step(1);
            nav.AddView(right, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
            _panel.AddView(nav, Top(8, Skin.Dp(40)));

            var hint = Skin.Label(Tr.S(Resource.String.rxt_hint), 11.5f, Skin.Text3);
            hint.Gravity = GravityFlags.Center;
            _panel.AddView(hint, Top(8));

            var buttons = Skin.Row2();
            var cancel = Skin.Label(Tr.S(Resource.String.cancel), 14, Skin.Text);
            cancel.Gravity = GravityFlags.Center;
            cancel.Background = Skin.Pressable(new ColorDrawable(new Color(unchecked((int)0x0DFFFFFF))),
                                               new ColorDrawable(new Color(unchecked((int)0x29FFFFFF))));
            cancel.Clickable = true;
            cancel.Click += (_, _) => Cancel();
            buttons.AddView(cancel, Skin.Lp(0, -1, 1f));
            var apply = Skin.Label(Tr.S(Resource.String.apply), 14, Skin.Accent, Skin.Medium);
            apply.Gravity = GravityFlags.Center;
            apply.Background = Skin.Pressable(new ColorDrawable(new Color(Skin.AccentA(0x1A))),
                                              new ColorDrawable(new Color(Skin.AccentA(0x4D))));
            apply.Clickable = true;
            apply.Click += (_, _) => Close();
            buttons.AddView(apply, Skin.Lp(0, -1, 1f));
            _panel.AddView(buttons, Top(16, Skin.Dp(60)));

            Root.AddView(_panel, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Bottom));
        }

        public void ApplyInsets(int bottom) => _panel.SetPadding(0, 0, 0, bottom);

        public void Show()
        {
            _saved = _hub.Sound.RxtMode;
            _index = Math.Max(0, Array.IndexOf(RxtScene.Pages, _saved));
            Update(0);
            Root.Visibility = ViewStates.Visible;
            Root.BringToFront();
            _dim.Alpha = 0f;
            _dim.Animate()!.Alpha(1f).SetDuration(220).Start();
            _panel.Post(() =>
            {
                _panel.TranslationY = _panel.Height;
                _panel.Animate()!.TranslationY(0).SetDuration(300).SetInterpolator(new DecelerateInterpolator(2.5f))!.Start();
            });
        }

        public void Cancel()
        {
            _hub.Sound.RxtMode = _saved;
            _hub.ApplySound();
            Close();
        }

        private void Close()
        {
            _owner.UpdateRxt();
            _dim.Animate()!.Alpha(0f).SetDuration(180).Start();
            _panel.Animate()!.TranslationY(_panel.Height).SetDuration(200).SetInterpolator(new AccelerateInterpolator())!
                .WithEndAction(new Java.Lang.Runnable(() => Root.Visibility = ViewStates.Gone))!.Start();
        }

        private void Step(int delta)
        {
            int next = Math.Clamp(_index + delta, 0, RxtScene.Pages.Length - 1);
            if (next == _index) return;
            _index = next;
            _hub.Sound.RxtMode = RxtScene.Pages[_index];
            _hub.ApplySound();
            Update(delta);
        }

        private void Update(int direction)
        {
            var mode = RxtScene.Pages[_index];
            _scene.Mode = mode;
            _name.Text = RxtScene.Name(mode);
            _desc.Text = RxtScene.Description(mode);
            _pos.Text = (_index + 1) + " / " + RxtScene.Pages.Length;
            if (direction == 0) return;
            foreach (var v in new View[] { _scene, _name, _desc })
            {
                v.TranslationX = direction * Skin.Dp(36);
                v.Alpha = 0.3f;
                v.Animate()!.TranslationX(0).Alpha(1f).SetDuration(240).SetInterpolator(new DecelerateInterpolator(2f))!.Start();
            }
        }
    }
}

/// <summary>Настройки — перенос SettingsWindow.xaml (то, что имеет смысл на телефоне): разделы и карточки.</summary>
public sealed class SettingsScreen : PageScreen
{
    private readonly ToggleSwitch _resume, _autoPlay, _tags, _albums, _shake, _reels;
    private readonly DarkCombo _join;
    private readonly TextView _joinHint, _crossfadeText;
    private readonly TrackSlider _crossfade;
    private readonly LinearLayout _crossfadeBody;
    private bool _joinSyncing;
    private readonly TextView _output;
    private readonly LinearLayout _folders;
    private readonly TextView _libraryInfo;

    public event Action? AddFolderRequested;
    public event Action? RescanRequested;
    public event Action? FoldersRequested;
    public event Action<string>? LanguageChanged;
    private readonly TextView _visibleInfo;
    private readonly DarkCombo _language;
    public event Action? ThemesRequested;

    public SettingsScreen(Activity host) : base(host, Tr.S(Resource.String.settings_title))
    {
        Cards.AddView(Skin.Section(Tr.S(Resource.String.sec_playback)));
        _resume = new ToggleSwitch(host);
        _resume.Toggled += on => { Hub.Settings.ResumePosition = on; Hub.SaveSession(); };
        AddCard().AddView(TitleRow(Tr.S(Resource.String.resume), Tr.S(Resource.String.resume_desc), _resume));
        _autoPlay = new ToggleSwitch(host);
        _autoPlay.Toggled += on => { Hub.Settings.AutoPlay = on; Hub.SaveSession(); };
        AddCard().AddView(TitleRow(Tr.S(Resource.String.autoplay), Tr.S(Resource.String.autoplay_desc), _autoPlay));

        // ── что между треками ───────────────────────────────────────────────────
        var join = AddCard();
        join.AddView(TitleRow(Tr.S(Resource.String.join_title), null, null));
        _join = new DarkCombo(host);
        _join.SelectionChanged += i => { Hub.Settings.Join = (JoinMode)i; Hub.ApplyJoin(); ShowJoin(); };
        join.AddView(_join, Top(12, Skin.Dp(36)));
        _joinHint = Skin.CardText("", 11, unchecked((int)0x99FFFFFF));
        join.AddView(_joinHint, Top(8));
        _crossfadeBody = Skin.Column();
        _crossfadeBody.AddView(ValueRow(Tr.S(Resource.String.join_length), out _crossfadeText));
        _crossfade = new TrackSlider(host, 1, 15) { Step = 1 };
        _crossfade.Changing += v =>
        {
            if (_joinSyncing) return;
            Hub.Settings.CrossfadeSeconds = (int)Math.Round(v);
            _crossfadeText.Text = Tr.F(Resource.String.join_seconds, Hub.Settings.CrossfadeSeconds);
        };
        _crossfade.Committed += _ => { if (!_joinSyncing) Hub.ApplyJoin(); };
        _crossfadeBody.AddView(_crossfade, Top(4));
        _albums = new ToggleSwitch(host);
        _albums.Toggled += on => { Hub.Settings.AlbumsGapless = on; Hub.ApplyJoin(); };
        _crossfadeBody.AddView(TitleRow(Tr.S(Resource.String.join_albums), Tr.S(Resource.String.join_albums_hint), _albums), Top(10));
        join.AddView(_crossfadeBody, Top(12));

        var output = AddCard();
        output.AddView(TitleRow(Tr.S(Resource.String.output), null, null));
        _output = Skin.CardText("");
        output.AddView(_output, Top(6));

        Cards.AddView(Skin.Section(Tr.S(Resource.String.sec_screen)));
        var themes = AddCard();
        themes.AddView(TitleRow(Tr.S(Resource.String.themes_title), Tr.S(Resource.String.themes_desc),
                                new IconView(host, Icon.Chevron, unchecked((int)0x66FFFFFF))));
        themes.Background = Skin.Pressable(Skin.Round(Skin.CardBg, 14, 1, Skin.CardBorder), Skin.Round(unchecked((int)0x1FFFFFFF), 14, 1, Skin.AccentA(0x66)));
        themes.Clickable = true;
        themes.Click += (_, _) => ThemesRequested?.Invoke();

        Cards.AddView(Skin.Section(Tr.S(Resource.String.sec_library)));
        _tags = new ToggleSwitch(host);
        _tags.Toggled += on => { Hub.Settings.ScanTags = on; Hub.SaveSession(); };
        AddCard().AddView(TitleRow(Tr.S(Resource.String.read_tags), Tr.S(Resource.String.read_tags_desc), _tags));

        var visible = AddCard();
        var visibleRow = Skin.Row2();
        var visibleText = Skin.Column();
        visibleText.AddView(Skin.CardTitle(Tr.S(Resource.String.visible_folders)));
        _visibleInfo = Skin.CardText("");
        _visibleInfo.SetPadding(0, Skin.Dp(3), 0, 0);
        visibleText.AddView(_visibleInfo);
        visibleRow.AddView(visibleText, Skin.Lp(0, -2, 1f));
        visibleRow.AddView(new IconView(host, Icon.Chevron, unchecked((int)0x66FFFFFF)), Skin.Lp(Skin.Dp(16), Skin.Dp(16)));
        visible.AddView(visibleRow);
        visible.Background = Skin.Pressable(Skin.Round(Skin.CardBg, 14, 1, Skin.CardBorder),
                                            Skin.Round(unchecked((int)0x1FFFFFFF), 14, 1, Skin.AccentA(0x66)));
        visible.Clickable = true;
        visible.Click += (_, _) => FoldersRequested?.Invoke();

        var library = AddCard();
        library.AddView(TitleRow(Tr.S(Resource.String.music_folders), Tr.S(Resource.String.music_folders_desc), null));
        _folders = Skin.Column();
        library.AddView(_folders, Top(8));
        _libraryInfo = Skin.CardText("", 11, unchecked((int)0x61FFFFFF));
        library.AddView(_libraryInfo, Top(8));
        var libButtons = Skin.Row2();
        var add = Skin.CardButton(Tr.S(Resource.String.add_folder), () => AddFolderRequested?.Invoke());
        libButtons.AddView(add);
        var rescan = Skin.CardButton(Tr.S(Resource.String.rescan), () => RescanRequested?.Invoke());
        var rescanLp = Skin.Lp(-2, -2);
        rescanLp.LeftMargin = Skin.Dp(8);
        libButtons.AddView(rescan, rescanLp);
        library.AddView(libButtons, Top(12));
        var clear = Skin.CardButton(Tr.S(Resource.String.clear_library), () =>
        {
            Hub.ClearLibrary();
            OnShowing();
        });
        var clearLp = Top(8);
        clearLp.Width = -2;
        library.AddView(clear, clearLp);

        Cards.AddView(Skin.Section(Tr.S(Resource.String.sec_experiments)));
        _shake = new ToggleSwitch(host);
        _shake.Toggled += on => Hub.SetShake(on);
        AddCard().AddView(TitleRow(Tr.S(Resource.String.shake_title), Tr.S(Resource.String.shake_desc), _shake));
        _reels = new ToggleSwitch(host);
        _reels.Toggled += on => Hub.SetReelTouch(on);
        AddCard().AddView(TitleRow(Tr.S(Resource.String.reel_title), Tr.S(Resource.String.reel_desc), _reels));

        Cards.AddView(Skin.Section(Tr.S(Resource.String.sec_language)));
        var languageCard = AddCard();
        var languageRow = Skin.Row2();
        languageRow.AddView(Skin.CardTitle(Tr.S(Resource.String.language)), Skin.Lp(0, -2, 1f));
        _language = new DarkCombo(host);
        _language.SelectionChanged += i =>
        {
            string tag = i <= 0 ? "" : Tr.Languages[i - 1].Tag;
            // смена языка пересоздаёт экран — даём списку закрыться
            _language.PostDelayed(() => LanguageChanged?.Invoke(tag), 120);
        };
        languageRow.AddView(_language, Skin.Lp(Skin.Dp(190), Skin.Dp(36)));
        languageCard.AddView(languageRow);

        Cards.AddView(Skin.Section(Tr.S(Resource.String.sec_about)));
        var about = AddCard();
        about.AddView(TitleRow("HODITMAN", null, null));
        var aboutText = Skin.CardText(Tr.S(Resource.String.about_text));
        about.AddView(aboutText, Top(6));
    }

    public void Refresh() { if (Visible) OnShowing(); }

    private void ShowJoin()
    {
        var mode = Hub.Settings.Join;
        _joinHint.Text = Tr.S(mode switch
        {
            JoinMode.Off => Resource.String.join_off_hint,
            JoinMode.Gapless => Resource.String.join_gapless_hint,
            _ => Resource.String.join_crossfade_hint
        });
        _crossfadeBody.Visibility = mode == JoinMode.Crossfade ? ViewStates.Visible : ViewStates.Gone;
    }

    protected override void OnShowing()
    {
        var s = Hub.Settings;
        _joinSyncing = true;
        _join.SetItems(new[] { Tr.S(Resource.String.join_off), Tr.S(Resource.String.join_gapless), Tr.S(Resource.String.join_crossfade) }, (int)s.Join);
        _crossfade.Value = s.CrossfadeSeconds;
        _crossfadeText.Text = Tr.F(Resource.String.join_seconds, s.CrossfadeSeconds);
        _albums.Checked = s.AlbumsGapless;
        _joinSyncing = false;
        ShowJoin();
        var names = new List<string> { Tr.S(Resource.String.language_system) };
        names.AddRange(Tr.Languages.Select(l => l.Name));
        int current = Array.FindIndex(Tr.Languages, l => l.Tag == Tr.Language);
        _language.SetItems(names, current < 0 ? 0 : current + 1);
        _resume.Checked = s.ResumePosition;
        _autoPlay.Checked = s.AutoPlay;
        _shake.Checked = s.ShakeChews;
        _reels.Checked = s.ReelTouch;
        _tags.Checked = s.ScanTags;
        _output.Text = Hub.Engine.HasTrack
            ? Tr.F(Resource.String.output_playing, Hub.Engine.OutputDescription)
            : Tr.S(Resource.String.output_idle);

        _folders.RemoveAllViews();
        foreach (var tree in Hub.LibraryTrees.ToList())
        {
            var row = Skin.Row2();
            row.SetPadding(0, Skin.Dp(4), 0, Skin.Dp(4));
            var name = Skin.Label(TreeName(tree), 13.5f, Skin.Text);
            name.SetSingleLine(true);
            name.Ellipsize = Android.Text.TextUtils.TruncateAt.Middle;
            row.AddView(name, Skin.Lp(0, -2, 1f));
            var remove = new IconButton(Host, Icon.Close, unchecked((int)0x99FFFFFF));
            remove.Clicked += () => { Hub.RemoveFolder(tree); OnShowing(); };
            row.AddView(remove, Skin.Lp(Skin.Dp(34), Skin.Dp(34)));
            _folders.AddView(row);
        }
        if (Hub.LibraryTrees.Count == 0)
            _folders.AddView(Skin.CardText(Tr.S(Resource.String.no_own_folders)));
        int hiddenFolders = Hub.HiddenFolders.Count;
        _visibleInfo.Text = hiddenFolders == 0
            ? Tr.S(Resource.String.visible_all)
            : Tr.F(Resource.String.visible_hidden, hiddenFolders);
        _libraryInfo.Text = Hub.IsScanning ? Tr.S(Resource.String.status_scanning) : Tr.F(Resource.String.status_library_count, Tr.Tracks(Hub.Library.Count));
    }

    /// <summary>content://…/tree/primary%3AMusic → «Music».</summary>
    private static string TreeName(string tree)
    {
        try
        {
            var uri = Android.Net.Uri.Parse(tree);
            string? id = uri?.LastPathSegment;
            if (string.IsNullOrEmpty(id)) return tree;
            int colon = id.IndexOf(':');
            string path = colon >= 0 ? id[(colon + 1)..] : id;
            return path.Length == 0 ? Tr.S(Resource.String.internal_storage) : path;
        }
        catch (Exception) { return tree; }
    }
}
