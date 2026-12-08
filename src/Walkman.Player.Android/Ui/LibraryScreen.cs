using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Walkman.Player.Droid.Core;

using Path = Android.Graphics.Path;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// Экран «Библиотека» — повторяет Windows-плеер по XAML MainWindow.xaml:
/// шапка 56, вкладки с золотой чертой под выбранной, строки 46/14/11.5,
/// круги-аватары у исполнителей, плитки альбомов 1:1, мини-плеер 48 с полосой прогресса.
/// Список — ListView: на телефоне бывает 700+ треков.
/// </summary>
public sealed class LibraryScreen
{
    private static readonly string[] TabNames = { "Треки", "Альбомы", "Исполнители", "Папки", "Избранное" };
    private const int CoverDp = 46;

    private readonly Activity _host;
    private readonly PlayerHub _hub = PlayerHub.Instance;

    private readonly TextView _title;
    private readonly View[] _tabLines = new View[5];
    private readonly TextView[] _tabTexts = new TextView[5];
    private readonly LinearLayout _drillHeader;
    private readonly TextView _drillTitle;
    private readonly TextView _drillSubtitle;
    private readonly ListView _list;
    private readonly LinearLayout _empty;
    private readonly TextView _emptyText;
    private readonly TextView _emptyHint;

    private int _tab;
    private LibraryGroup? _drill;
    private bool _busy;
    private bool _grid;
    private List<LibraryTrack> _tracks = new();
    private List<LibraryGroup> _groups = new();

    public FrameLayout Root { get; }

    public event Action<LibraryTrack>? TrackPicked;
    public event Action? PlayAllRequested;
    public event Action? AddFolderRequested;
    public event Action? SearchRequested;
    public event Action? SettingsRequested;

    public LibraryScreen(Activity host)
    {
        _host = host;

        var column = Skin.Column();
        column.Background = Skin.SceneBackground();

        // ── шапка 56 ──────────────────────────────────────────────────────────
        var bar = Skin.Row2();
        bar.SetPadding(Skin.Dp(20), 0, Skin.Dp(12), 0);
        _title = Skin.Label("Библиотека", 20, Skin.Text, Skin.Medium);
        bar.AddView(_title, Skin.Lp(0, Skin.Dp(56), 1f));

        var search = IconButtons.Plain(host, Glyph.Search, 40, 22, () => SearchRequested?.Invoke());
        bar.AddView(search, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        var plus = IconButtons.Plain(host, Glyph.Plus, 40, 20, () => AddFolderRequested?.Invoke());
        var plusLp = Skin.Lp(Skin.Dp(40), Skin.Dp(40));
        plusLp.LeftMargin = Skin.Dp(2);
        bar.AddView(plus, plusLp);
        var gear = IconButtons.Plain(host, Glyph.Gear, 40, 22, () => SettingsRequested?.Invoke());
        var gearLp = Skin.Lp(Skin.Dp(40), Skin.Dp(40));
        gearLp.LeftMargin = Skin.Dp(2);
        bar.AddView(gear, gearLp);
        column.AddView(bar, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(56)));

        // ── вкладки: текст 14.5 + золотая черта 2 dp под выбранной ─────────────
        var tabsRow = Skin.Row2();
        tabsRow.SetGravity(GravityFlags.Bottom);
        tabsRow.SetPadding(Skin.Dp(20), 0, Skin.Dp(12), 0);
        for (int i = 0; i < TabNames.Length; i++)
        {
            int index = i;
            var cell = Skin.Column();
            var text = Skin.Label(TabNames[i], 14.5f, unchecked((int)0x80FFFFFF), Skin.Regular);
            text.SetSingleLine(true);
            text.SetPadding(0, Skin.Dp(10), 0, Skin.Dp(8));
            text.Gravity = GravityFlags.CenterHorizontal;
            cell.AddView(text, Skin.Lp(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));

            var line = new View(host);
            line.Background = Skin.Round(Skin.Accent, 1);
            line.Visibility = ViewStates.Gone;
            cell.AddView(line, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(2)));

            cell.Clickable = true;
            cell.Click += (_, _) => { _drill = null; _tab = index; Refresh(); };
            _tabTexts[i] = text;
            _tabLines[i] = line;

            var lp = Skin.Lp(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
            lp.RightMargin = Skin.Dp(22);
            tabsRow.AddView(cell, lp);
        }
        var tabsScroll = new HorizontalScrollView(host) { HorizontalScrollBarEnabled = false };
        tabsScroll.AddView(tabsRow, new HorizontalScrollView.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        column.AddView(tabsScroll, Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        var separator = new View(host);
        separator.Background = Skin.Round(unchecked((int)0x1AFFFFFF), 0);
        column.AddView(separator, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Skin.Dp(1))));

        // ── шапка вложенного списка: «‹ Альбом  ▶ Слушать» ────────────────────
        _drillHeader = Skin.Row2();
        _drillHeader.SetPadding(Skin.Dp(8), Skin.Dp(6), Skin.Dp(16), Skin.Dp(2));
        _drillHeader.Visibility = ViewStates.Gone;
        _drillHeader.AddView(IconButtons.Plain(host, Glyph.Back, 40, 20, () => { _drill = null; Refresh(); }),
                             Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        var drillText = Skin.Column();
        _drillTitle = Skin.Label("", 16, Skin.Text, Skin.Regular);
        _drillTitle.SetSingleLine(true);
        _drillTitle.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        _drillSubtitle = Skin.Label("", 11.5f, unchecked((int)0x80FFFFFF));
        _drillSubtitle.SetSingleLine(true);
        drillText.AddView(_drillTitle);
        drillText.AddView(_drillSubtitle);
        var drillLp = Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f);
        drillLp.LeftMargin = Skin.Dp(6);
        drillLp.RightMargin = Skin.Dp(8);
        _drillHeader.AddView(drillText, drillLp);
        _drillHeader.AddView(Skin.Pill("▶  Слушать", () => PlayAllRequested?.Invoke()));
        column.AddView(_drillHeader, Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        // ── список / сетка / пустое состояние ─────────────────────────────────
        _list = new ListView(host)
        {
            Divider = null,
            DividerHeight = 0,
            CacheColorHint = Color.Transparent,
            VerticalScrollBarEnabled = false,
            ItemsCanFocus = false
        };
        _list.SetBackgroundColor(Color.Transparent);
        _list.ItemClick += (_, e) => OnRowClick(e.Position);

        _empty = Skin.Column();
        _empty.SetGravity(GravityFlags.Center);
        _empty.SetPadding(Skin.Dp(30), 0, Skin.Dp(30), 0);
        _emptyText = Skin.Label("Библиотека пуста", 16, Skin.Text, Skin.Light);
        _emptyText.Gravity = GravityFlags.Center;
        _emptyHint = Skin.Label("Добавьте папку с музыкой или перетащите её на окно", 12.5f, unchecked((int)0x80FFFFFF));
        _emptyHint.Gravity = GravityFlags.Center;
        _emptyHint.SetPadding(0, Skin.Dp(8), 0, Skin.Dp(18));
        var addButton = Skin.Pill("+ Папка с музыкой", () => AddFolderRequested?.Invoke());
        addButton.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent,
                                                                   ViewGroup.LayoutParams.WrapContent);
        _empty.AddView(_emptyText);
        _empty.AddView(_emptyHint);
        _empty.AddView(addButton);
        _empty.Visibility = ViewStates.Gone;

        var stage = new FrameLayout(host);
        stage.AddView(_list, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                          ViewGroup.LayoutParams.MatchParent));
        stage.AddView(_empty, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                           ViewGroup.LayoutParams.MatchParent));
        column.AddView(stage, Skin.Lp(ViewGroup.LayoutParams.MatchParent, 0, 1f));

        Root = new FrameLayout(host);
        Root.AddView(column, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                          ViewGroup.LayoutParams.MatchParent));
    }

    public bool Busy
    {
        get => _busy;
        set { _busy = value; Refresh(); }
    }

    /// <summary>Список треков, который сейчас показан на экране (для «играть отсюда»).</summary>
    public List<LibraryTrack> VisibleTracks() => _tracks;

    public void SetTab(int tab) { _tab = tab; _drill = null; Refresh(); }

    /// <summary>Мини-плеер внизу библиотеки (его строит MainActivity).</summary>
    public void AttachBottomBar(View bar)
    {
        var frame = new FrameLayout(_host);
        frame.AddView(bar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                        ViewGroup.LayoutParams.WrapContent,
                                                        GravityFlags.Bottom));
        Root.AddView(frame, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                         ViewGroup.LayoutParams.MatchParent));
        _list.SetPadding(0, 0, 0, Skin.Dp(68));
        _list.SetClipToPadding(false);
    }

    // ── отрисовка ─────────────────────────────────────────────────────────────
    public void Refresh()
    {
        bool drilled = _drill is not null;
        for (int i = 0; i < _tabTexts.Length; i++)
        {
            bool active = i == _tab && !drilled;
            _tabTexts[i].SetTextColor(new Color(active ? unchecked((int)0xFFFFFFFF) : unchecked((int)0x80FFFFFF)));
            _tabTexts[i].Typeface = active ? Skin.Medium : Skin.Regular;
            if (active)
            {
                _tabLines[i].Visibility = ViewStates.Visible;
                _tabLines[i].ScaleX = 0.2f;
                _tabLines[i].Animate()!.ScaleX(1f).SetDuration(280).Start();
            }
            else
            {
                _tabLines[i].Visibility = ViewStates.Gone;
                _tabLines[i].ScaleX = 0.2f;
            }
        }

        _drillHeader.Visibility = drilled ? ViewStates.Visible : ViewStates.Gone;
        _title.Text = drilled ? "Библиотека" : "Библиотека";
        if (drilled)
        {
            _drillTitle.Text = _drill!.Title;
            _drillSubtitle.Text = _drill.Subtitle;
        }

        _grid = false;
        if (drilled)
        {
            _tracks = _drill!.Tracks.ToList();
            _groups = new List<LibraryGroup>();
        }
        else
        {
            switch (_tab)
            {
                case 0:
                    _tracks = _hub.SortedTracks.ToList();
                    _groups = new List<LibraryGroup>();
                    break;
                case 1:
                    _grid = true;
                    _tracks = new List<LibraryTrack>();
                    _groups = _hub.Albums.ToList();
                    break;
                case 2:
                    _tracks = new List<LibraryTrack>();
                    _groups = _hub.Artists.ToList();
                    break;
                case 3:
                    _tracks = new List<LibraryTrack>();
                    _groups = _hub.Folders.ToList();
                    break;
                default:
                    _tracks = _hub.FavoriteTracks().ToList();
                    _groups = new List<LibraryGroup>();
                    break;
            }
        }

        bool empty = _grid ? _groups.Count == 0 : (_tracks.Count == 0 && _groups.Count == 0);
        _list.Adapter = empty ? null : new RowsAdapter(this);
        _list.Visibility = empty ? ViewStates.Gone : ViewStates.Visible;
        _empty.Visibility = empty ? ViewStates.Visible : ViewStates.Gone;

        if (empty)
        {
            if (_busy)
            {
                _emptyText.Text = "Сканирую…";
                _emptyHint.Text = _hub.LibraryScanStatus;
            }
            else if (drilled)
            {
                _emptyText.Text = "Ничего не найдено";
                _emptyHint.Text = "В этой группе нет треков";
            }
            else
            {
                _emptyText.Text = "Библиотека пуста";
                _emptyHint.Text = "Добавьте папку с музыкой или перетащите её на окно";
            }
        }
    }

    private void OnRowClick(int position)
    {
        if (_grid)
        {
            var group = _groups.ElementAtOrDefault(position * RowsAdapter.GridColumns);
            if (group is null) return;
            _drill = group;
            Refresh();
            return;
        }
        if (_groups.Count > 0)
        {
            var group = _groups.ElementAtOrDefault(position);
            if (group is null) return;
            _drill = group;
            Refresh();
            return;
        }
        var track = _tracks.ElementAtOrDefault(position);
        if (track is not null) TrackPicked?.Invoke(track);
    }

    // ── картинки ─────────────────────────────────────────────────────────────
    private static readonly Dictionary<string, Bitmap?> CoverCache = new(StringComparer.Ordinal);

    public static Bitmap? LoadBitmap(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (CoverCache.TryGetValue(path, out var cached)) return cached;
        Bitmap? bmp = null;
        try { if (System.IO.File.Exists(path)) bmp = BitmapFactory.DecodeFile(path); }
        catch (Exception) { bmp = null; }
        CoverCache[path] = bmp;
        return bmp;
    }

    // ── адаптер ──────────────────────────────────────────────────────────────
    private sealed class RowsAdapter : BaseAdapter
    {
        public const int GridColumns = 2;

        private readonly LibraryScreen _screen;

        public RowsAdapter(LibraryScreen screen) { _screen = screen; }

        public override int Count => _screen._grid
            ? (int)Math.Ceiling(_screen._groups.Count / (double)GridColumns)
            : (_screen._groups.Count > 0 ? _screen._groups.Count : _screen._tracks.Count);

        public override Java.Lang.Object? GetItem(int position) => null;

        public override long GetItemId(int position) => position;

        public override View? GetView(int position, View? convertView, ViewGroup? parent)
        {
            if (_screen._grid) return GridRow(position);
            if (_screen._groups.Count > 0) return _screen.GroupRow(_screen._groups[position]);
            return _screen.TrackRow(_screen._tracks[position]);
        }

        private View GridRow(int row)
        {
            var line = Skin.Row2();
            line.SetGravity(GravityFlags.Top);
            line.SetPadding(Skin.Dp(2), Skin.Dp(6), Skin.Dp(2), 0);
            for (int c = 0; c < GridColumns; c++)
            {
                int index = row * GridColumns + c;
                var cell = index < _screen._groups.Count ? _screen.AlbumTile(_screen._groups[index]) : Skin.Column();
                line.AddView(cell, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
            }
            return line;
        }
    }

    private View AlbumTile(LibraryGroup group)
    {
        var cell = Skin.Column();
        cell.SetPadding(Skin.Dp(6), 0, Skin.Dp(6), Skin.Dp(12));

        var cover = new SquareFrame(_host);
        cover.Background = Skin.Round(unchecked((int)0xFF2A2A2A), 6);
        var bmp = LoadBitmap(group.Cover);
        var image = new ImageView(_host);
        image.SetScaleType(ImageView.ScaleType.CenterCrop);
        if (bmp is not null) image.SetImageBitmap(bmp);
        else image.SetImageBitmap(Assets.Bitmap("ui/no_track.png"));
        cover.AddView(image, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                          ViewGroup.LayoutParams.MatchParent));
        cell.AddView(cover, Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        var title = Skin.Label(group.Title, 13.5f, Skin.Text, Skin.Regular);
        title.SetSingleLine(true);
        title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        title.SetPadding(Skin.Dp(2), Skin.Dp(9), Skin.Dp(2), 0);
        cell.AddView(title);

        var sub = Skin.Label(group.Subtitle, 11.5f, unchecked((int)0x80FFFFFF));
        sub.SetSingleLine(true);
        sub.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        sub.SetPadding(Skin.Dp(2), Skin.Dp(2), Skin.Dp(2), 0);
        cell.AddView(sub);
        return cell;
    }

    private View GroupRow(LibraryGroup group)
    {
        var row = Skin.Row2();
        row.SetPadding(Skin.Dp(10), 0, Skin.Dp(10), 0);
        row.SetMinimumHeight(Skin.Dp(60));
        row.Background = Skin.Round(unchecked((int)0x00000000), 10);

        bool folder = group.Kind == GroupKind.Folder;
        row.AddView(CoverThumb(group.Cover, CoverDp, round: !folder, initial: folder ? null : group.Initial),
                    Skin.Lp(Skin.Dp(CoverDp), Skin.Dp(CoverDp)));

        var text = Skin.Column();
        var title = Skin.Label(group.Title, 14, Skin.Text, Skin.Regular);
        title.SetSingleLine(true);
        title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        var sub = Skin.Label(group.Subtitle, 11.5f, unchecked((int)0x80FFFFFF));
        sub.SetSingleLine(true);
        sub.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        sub.SetPadding(0, Skin.Dp(3), 0, 0);
        text.AddView(title);
        text.AddView(sub);
        var textLp = Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f);
        textLp.LeftMargin = Skin.Dp(14);
        textLp.RightMargin = Skin.Dp(8);
        row.AddView(text, textLp);

        row.AddView(new ChevronView(_host, unchecked((int)0x66FFFFFF)), Skin.Lp(Skin.Dp(9), Skin.Dp(12)));

        row.LayoutParameters = new AbsListView.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(60));
        return row;
    }

    private View TrackRow(LibraryTrack track)
    {
        bool current = ReferenceEquals(track, _hub.Current);

        var row = Skin.Row2();
        row.SetPadding(Skin.Dp(10), 0, Skin.Dp(10), 0);
        row.SetMinimumHeight(Skin.Dp(60));

        row.AddView(CoverThumb(track.Cover, CoverDp, round: false, initial: null),
                    Skin.Lp(Skin.Dp(CoverDp), Skin.Dp(CoverDp)));

        var text = Skin.Column();
        var title = Skin.Label(track.FileTitle, 14, current ? Skin.Accent : Skin.Text, Skin.Regular);
        title.SetSingleLine(true);
        title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        var sub = Skin.Label(track.Subtitle, 11.5f, unchecked((int)0x80FFFFFF));
        sub.SetSingleLine(true);
        sub.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        sub.SetPadding(0, Skin.Dp(3), 0, 0);
        text.AddView(title);
        text.AddView(sub);
        var textLp = Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f);
        textLp.LeftMargin = Skin.Dp(14);
        textLp.RightMargin = Skin.Dp(8);
        row.AddView(text, textLp);

        if (current) row.AddView(new PlayingBars(_host), Skin.Lp(Skin.Dp(15), Skin.Dp(16)));

        row.LayoutParameters = new AbsListView.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(60));
        return row;
    }

    private View CoverThumb(string? path, int sizeDp, bool round, string? initial)
    {
        var frame = new FrameLayout(_host);
        frame.Background = Skin.Round(unchecked((int)0xFF2A2A2A), round ? sizeDp / 2f : 5);

        var image = new ImageView(_host);
        image.SetScaleType(ImageView.ScaleType.CenterCrop);
        var bmp = LoadBitmap(path);
        if (bmp is not null) image.SetImageBitmap(bmp);
        else
        {
            var fallback = Assets.Bitmap("ui/no_track.png");
            if (fallback is not null) image.SetImageBitmap(fallback);
            image.Alpha = 0.8f;
        }
        frame.AddView(image, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                          ViewGroup.LayoutParams.MatchParent));

        if (round && !string.IsNullOrEmpty(initial))
        {
            var text = Skin.Label(initial, 18, unchecked((int)0xB3FFFFFF), Skin.Light);
            text.Gravity = GravityFlags.Center;
            frame.AddView(text, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                             ViewGroup.LayoutParams.MatchParent));
        }

        frame.ClipToOutline = true;
        frame.OutlineProvider = new RoundOutline(round ? sizeDp / 2f : 5);
        return frame;
    }

    /// <summary>Квадратная плитка: высота = ширине, как Height="{Binding ActualWidth}" в XAML.</summary>
    private sealed class SquareFrame : FrameLayout
    {
        public SquareFrame(Context context) : base(context) { }

        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            base.OnMeasure(widthMeasureSpec, widthMeasureSpec);
        }
    }

    /// <summary>«Играет сейчас»: три золотые полоски 3×9/15/6 из XAML.</summary>
    private sealed class PlayingBars : View
    {
        private readonly Paint _paint = Skin.Fill(Skin.Accent);
        private readonly float[] _heights = { 9, 15, 6 };

        public PlayingBars(Context context) : base(context) { }

        protected override void OnDraw(Canvas canvas)
        {
            base.OnDraw(canvas);
            float w = Skin.Dp(3), gap = Skin.Dp(2);
            float bottom = Height - (Height - Skin.Dp(15)) / 2f;
            for (int i = 0; i < 3; i++)
            {
                float h = Skin.Dp(_heights[i]);
                canvas.DrawRoundRect(new RectF(i * (w + gap), bottom - h, i * (w + gap) + w, bottom),
                                     Skin.Dp(1.5f), Skin.Dp(1.5f), _paint);
            }
        }
    }

    /// <summary>Шеврон «›» — Path M0,0 L5,5 L0,10 со Stroke #66FFFFFF 1.5.</summary>
    private sealed class ChevronView : View
    {
        private readonly Paint _paint;

        public ChevronView(Context context, int color) : base(context)
        {
            _paint = Skin.Stroke(color, 1.5f);
        }

        protected override void OnDraw(Canvas canvas)
        {
            base.OnDraw(canvas);
            float w = Width, h = Height;
            var path = new Path();
            path.MoveTo(0, 0);
            path.LineTo(w, h / 2f);
            path.LineTo(0, h);
            canvas.DrawPath(path, _paint);
            path.Dispose();
        }
    }

    private sealed class RoundOutline : ViewOutlineProvider
    {
        private readonly float _radiusDp;

        public RoundOutline(float radiusDp) { _radiusDp = radiusDp; }

        public override void GetOutline(View? view, Outline? outline)
        {
            if (view is null || outline is null) return;
            int r = Skin.Dp(_radiusDp);
            if (Math.Abs(_radiusDp - view.Width / 2f / Skin.Density) < 0.6f)
                outline.SetOval(0, 0, view.Width, view.Height);
            else outline.SetRoundRect(0, 0, view.Width, view.Height, r);
            outline.Alpha = 1f;
        }
    }
}
