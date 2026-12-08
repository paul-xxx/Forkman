using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Walkman.Player.Droid.Core;

using Path = Android.Graphics.Path;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// Экран «Библиотека» — как в Windows: заголовок с тремя кнопками, пять вкладок,
/// строки/сетка, заход внутрь группы и пустое состояние с «+ Папка с музыкой».
/// </summary>
public sealed class LibraryScreen
{
    private static readonly string[] TabNames = { "Треки", "Альбомы", "Исполнители", "Папки", "Избранное" };

    private readonly Activity _host;
    private readonly PlayerHub _hub = PlayerHub.Instance;

    private readonly TextView _title;
    private readonly LinearLayout _tabsBar;
    private readonly LinearLayout _list;
    private readonly ScrollView _scroll;
    private readonly LinearLayout _empty;
    private readonly TextView _emptyText;
    private readonly TextView _emptyHint;
    private readonly TextView[] _tabViews = new TextView[5];

    private int _tab;
    private LibraryGroup? _drill;
    private bool _busy;

    public FrameLayout Root { get; }

    public event Action<LibraryTrack>? TrackPicked;
    public event Action? TrackListPicked;        // играть весь список с начала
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

        // ── вкладки ───────────────────────────────────────────────────────────
        _tabsBar = Skin.Row2();
        _tabsBar.SetPadding(Skin.Dp(14), 0, Skin.Dp(14), 0);
        for (int i = 0; i < TabNames.Length; i++)
        {
            int index = i;
            var tv = Skin.Label(TabNames[i], 14, Skin.Text2, Skin.Regular);
            tv.SetPadding(Skin.Dp(8), Skin.Dp(10), Skin.Dp(8), Skin.Dp(10));
            tv.Clickable = true;
            tv.Click += (_, _) => { _drill = null; _tab = index; Refresh(); };
            _tabViews[i] = tv;
            _tabsBar.AddView(tv, Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        }
        column.AddView(_tabsBar, Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        column.AddView(Skin.Divider());

        // ── список ────────────────────────────────────────────────────────────
        _list = Skin.Column();
        _scroll = new ScrollView(host) { VerticalScrollBarEnabled = false };
        _scroll.AddView(_list, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                           ViewGroup.LayoutParams.WrapContent));
        column.AddView(_scroll, Skin.LpMatch());

        // ── пустое состояние ──────────────────────────────────────────────────
        _empty = Skin.Column();
        _empty.SetGravity(GravityFlags.Center);
        _empty.SetPadding(Skin.Dp(30), Skin.Dp(30), Skin.Dp(30), Skin.Dp(30));
        _emptyText = Skin.Label("Библиотека пуста", 17, Skin.Text, Skin.Medium);
        _emptyText.Gravity = GravityFlags.Center;
        _emptyHint = Skin.Label("Добавьте папку с музыкой или перетащите её на окно", 13, Skin.Text3);
        _emptyHint.Gravity = GravityFlags.Center;
        _emptyHint.SetPadding(0, Skin.Dp(8), 0, Skin.Dp(18));
        var addButton = Skin.Pill("+ Папка с музыкой", () => AddFolderRequested?.Invoke());
        addButton.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent,
                                                                   ViewGroup.LayoutParams.WrapContent);
        _empty.AddView(_emptyText);
        _empty.AddView(_emptyHint);
        _empty.AddView(addButton);
        _empty.Visibility = ViewStates.Gone;
        column.AddView(_empty, Skin.LpMatch());

        Root = new FrameLayout(host);
        Root.AddView(column, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                          ViewGroup.LayoutParams.MatchParent));
    }

    public bool Busy
    {
        get => _busy;
        set { _busy = value; Refresh(); }
    }

    public FrameLayout BottomHost { get; private set; } = null!;

    /// <summary>Куда положить мини-плеер внизу (его строит MainActivity).</summary>
    public void AttachBottomBar(View bar)
    {
        var frame = new FrameLayout(_host);
        frame.AddView(bar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                        ViewGroup.LayoutParams.WrapContent,
                                                        GravityFlags.Bottom));
        Root.AddView(frame, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
                                                         ViewGroup.LayoutParams.MatchParent));
        BottomHost = frame;
    }

    public void SetTab(int tab) { _tab = tab; _drill = null; Refresh(); }

    /// <summary>Список треков, который сейчас показан на экране (для «играть отсюда»).</summary>
    public List<LibraryTrack> VisibleTracks()
    {
        if (_drill is not null) return _drill.Tracks;
        return _tab switch
        {
            0 => _hub.SortedTracks,
            4 => _hub.FavoriteTracks(),
            _ => _hub.SortedTracks
        };
    }

    // ─── отрисовка ────────────────────────────────────────────────────────────
    public void Refresh()
    {
        for (int i = 0; i < _tabViews.Length; i++)
        {
            bool active = i == _tab && _drill is null;
            _tabViews[i].SetTextColor(new Color(active ? Skin.Text : Skin.Text2));
            _tabViews[i].Typeface = active ? Skin.Medium : Skin.Regular;
        }
        _title.Text = _drill?.Title ?? "Библиотека";
        _title.SetTextColor(new Color(Skin.Text));

        _list.RemoveAllViews();
        if (_drill is not null) BuildTrackList(_drill.Tracks);
        else
        {
            switch (_tab)
            {
                case 0: BuildTrackList(_hub.SortedTracks); break;
                case 1: BuildAlbumGrid(_hub.Albums); break;
                case 2: BuildGroupList(_hub.Artists); break;
                case 3: BuildGroupList(_hub.Folders); break;
                default: BuildTrackList(_hub.FavoriteTracks()); break;
            }
        }

        bool empty = _list.ChildCount == 0;
        _scroll.Visibility = empty ? ViewStates.Gone : ViewStates.Visible;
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
        _list.AddView(Skin.Spacer(16));
    }

    private void BuildTrackList(IList<LibraryTrack> tracks)
    {
        foreach (var track in tracks)
        {
            bool current = ReferenceEquals(track, _hub.Current);
            _list.AddView(TrackRow(track, current, 40, square: true));
        }
    }

    private void BuildGroupList(IList<LibraryGroup> groups)
    {
        foreach (var group in groups)
        {
            var row = Skin.Row2();
            row.SetPadding(Skin.Dp(16), Skin.Dp(8), Skin.Dp(14), Skin.Dp(8));
            row.Clickable = true;

            var cover = CoverThumb(group.Cover, 44, round: group.Kind == GroupKind.Artist, initial: group.Initial);
            row.AddView(cover, Skin.Lp(Skin.Dp(44), Skin.Dp(44)));

            var text = Skin.Column();
            var title = Skin.Label(group.Title, 15, Skin.Text, Skin.Regular);
            title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
            var sub = Skin.Label(group.Subtitle, 12, Skin.Text3);
            text.AddView(title);
            text.AddView(sub);
            var textLp = Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f);
            textLp.LeftMargin = Skin.Dp(14);
            row.AddView(text, textLp);

            var chevron = new GlyphButton(_host, Glyph.ChevronRight, 24, 14, Skin.Text3);
            row.AddView(chevron, Skin.Lp(Skin.Dp(24), Skin.Dp(40)));

            row.Click += (_, _) => { _drill = group; Refresh(); };
            _list.AddView(row, Skin.Lp(ViewGroup.LayoutParams.MatchParent, Skin.Dp(64)));
        }
    }

    private void BuildAlbumGrid(IList<LibraryGroup> albums)
    {
        LinearLayout? row = null;
        for (int i = 0; i < albums.Count; i++)
        {
            if (i % 2 == 0)
            {
                row = Skin.Row2();
                row.SetPadding(Skin.Dp(14), Skin.Dp(4), Skin.Dp(14), Skin.Dp(4));
                row.SetGravity(GravityFlags.Top);
                _list.AddView(row, Skin.Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
            }
            row!.AddView(AlbumTile(albums[i]), Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f));
        }
    }

    private View AlbumTile(LibraryGroup group)
    {
        var cell = Skin.Column();
        cell.SetPadding(Skin.Dp(6), 0, Skin.Dp(6), Skin.Dp(14));
        cell.Clickable = true;

        var cover = new ImageView(_host);
        cover.SetScaleType(ImageView.ScaleType.CenterCrop);
        var bmp = LoadBitmap(group.Cover);
        if (bmp is not null) cover.SetImageBitmap(bmp);
        else
        {
            cover.Background = Skin.Round(unchecked((int)0xFF1A1A1A), 6);
            cover.SetImageBitmap(Assets.Bitmap("ui/no_track.png"));
        }
        cover.ClipToOutline = true;
        cover.OutlineProvider = new RoundOutline(Skin.Dp(6));
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Skin.Dp(150));
        cell.AddView(cover, lp);

        var title = Skin.Label(group.Title, 14, Skin.Text, Skin.Regular);
        title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        title.SetPadding(0, Skin.Dp(8), 0, 0);
        cell.AddView(title);
        cell.AddView(Skin.Label(group.Subtitle, 12, Skin.Text3));

        cell.Click += (_, _) => { _drill = group; Refresh(); };
        return cell;
    }

    private View TrackRow(LibraryTrack track, bool current, int coverDp, bool square)
    {
        var row = Skin.Row2();
        row.SetPadding(Skin.Dp(16), Skin.Dp(6), Skin.Dp(14), Skin.Dp(6));
        row.Clickable = true;
        if (current) row.Background = Skin.Round(unchecked((int)0x14FFFFFF), 6);

        row.AddView(CoverThumb(track.Cover, coverDp, round: !square, initial: null),
                    Skin.Lp(Skin.Dp(coverDp), Skin.Dp(coverDp)));

        var text = Skin.Column();
        var title = Skin.Label(track.FileTitle, 15, current ? Skin.Accent : Skin.Text, Skin.Regular);
        title.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        text.AddView(title);
        text.AddView(Skin.Label(track.Subtitle, 12, Skin.Text3));
        var textLp = Skin.Lp(0, ViewGroup.LayoutParams.WrapContent, 1f);
        textLp.LeftMargin = Skin.Dp(14);
        row.AddView(text, textLp);

        if (current)
        {
            var bars = new GlyphButton(_host, Glyph.PlayBars, 24, 14, Skin.Accent);
            row.AddView(bars, Skin.Lp(Skin.Dp(24), Skin.Dp(40)));
        }

        row.Click += (_, _) => TrackPicked?.Invoke(track);
        return row;
    }

    // ─── картинки ─────────────────────────────────────────────────────────────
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

        if (round)
        {
            frame.ClipToOutline = true;
            frame.OutlineProvider = new RoundOutline(sizeDp / 2, circle: true);
        }
        else
        {
            frame.ClipToOutline = true;
            frame.OutlineProvider = new RoundOutline(Skin.Dp(4));
        }
        return frame;
    }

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
        var dialog = new AlertDialog.Builder(_host)
            .SetTitle("Поиск")
            .SetView(input)
            .SetNegativeButton("Отмена", (Android.Content.IDialogInterfaceOnClickListener?)null)!
            .Create();
        input.EditorAction += (_, e) =>
        {
            var query = input.Text ?? "";
            dialog.Dismiss();
            if (string.IsNullOrWhiteSpace(query)) { _drill = null; _tab = 0; Refresh(); return; }
            var found = _hub.SortedTracks.Where(t =>
                (t.FileTitle + " " + t.Artist + " " + t.Album).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            _drill = new LibraryGroup { Kind = GroupKind.Album, Title = "Поиск: " + query, Tracks = found };
            Refresh();
        };
        dialog.Show();
    }

    /// <summary>Круглый/скруглённый контур для SetClipToOutline.</summary>
    private sealed class RoundOutline : ViewOutlineProvider
    {
        private readonly int _radius;

        public RoundOutline(int radiusPx, bool circle = false)
        {
            _radius = radiusPx;
            Circle = circle;
        }

        private bool Circle { get; }

        public override void GetOutline(View? view, Outline? outline)
        {
            if (view is null || outline is null) return;
            if (Circle) outline.SetOval(0, 0, view.Width, view.Height);
            else outline.SetRoundRect(0, 0, view.Width, view.Height, _radius);
            outline.Alpha = 1f;
        }
    }
}
