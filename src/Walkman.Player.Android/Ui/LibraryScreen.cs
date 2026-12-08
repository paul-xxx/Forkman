using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Walkman.Player.Droid.Core;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// Экран «Библиотека» — как в Windows: заголовок с тремя кнопками, пять вкладок,
/// списки/сетка, заход внутрь группы и пустое состояние с «+ Папка с музыкой».
/// Список — ListView: библиотека бывает на 700+ треков, отдельные View на каждый
/// и ScrollView тут не годятся (и на телефоне ScrollView с весами отдавал нулевую высоту).
/// </summary>
public sealed class LibraryScreen
{
    private static readonly string[] TabNames = { "Треки", "Альбомы", "Исполнители", "Папки", "Избранное" };

    private readonly Activity _host;
    private readonly PlayerHub _hub = PlayerHub.Instance;

    private readonly TextView _title;
    private readonly LinearLayout _tabsBar;
    private readonly TextView[] _tabViews = new TextView[5];
    private readonly ListView _list;
    private readonly LinearLayout _empty;
    private readonly TextView _emptyText;
    private readonly TextView _emptyHint;

    private int _tab;
    private LibraryGroup? _drill;
    private bool _busy;

    public FrameLayout Root { get; }

    public event Action<LibraryTrack>? TrackPicked;
    public event Action? AddFolderRequested;
    public event Action? QueueRequested;
    public event Action? SoundRequested;
    public event Action? SettingsRequested;

    public LibraryScreen(Activity host)
    {
        _host = host;

        var column = Skin.Column();
        column.Background = Skin.SceneBackground();

        // ── верхняя панель ────────────────────────────────────────────────────
        var bar = Skin.Row2();
        bar.SetPadding(Skin.Dp(20), Skin.Dp(18), Skin.Dp(14), Skin.Dp(6));
        _title = Skin.Title("Библиотека");
        bar.AddView(_title, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));

        var search = new GlyphButton(host, Glyph.Search, 40, 18, Skin.Text2);
        search.Clicked += (_, _) => SearchDialog();
        bar.AddView(search, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));

        var plus = new GlyphButton(host, Glyph.Plus, 40, 18, Skin.Text2);
        plus.Clicked += (_, _) => AddFolderRequested?.Invoke();
        bar.AddView(plus, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));

        var gear = new GlyphButton(host, Glyph.Gear, 40, 18, Skin.Text2);
        gear.Clicked += (_, _) => SettingsRequested?.Invoke();
        bar.AddView(gear, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));

        column.AddView(bar, Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        // ── вкладки (одна строка, прокручиваются) ─────────────────────────────
        _tabsBar = Skin.Row2();
        _tabsBar.SetPadding(Skin.Dp(10), 0, Skin.Dp(10), 0);
        for (int i = 0; i < TabNames.Length; i++)
        {
            int index = i;
            var tv = Skin.Label(TabNames[i], 13.5f, Skin.Text2, Skin.Regular);
            tv.SetSingleLine(true);
            tv.SetPadding(Skin.Dp(11), Skin.Dp(11), Skin.Dp(11), Skin.Dp(11));
            tv.Clickable = true;
            tv.Click += (_, _) => { _drill = null; _tab = index; Refresh(); };
            _tabViews[i] = tv;
            _tabsBar.AddView(tv, Skin.Lp(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        }
        var tabsScroll = new HorizontalScrollView(host) { HorizontalScrollBarEnabled = false };
        tabsScroll.AddView(_tabsBar, new HorizontalScrollView.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        column.AddView(tabsScroll, Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        column.AddView(Skin.Divider());

        // ── список и пустое состояние в одном слоте ───────────────────────────
        _list = new ListView(host)
        {
            Divider = null,
            DividerHeight = 0,
            CacheColorHint = Color.Transparent,
            VerticalScrollBarEnabled = false,
            FastScrollEnabled = false,
            ItemsCanFocus = false
        };
        _list.SetBackgroundColor(Color.Transparent);
        _list.ItemClick += (_, e) => OnRowClick(e.Position);

        _empty = Skin.Column();
        _empty.SetGravity(GravityFlags.Center);
        _empty.SetPadding(Skin.Dp(30), Skin.Dp(30), Skin.Dp(30), Skin.Dp(30));
        _emptyText = Skin.Label("Библиотека пуста", 17, Skin.Text, Skin.Medium);
        _emptyText.Gravity = GravityFlags.Center;
        _emptyHint = Skin.Label("Добавьте папку с музыкой", 13, Skin.Text3);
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

    // ── состояние ─────────────────────────────────────────────────────────────
    private List<LibraryTrack> _tracks = new();
    private List<LibraryGroup> _groups = new();
    private bool _grid;

    public bool Busy
    {
        get => _busy;
        set { _busy = value; Refresh(); }
    }

    /// <summary>Куда положить мини-плеер внизу (его строит MainActivity).</summary>
    public void AttachBottomBar(View bar)
    {
        var frame = new FrameLayout(_host);
        frame.SetPadding(0, 0, 0, 0);
        frame.AddView(bar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                        ViewGroup.LayoutParams.WrapContent,
                                                        GravityFlags.Bottom));
        Root.AddView(frame, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                         ViewGroup.LayoutParams.MatchParent));
        // список заканчивается над мини-плеером, а не под ним
        _list.SetPadding(0, 0, 0, Skin.Dp(64));
        _list.SetClipToPadding(false);
    }

    public void SetTab(int tab) { _tab = tab; _drill = null; Refresh(); }

    /// <summary>Список треков, который сейчас показан на экране (для «играть отсюда»).</summary>
    public List<LibraryTrack> VisibleTracks() => _tracks;

    // ── отрисовка ─────────────────────────────────────────────────────────────
    public void Refresh()
    {
        for (int i = 0; i < _tabViews.Length; i++)
        {
            bool active = i == _tab && _drill is null;
            _tabViews[i].SetTextColor(new Color(active ? Skin.Text : Skin.Text2));
            _tabViews[i].Typeface = active ? Skin.Medium : Skin.Regular;
        }
        _title.Text = _drill?.Title ?? "Библиотека";

        _grid = false;
        if (_drill is not null)
        {
            _tracks = _drill.Tracks.ToList();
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

        bool empty = _grid
            ? _groups.Count == 0
            : (_tracks.Count == 0 && _groups.Count == 0);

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
            else if (_drill is not null)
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
            int first = position * RowsAdapter.GridColumns;
            var group = _groups.ElementAtOrDefault(first);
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

    private void SearchDialog()
    {
        var input = new EditText(_host);
        input.SetHintTextColor(new Color(Skin.Text3));
        input.SetTextColor(new Color(Skin.Text));
        input.Hint = "Название, исполнитель, альбом";
        var dialog = new AlertDialog.Builder(_host).SetTitle("Поиск").SetView(input)
            .SetNegativeButton("Отмена", (Android.Content.IDialogInterfaceOnClickListener?)null)!.Create();
        input.EditorAction += (_, _) =>
        {
            string query = input.Text ?? "";
            dialog.Dismiss();
            if (string.IsNullOrWhiteSpace(query)) { _drill = null; _tab = 0; Refresh(); return; }
            var found = _hub.SortedTracks
                .Where(t => (t.FileTitle + " " + t.Artist + " " + t.Album)
                            .IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            _drill = new LibraryGroup { Kind = GroupKind.Album, Title = "Поиск: " + query };
            _drill.Tracks.AddRange(found);
            Refresh();
        };
        dialog.Show();
    }

    // ── адаптер списка ───────────────────────────────────────────────────────
    private sealed class RowsAdapter : BaseAdapter
    {
        public const int GridColumns = 2;

        private readonly LibraryScreen _screen;

        public RowsAdapter(LibraryScreen screen) { _screen = screen; }

        private bool Grid => _screen._grid;
        private int GroupRows => Grid
            ? (int)Math.Ceiling(_screen._groups.Count / (double)GridColumns)
            : _screen._groups.Count;

        public override int Count => Grid || _screen._groups.Count > 0
            ? GroupRows
            : _screen._tracks.Count;

        public override Java.Lang.Object? GetItem(int position) => null;

        public override long GetItemId(int position) => position;

        public override View? GetView(int position, View? convertView, ViewGroup? parent)
        {
            if (Grid) return GridRow(position);
            if (_screen._groups.Count > 0)
                return _screen.GroupRow(_screen._groups[position]);
            return _screen.TrackRow(_screen._tracks[position]);
        }

        private View GridRow(int row)
        {
            var line = Skin.Row2();
            line.SetGravity(GravityFlags.Top);
            line.SetPadding(Skin.Dp(14), Skin.Dp(4), Skin.Dp(14), Skin.Dp(4));
            for (int c = 0; c < GridColumns; c++)
            {
                int index = row * GridColumns + c;
                var cell = index < _screen._groups.Count
                    ? _screen.AlbumTile(_screen._groups[index])
                    : Skin.Column();
                line.AddView(cell, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
            }
            return line;
        }
    }

    private View AlbumTile(LibraryGroup group)
    {
        var cell = Skin.Column();
        cell.SetPadding(Skin.Dp(6), 0, Skin.Dp(6), Skin.Dp(14));

        var cover = new ImageView(_host);
        cover.SetScaleType(ImageView.ScaleType.CenterCrop);
        var bmp = LoadBitmap(group.Cover);
        if (bmp is not null) cover.SetImageBitmap(bmp);
        else
        {
            cover.Background = Skin.Round(unchecked((int)0xFF1A1A1A), 6);
            cover.SetImageBitmap(Assets.Bitmap("ui/no_track.png"));
        }
        cell.AddView(cover, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(150)));

        var title = Skin.Label(group.Title, 14, Skin.Text, Skin.Regular);
        title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        title.SetSingleLine(true);
        title.SetPadding(0, Skin.Dp(8), 0, 0);
        cell.AddView(title);
        cell.AddView(Skin.Label(group.Subtitle, 12, Skin.Text3));
        return cell;
    }

    private View GroupRow(LibraryGroup group)
    {
        var row = Skin.Row2();
        row.SetPadding(Skin.Dp(16), Skin.Dp(8), Skin.Dp(14), Skin.Dp(8));

        row.AddView(CoverThumb(group.Cover, 44, round: group.Kind == GroupKind.Artist, initial: group.Initial),
                    Skin.Lp(Skin.Dp(44), Skin.Dp(44)));

        var text = Skin.Column();
        var title = Skin.Label(group.Title, 15, Skin.Text, Skin.Regular);
        title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        title.SetSingleLine(true);
        text.AddView(title);
        text.AddView(Skin.Label(group.Subtitle, 12, Skin.Text3));
        var textLp = Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f);
        textLp.LeftMargin = Skin.Dp(14);
        row.AddView(text, textLp);

        var chevron = new GlyphButton(_host, Glyph.ChevronRight, 24, 14, Skin.Text3);
        row.AddView(chevron, Skin.Lp(Skin.Dp(24), Skin.Dp(40)));

        row.LayoutParameters = new AbsListView.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(64));
        return row;
    }

    private View TrackRow(LibraryTrack track)
    {
        bool current = ReferenceEquals(track, _hub.Current);

        var row = Skin.Row2();
        row.SetPadding(Skin.Dp(16), Skin.Dp(6), Skin.Dp(14), Skin.Dp(6));
        if (current) row.Background = Skin.Round(unchecked((int)0x14FFFFFF), 6);

        row.AddView(CoverThumb(track.Cover, 40, round: false, initial: null),
                    Skin.Lp(Skin.Dp(40), Skin.Dp(40)));

        var text = Skin.Column();
        var title = Skin.Label(track.FileTitle, 15, current ? Skin.Accent : Skin.Text, Skin.Regular);
        title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        title.SetSingleLine(true);
        text.AddView(title);
        var sub = Skin.Label(track.Subtitle, 12, Skin.Text3);
        sub.SetSingleLine(true);
        sub.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        text.AddView(sub);
        var textLp = Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f);
        textLp.LeftMargin = Skin.Dp(14);
        row.AddView(text, textLp);

        if (current)
        {
            var bars = new GlyphButton(_host, Glyph.PlayBars, 24, 14, Skin.Accent);
            row.AddView(bars, Skin.Lp(Skin.Dp(24), Skin.Dp(40)));
        }

        row.LayoutParameters = new AbsListView.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(64));
        return row;
    }

    private View CoverThumb(string? path, int sizeDp, bool round, string? initial)
    {
        var frame = new FrameLayout(_host);
        frame.Background = round
            ? Skin.Circle(unchecked((int)0xFF1E1E1E))
            : Skin.Round(unchecked((int)0xFF1E1E1E), 4);

        var bmp = LoadBitmap(path);
        if (bmp is not null)
        {
            var image = new ImageView(_host);
            image.SetScaleType(ImageView.ScaleType.CenterCrop);
            image.SetImageBitmap(bmp);
            frame.AddView(image, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                              ViewGroup.LayoutParams.MatchParent));
        }
        else
        {
            var text = Skin.Label(initial ?? "♪", 16, Skin.Text3, Skin.Light);
            text.Gravity = GravityFlags.Center;
            frame.AddView(text, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                             ViewGroup.LayoutParams.MatchParent));
        }

        frame.ClipToOutline = true;
        frame.OutlineProvider = round
            ? new RoundOutline(sizeDp / 2, circle: true)
            : new RoundOutline(Skin.Dp(4));
        return frame;
    }

    /// <summary>Круглый/скруглённый контур для ClipToOutline.</summary>
    private sealed class RoundOutline : ViewOutlineProvider
    {
        private readonly int _radius;
        private readonly bool _circle;

        public RoundOutline(int radiusPx, bool circle = false)
        {
            _radius = radiusPx;
            _circle = circle;
        }

        public override void GetOutline(View? view, Outline? outline)
        {
            if (view is null || outline is null) return;
            if (_circle) outline.SetOval(0, 0, view.Width, view.Height);
            else outline.SetRoundRect(0, 0, view.Width, view.Height, _radius);
            outline.Alpha = 1f;
        }
    }
}
