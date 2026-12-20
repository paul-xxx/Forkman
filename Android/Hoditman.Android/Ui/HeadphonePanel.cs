using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Hoditman.Core.Sound;
using Hoditman.Droid.Core;

namespace Hoditman.Droid.Ui;

/// <summary>Каталог OPRA: читается один раз и в фоне.</summary>
public static class HeadphoneCatalog
{
    private static readonly Lazy<Task<HeadphoneDatabase?>> Database = new(() => Task.Run(() =>
    {
        try
        {
            using var s = Assets.Open("opra/headphones.bin");
            return s is null ? null : HeadphoneDatabase.Load(s);
        }
        catch (Exception ex) { Files.Log("headphones: " + ex.Message); return null; }
    }));

    public static Task<HeadphoneDatabase?> LoadAsync() => Database.Value;

    public static void OpenProject(Context context)
    {
        try { context.StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(HeadphoneDatabase.ProjectUrl))); }
        catch (Exception) { /* нет браузера — не страшно */ }
    }
}

/// <summary>Выбор наушников поверх настроек звука: поиск, список, внизу — чей это каталог.</summary>
public sealed class HeadphonePanel
{
    private readonly Activity _host;
    private readonly EditText _query;
    private readonly TextView _count, _nothing;
    private readonly ListView _list;
    private readonly ModelAdapter _adapter;
    private HeadphoneDatabase? _db;

    public LinearLayout Root { get; }
    public bool Visible => Root.Visibility == ViewStates.Visible;
    public event Action<HeadphoneModel>? Picked;

    public HeadphonePanel(Activity host)
    {
        _host = host;
        Root = Skin.Column();
        Root.Visibility = ViewStates.Gone;
        Root.Clickable = true;
        Root.Background = new GradientDrawable(GradientDrawable.Orientation.TopBottom!,
            new[] { unchecked((int)0xFF1E1E1E), unchecked((int)0xFF050505) });

        var header = new FrameLayout(host);
        var titleLp = new FrameLayout.LayoutParams(-2, -2, GravityFlags.Left | GravityFlags.CenterVertical) { LeftMargin = Skin.Dp(20) };
        header.AddView(Skin.Title(Tr.S(Resource.String.hp_choose)), titleLp);
        var close = new IconButton(host, Icon.Close);
        close.Clicked += Hide;
        header.AddView(close, new FrameLayout.LayoutParams(Skin.Dp(40), Skin.Dp(40), GravityFlags.Right | GravityFlags.CenterVertical) { RightMargin = Skin.Dp(8) });
        Root.AddView(header, Skin.Lp(-1, Skin.Dp(56)));

        var bar = Skin.Row2();
        bar.Background = Skin.Round(unchecked((int)0x1AFFFFFF), 10);
        bar.SetPadding(Skin.Dp(14), 0, Skin.Dp(14), 0);
        _query = new EditText(host) { Hint = Tr.S(Resource.String.hp_search), Background = null };
        _query.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
        _query.SetTextColor(new Color(Skin.Text));
        _query.SetHintTextColor(new Color(unchecked((int)0x66FFFFFF)));
        _query.SetSingleLine(true);
        _query.ImeOptions = ImeAction.Search;
        _query.SetPadding(0, 0, 0, 0);
        _query.TextChanged += (_, _) => { if (_db is not null) Refresh(null); };
        _query.EditorAction += (_, e) => { HideKeyboard(); e.Handled = true; };
        bar.AddView(_query, Skin.Lp(0, -1, 1f));
        _count = Skin.CardText("");
        bar.AddView(_count);
        var barLp = Skin.Lp(-1, Skin.Dp(42));
        barLp.SetMargins(Skin.Dp(16), Skin.Dp(4), Skin.Dp(16), Skin.Dp(8));
        Root.AddView(bar, barLp);

        var middle = new FrameLayout(host);
        _adapter = new ModelAdapter();
        _list = new ListView(host) { Divider = null, DividerHeight = 0, Adapter = _adapter, FastScrollEnabled = true, VerticalScrollBarEnabled = false };
        _list.ItemClick += (_, e) =>
        {
            var model = _adapter.Items[e.Position];
            Hide();
            Picked?.Invoke(model);
        };
        _list.ScrollStateChanged += (_, e) => { if (e.ScrollState == ScrollState.TouchScroll) HideKeyboard(); };
        middle.AddView(_list, new FrameLayout.LayoutParams(-1, -1));
        _nothing = Skin.Label(Tr.S(Resource.String.nothing_found), 14, Skin.Text2);
        _nothing.Visibility = ViewStates.Gone;
        middle.AddView(_nothing, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Center));
        Root.AddView(middle, Skin.Lp(-1, 0, 1f));

        // атрибуция каталога: логотип, что это, ссылка (просьба проекта OPRA)
        Root.AddView(Skin.Divider());
        var about = Skin.Row2();
        about.SetGravity(GravityFlags.CenterVertical);
        about.SetPadding(Skin.Dp(20), Skin.Dp(12), Skin.Dp(20), Skin.Dp(14));
        var logo = new ImageView(host);
        logo.SetScaleType(ImageView.ScaleType.FitCenter);
        using (var s = Assets.Open("opra/opra_logo.png"))
            if (s is not null) logo.SetImageBitmap(BitmapFactory.DecodeStream(s));
        logo.SetColorFilter(new Color(unchecked((int)0xE6FFFFFF)), PorterDuff.Mode.SrcIn!);   // логотип чёрный, фон тёмный
        about.AddView(logo, Skin.Lp(Skin.Dp(72), Skin.Dp(30)));
        var words = Skin.Column();
        words.AddView(Skin.CardText(Tr.S(Resource.String.hp_about), 11.5f));
        words.AddView(Skin.CardText("github.com/opra-project/OPRA", 11.5f, Skin.Accent));
        var wordsLp = Skin.Lp(0, -2, 1f);
        wordsLp.LeftMargin = Skin.Dp(16);
        about.AddView(words, wordsLp);
        about.Clickable = true;
        about.Click += (_, _) => HeadphoneCatalog.OpenProject(host);
        Root.AddView(about, Skin.Lp(-1, -2));
    }

    public void ApplyInsets(int top, int bottom) => Root.SetPadding(0, top, 0, bottom);

    public async void Show(string? current)
    {
        _query.Text = "";
        Root.Visibility = ViewStates.Visible;
        Root.BringToFront();
        Root.Alpha = 0f;
        Root.TranslationY = Skin.Dp(60);
        Root.Animate()!.Alpha(1f).TranslationY(0f).SetDuration(260)
            .SetInterpolator(new Android.Views.Animations.DecelerateInterpolator(2f))!.Start();
        _db = await HeadphoneCatalog.LoadAsync();
        Refresh(current);
    }

    public void Hide()
    {
        HideKeyboard();
        Root.Animate()!.Alpha(0f).TranslationY(Skin.Dp(40)).SetDuration(180)
            .WithEndAction(new Java.Lang.Runnable(() => Root.Visibility = ViewStates.Gone))!.Start();
    }

    private void HideKeyboard()
    {
        (_host.GetSystemService(Context.InputMethodService) as InputMethodManager)?.HideSoftInputFromWindow(_query.WindowToken, HideSoftInputFlags.None);
        _query.ClearFocus();
    }

    private void Refresh(string? current)
    {
        _adapter.Items = _db?.Search(_query.Text) ?? Array.Empty<HeadphoneModel>();
        _adapter.Current = current ?? _adapter.Current;
        _adapter.NotifyDataSetChanged();
        _count.Text = _adapter.Items.Count.ToString("N0");
        _nothing.Visibility = _adapter.Items.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        int at = 0;
        if (current is not null)
            for (int i = 0; i < _adapter.Items.Count; i++) if (_adapter.Items[i].Name == current) { at = Math.Max(0, i - 3); break; }
        _list.SetSelection(at);
    }

    private sealed class ModelAdapter : BaseAdapter
    {
        public IReadOnlyList<HeadphoneModel> Items = Array.Empty<HeadphoneModel>();
        public string? Current;
        public override int Count => Items.Count;
        public override Java.Lang.Object? GetItem(int position) => null;
        public override long GetItemId(int position) => position;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            if (convertView is not TextView row)
            {
                row = Skin.Label("", 14.5f, Skin.Text);
                row.SetSingleLine(true);
                row.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
                row.Gravity = GravityFlags.CenterVertical;
                row.SetPadding(Skin.Dp(20), 0, Skin.Dp(28), 0);
                row.LayoutParameters = new AbsListView.LayoutParams(-1, Skin.Dp(46));
            }
            row.Text = Items[position].Name;
            row.SetTextColor(new Color(Items[position].Name == Current ? Skin.Accent : Skin.Text));
            return row;
        }
    }
}

/// <summary>АЧХ коррекции: сетка 0 / ±10 дБ, высота ±15 дБ, 20 Гц…20 кГц.</summary>
public sealed class ResponseView : View
{
    private static readonly double[] Frequencies = Enumerable.Range(0, 161).Select(i => 20 * Math.Pow(1000, i / 160.0)).ToArray();
    private readonly Paint _faint = Skin.Stroke(unchecked((int)0x1AFFFFFF), 1f);
    private readonly Paint _zero = Skin.Stroke(unchecked((int)0x4DFFFFFF), 1f);
    private readonly Paint _line = Skin.Stroke(Skin.Accent, 2f);
    private readonly Paint _fill = Skin.Fill(unchecked((int)0x2EC0A565));
    private double[] _values = Array.Empty<double>();

    public ResponseView(Context context) : base(context) => _line.StrokeJoin = Paint.Join.Round;

    public HeadphoneProfile? Profile
    {
        set { _values = value is null ? Array.Empty<double>() : HeadphoneEq.Shape(value, Frequencies); Invalidate(); }
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float w = Width, h = Height;
        float Y(double db) => Math.Clamp((float)(h / 2 - db / 30 * (h - Skin.Dp(4))), 1f, h - 1f);
        foreach (int db in new[] { 10, 0, -10 }) canvas.DrawLine(0, Y(db), w, Y(db), db == 0 ? _zero : _faint);
        foreach (double f in new[] { 100.0, 1000, 10000 })
        {
            float x = (float)(w * Math.Log(f / 20) / Math.Log(1000));
            canvas.DrawLine(x, 0, x, h, _faint);
        }
        if (_values.Length == 0) return;
        using var line = new Android.Graphics.Path();
        for (int i = 0; i < _values.Length; i++)
        {
            float x = w * i / (_values.Length - 1);
            if (i == 0) line.MoveTo(x, Y(_values[i])); else line.LineTo(x, Y(_values[i]));
        }
        using var fill = new Android.Graphics.Path(line);
        fill.LineTo(w, h / 2);
        fill.LineTo(0, h / 2);
        fill.Close();
        canvas.DrawPath(fill, _fill);
        canvas.DrawPath(line, _line);
    }
}
