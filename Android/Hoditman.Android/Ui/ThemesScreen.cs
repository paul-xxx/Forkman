using System;
using Android.App;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Hoditman.Core.Cassette;
using Hoditman.Core.Library;

namespace Hoditman.Droid.Ui;

/// <summary>Настройки → Темы: вкладка «Визуализатор» (серии кассет) и вкладка «Плеер» (цвет акцента).</summary>
public sealed class ThemesScreen : PageScreen
{
    /// <summary>Смена цвета пересоздаёт экран: после неё снова открыть «Темы» на вкладке «Плеер».</summary>
    public static bool Reopen { get; set; }

    private readonly TextView[] _tabs = new TextView[2];
    private readonly View[] _lines = new View[2];
    private readonly LinearLayout _visualizer, _player;
    private readonly TextView[] _makers = new TextView[Enum.GetValues<CassetteMaker>().Length];
    private readonly HorizontalScrollView _makerRow;
    private readonly CassetteShowcase _show;
    private readonly LinearLayout _dots;
    private readonly TextView _name, _place, _take, _how;
    private CassetteMaker _maker;                   // серия на витрине, не обязательно выбранная
    private CassetteKind[] _kinds = Array.Empty<CassetteKind>();
    private int _front;
    private readonly ToggleSwitch _open, _pin;

    public event Action? CassetteChanged;
    public event Action? AccentChanged;

    public ThemesScreen(Activity host) : base(host, Tr.S(Resource.String.themes_title))
    {
        var tabs = Skin.Row2();
        int[] names = { Resource.String.theme_visualizer, Resource.String.theme_player };
        for (int i = 0; i < 2; i++)
        {
            int index = i;
            var cell = Skin.Column();
            _tabs[i] = Skin.Label(Tr.S(names[i]), 14.5f, Skin.Text);
            _tabs[i].SetPadding(0, Skin.Dp(10), 0, Skin.Dp(8));
            cell.AddView(_tabs[i], Skin.Lp(-2, -2));
            _lines[i] = new View(host) { Background = Skin.Round(Skin.Accent, 1) };
            cell.AddView(_lines[i], Skin.Lp(-1, Skin.Dp(2)));
            cell.Clickable = true;
            cell.Click += (_, _) => ShowTab(index);
            var lp = Skin.Lp(-2, -2);
            lp.RightMargin = Skin.Dp(24);
            tabs.AddView(cell, lp);
        }
        var tabsLp = Skin.Lp(-1, -2);
        tabsLp.SetMargins(Skin.Dp(4), 0, 0, Skin.Dp(12));
        Cards.AddView(tabs, tabsLp);

        // ── визуализатор ───────────────────────────────────────────────────────
        _visualizer = Skin.Column();
        Cards.AddView(_visualizer, Skin.Lp(-1, -2));
        // витрина шире карточек, до самых краёв экрана
        Cards.SetClipToPadding(false);
        Cards.SetClipChildren(false);
        _visualizer.SetClipChildren(false);
        var kinds = Skin.Row2();
        kinds.AddView(Chip(Tr.S(Resource.String.visual_cassette), true));
        foreach (string later in new[] { Tr.S(Resource.String.visual_vinyl), "Milkdrop 2" })
        {
            var chip = Chip(later + "  ·  " + Tr.S(Resource.String.visual_soon), false);
            chip.Alpha = 0.5f;
            kinds.AddView(chip);
        }
        _visualizer.AddView(Wide(kinds), Edge(0));
        var makers = Skin.Row2();
        foreach (var maker in Enum.GetValues<CassetteMaker>())
        {
            var chip = Chip(CassetteChoice.Name(maker), false);
            chip.Clickable = true;
            chip.Click += (_, _) => Open(maker, 0);
            _makers[(int)maker] = chip;
            makers.AddView(chip);
        }
        _makerRow = Wide(makers);
        _visualizer.AddView(_makerRow, Edge(10));

        _show = new CassetteShowcase(host);
        _show.Turned += index => { _front = index; ShowFront(); };
        _show.Picked += Take;
        _visualizer.AddView(_show, Edge(0));
        _name = Skin.Label("", 18, Skin.Text, Skin.Medium);
        _name.Gravity = GravityFlags.Center;
        _visualizer.AddView(_name, Skin.Lp(-1, -2));
        _place = Skin.CardText("", 13);
        _place.Gravity = GravityFlags.Center;
        _visualizer.AddView(_place, Top(2));
        _dots = Skin.Row2();
        _dots.SetGravity(GravityFlags.Center);
        _visualizer.AddView(_dots, Top(10, Skin.Dp(6)));
        _take = Skin.Label("", 14.5f, Skin.Text, Skin.Medium);
        _take.Gravity = GravityFlags.Center;
        _take.SetPadding(Skin.Dp(30), Skin.Dp(11), Skin.Dp(30), Skin.Dp(11));
        _take.Clickable = true;
        _take.Click += (_, _) => Take();
        var takeLp = Skin.Lp(-2, -2);
        takeLp.Gravity = GravityFlags.CenterHorizontal;
        takeLp.TopMargin = Skin.Dp(16);
        _visualizer.AddView(_take, takeLp);

        _pin = new ToggleSwitch(host);
        _pin.Toggled += on => { if (on) Choose(_maker, _kinds[_front]); else Choose(Hub.Settings.CassetteMaker, null); };
        var pin = Skin.Card();
        pin.AddView(TitleRow(Tr.S(Resource.String.cassette_pin), null, _pin));
        _how = Skin.CardText("");
        pin.AddView(_how, Top(6));
        _visualizer.AddView(pin, Top(18));
        // кому спасибо за картинки
        var credit = Skin.Column();
        credit.SetGravity(GravityFlags.CenterHorizontal);
        var thanks = Skin.CardText(Tr.S(Resource.String.cassette_credit), 12, unchecked((int)0x99FFFFFF));
        thanks.Gravity = GravityFlags.Center;
        credit.AddView(thanks, Skin.Lp(-1, -2));
        var site = Skin.Label("Project C-90  ·  c-90.org", 14, Skin.Accent, Skin.Medium);
        site.Gravity = GravityFlags.Center;
        site.SetPadding(Skin.Dp(12), Skin.Dp(8), Skin.Dp(12), Skin.Dp(8));
        site.Clickable = true;
        site.Click += (_, _) =>
        {
            try { host.StartActivity(new Android.Content.Intent(Android.Content.Intent.ActionView, Android.Net.Uri.Parse("http://www.c-90.org/catalogue/tapes"))); }
            catch (Android.Content.ActivityNotFoundException) { }
        };
        credit.AddView(site, Skin.Lp(-1, -2));
        _open = new ToggleSwitch(host);
        _open.Toggled += on => { Hub.Settings.StartOnCassette = on; Hub.SaveSession(); };
        var open = Skin.Card();
        open.AddView(TitleRow(Tr.S(Resource.String.open_cassette), Tr.S(Resource.String.open_cassette_desc), _open));
        _visualizer.AddView(open, Top(12));
        _visualizer.AddView(credit, Top(18));

        // ── плеер ──────────────────────────────────────────────────────────────
        _player = Skin.Column();
        Cards.AddView(_player, Skin.Lp(-1, -2));
        var accent = Skin.Card();
        accent.AddView(TitleRow(Tr.S(Resource.String.theme_accent), Tr.S(Resource.String.theme_accent_desc), null));
        var swatches = Skin.Row2();
        foreach (var (key, rgb) in AccentTheme.All)
        {
            bool current = (rgb & 0xFFFFFF) == (Skin.Accent & 0xFFFFFF);
            var ring = new FrameLayout(host) { Clickable = true };
            if (current) ring.Background = Skin.Round(0, 21, 2, Skin.Text);
            var dot = new View(host) { Background = Skin.Round(unchecked((int)(0xFF000000 | rgb)), 16) };
            ring.AddView(dot, new FrameLayout.LayoutParams(Skin.Dp(32), Skin.Dp(32), GravityFlags.Center));
            ring.Click += (_, _) =>
            {
                if (current) return;
                Hub.Settings.Accent = key;
                Hub.SaveSession();
                Reopen = true;
                AccentChanged?.Invoke();
            };
            var lp = Skin.Lp(Skin.Dp(42), Skin.Dp(42));
            lp.RightMargin = Skin.Dp(8);
            swatches.AddView(ring, lp);
        }
        accent.AddView(swatches, Top(14));
        _player.AddView(accent, Skin.Lp(-1, -2));
        ShowTab(0);
    }

    private static TextView Chip(string text, bool on)
    {
        var chip = Skin.Label(text, 13.5f, Skin.Text);
        chip.SetPadding(Skin.Dp(15), Skin.Dp(8), Skin.Dp(15), Skin.Dp(8));
        Mark(chip, on);
        var lp = Skin.Lp(-2, -2);
        lp.RightMargin = Skin.Dp(8);
        chip.LayoutParameters = lp;
        return chip;
    }

    private static void Mark(TextView chip, bool on)
    {
        chip.Background = Skin.Round(on ? Skin.AccentA(0x30) : Skin.PillBg, 18, 1, on ? Skin.Accent : Skin.PillBorder);
        chip.SetTextColor(new Color(on ? Skin.Text : unchecked((int)0xC0FFFFFF)));
    }

    /// <summary>Ряд вкладок, который уезжает вбок за край экрана.</summary>
    private HorizontalScrollView Wide(View row)
    {
        var scroll = new HorizontalScrollView(Host) { HorizontalScrollBarEnabled = false };
        scroll.SetClipToPadding(false);
        scroll.SetPadding(Skin.Dp(16), 0, Skin.Dp(8), 0);
        scroll.AddView(row, new FrameLayout.LayoutParams(-2, -2));
        return scroll;
    }

    private static LinearLayout.LayoutParams Edge(int top)
    {
        var lp = Top(top);
        lp.LeftMargin = lp.RightMargin = -Skin.Dp(16);
        return lp;
    }

    private void Choose(CassetteMaker maker, CassetteKind? pinned)
    {
        Hub.SetCassette(maker, pinned);
        ShowFront();
        CassetteChanged?.Invoke();
    }

    /// <summary>«Выбрать»: одна на все файлы или вся серия, по качеству файла.</summary>
    private void Take() => Choose(_maker, _pin.Checked ? _kinds[_front] : null);

    private void Open(CassetteMaker maker, int front)
    {
        _maker = maker;
        _kinds = CassetteChoice.Series(maker);
        _front = Math.Clamp(front, 0, _kinds.Length - 1);
        _dots.RemoveAllViews();
        foreach (var _ in _kinds) _dots.AddView(new View(Host));
        for (int i = 0; i < _makers.Length; i++) Mark(_makers[i], i == (int)maker);
        var chip = _makers[(int)maker];
        _makerRow.Post(() => _makerRow.SmoothScrollTo(chip.Left - (_makerRow.Width - chip.Width) / 2, 0));
        _show.Show(_kinds, _front);
        ShowFront();
    }

    private void ShowFront()
    {
        if (_kinds.Length == 0) return;
        var kind = _kinds[_front];
        var pinned = CassetteChoice.Pinned;
        string maker = CassetteChoice.Name(_maker);
        _name.Text = CassetteChoice.Title(kind);
        _show.ContentDescription = maker + " " + _name.Text;
        _place.Text = $"{maker} · {_front + 1} / {_kinds.Length}";
        for (int i = 0; i < _dots.ChildCount; i++)
        {
            var dot = _dots.GetChildAt(i)!;
            dot.Background = Skin.Round(i == _front ? Skin.Accent : 0x40FFFFFF, 3);
            var lp = Skin.Lp(Skin.Dp(i == _front ? 14 : 5), Skin.Dp(5));
            lp.LeftMargin = lp.RightMargin = Skin.Dp(2.5f);
            dot.LayoutParameters = lp;
        }
        bool taken = pinned is { } one ? one == kind : _maker == Hub.Settings.CassetteMaker;
        string word = Tr.S(taken ? Resource.String.visual_chosen : Resource.String.visual_choose);
        _take.Text = pinned is null ? word + " · " + maker : word;            // без закрепления выбирается вся серия
        _take.SetTextColor(new Color(taken ? Skin.Text : unchecked((int)0xFF17130A)));
        _take.Background = taken ? Skin.Round(0x1FFFFFFF, 21) : Skin.Pressable(Skin.Round(Skin.Accent, 21), Skin.Round(Skin.AccentA(0xB0), 21));
        _how.Text = Tr.S(pinned is null ? Resource.String.cassette_maker_desc : Resource.String.cassette_pin_desc);
    }

    public void ShowTab(int tab)
    {
        for (int i = 0; i < 2; i++)
        {
            _tabs[i].SetTextColor(new Color(i == tab ? Skin.Text : unchecked((int)0x80FFFFFF)));
            _lines[i].Alpha = i == tab ? 1f : 0f;
        }
        _visualizer.Visibility = tab == 0 ? ViewStates.Visible : ViewStates.Gone;
        _player.Visibility = tab == 1 ? ViewStates.Visible : ViewStates.Gone;
    }

    protected override void OnShowing()
    {
        _open.Checked = Hub.Settings.StartOnCassette;
        _pin.Checked = CassetteChoice.Pinned is not null;
        var maker = Hub.Settings.CassetteMaker;
        var kind = CassetteChoice.Pinned ?? CassetteChoice.Dress(Hub.Current?.Cassette ?? CassetteKind.Ucx, maker);
        Open(maker, Array.IndexOf(CassetteChoice.Series(maker), kind));
    }

    public override void Hide()
    {
        base.Hide();
        _show.PostDelayed(() => { if (!Visible) _show.Clear(); }, 400);
    }
}
