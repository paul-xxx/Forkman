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
    private readonly View[] _makers = new View[2];
    private readonly ToggleSwitch _open;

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
        _visualizer.AddView(Skin.CardText(Tr.S(Resource.String.cassette_maker_desc)), Skin.Lp(-1, -2));
        AddMaker(host, CassetteMaker.Suka, "SUKA", CassetteKind.Chf, CassetteKind.Ahf, CassetteKind.UcxS, CassetteKind.Metal);
        AddMaker(host, CassetteMaker.Basf, "BASF", CassetteKind.BasfSuper, CassetteKind.BasfChrome, CassetteKind.BasfReference, CassetteKind.BasfMetal);
        _open = new ToggleSwitch(host);
        _open.Toggled += on => { Hub.Settings.StartOnCassette = on; Hub.SaveSession(); };
        var open = Skin.Card();
        open.AddView(TitleRow(Tr.S(Resource.String.open_cassette), Tr.S(Resource.String.open_cassette_desc), _open));
        _visualizer.AddView(open, Top(12));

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

    private void AddMaker(Activity host, CassetteMaker maker, string name, params CassetteKind[] kinds)
    {
        var card = Skin.Card();
        card.AddView(Skin.CardTitle(name));
        for (int row = 0; row < 2; row++)
        {
            var line = Skin.Row2();
            for (int i = 0; i < 2; i++)
            {
                var image = new CassetteThumb(host, kinds[row * 2 + i]);
                var lp = Skin.Lp(0, -2, 1f);
                if (i == 0) lp.RightMargin = Skin.Dp(8);
                line.AddView(image, lp);
            }
            card.AddView(line, Top(8));
        }
        card.Clickable = true;
        card.Click += (_, _) =>
        {
            Hub.SetCassetteMaker(maker);
            ShowMaker();
            CassetteChanged?.Invoke();
        };
        _makers[(int)maker] = card;
        _visualizer.AddView(card, Top(12));
    }

    private void ShowMaker()
    {
        for (int i = 0; i < _makers.Length; i++)
        {
            bool on = i == (int)Hub.Settings.CassetteMaker;
            _makers[i].Background = Skin.Round(on ? Skin.AccentA(0x1F) : Skin.CardBg, 14, on ? 2 : 1, on ? Skin.Accent : Skin.CardBorder);
        }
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
        ShowMaker();
    }

    /// <summary>Кассета лёжа: картинка 720×1280 повёрнута, без чёрных полей.</summary>
    private sealed class CassetteThumb : View
    {
        private readonly Bitmap? _picture;
        private readonly Paint _paint = new(PaintFlags.FilterBitmap | PaintFlags.AntiAlias);

        public CassetteThumb(Android.Content.Context context, CassetteKind kind) : base(context)
        {
            // превью мелкое: полная картинка в памяти не нужна
            using var stream = Assets.Open("cassette/pictures/" + CassetteChoice.FileName(kind) + ".jpg");
            if (stream is not null) _picture = BitmapFactory.DecodeStream(stream, null, new BitmapFactory.Options { InSampleSize = 2 });
        }

        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            int w = MeasureSpec.GetSize(widthMeasureSpec);
            SetMeasuredDimension(w, w * 720 / 1148);
        }

        protected override void OnDraw(Canvas canvas)
        {
            if (_picture is null || Height == 0) return;
            canvas.Translate(Width, 0);
            canvas.Rotate(90);                                  // теперь x — вниз, y — влево
            float k = _picture.Height / 1280f;
            var from = new Rect(0, (int)(104 * k), _picture.Width, (int)(1252 * k));
            canvas.DrawBitmap(_picture, from, new RectF(0, 0, Height, Width), _paint);
        }
    }
}
