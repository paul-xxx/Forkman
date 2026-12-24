using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Hoditman.Droid.Core;

namespace Hoditman.Droid.Ui;

/// <summary>
/// Слой «библиотека» — перенос LibraryLayer из MainWindow.xaml: шапка 56 (заголовок или поиск,
/// лупа, «+», шестерёнка), вкладки с золотой чертой, «стеклянные» строки 60 со скруглением 10,
/// плитки альбомов, вложенный список «‹ Альбом  ▶ Слушать», пустое состояние и мини-плеер.
/// </summary>
public sealed class LibraryScreen
{
    private static string[] TabNames => new[] { Tr.S(Resource.String.tab_tracks), Tr.S(Resource.String.tab_albums), Tr.S(Resource.String.tab_artists), Tr.S(Resource.String.tab_folders), Tr.S(Resource.String.tab_favorites), Tr.S(Resource.String.tab_archive), Tr.S(Resource.String.tab_streams) };

    private readonly Activity _host;
    private readonly PlayerHub _hub = PlayerHub.Instance;

    public FrameLayout Root { get; }

    private readonly LinearLayout _column;
    private readonly TextView _title;
    private readonly LinearLayout _searchBar;
    private readonly EditText _searchBox;
    private readonly IconButton _searchButton;
    private readonly TextView[] _tabTexts = new TextView[7];
    private readonly View[] _tabCells = new View[7];
    private readonly HorizontalScrollView _tabsScroll;
    private readonly View[] _tabLines = new View[7];
    private List<Hoditman.Core.Sound.TrackWear.Entry> _archive = new();      // вкладка «Архив»: по строке на трек
    private readonly LinearLayout _drillHeader;
    private readonly LinearLayout _streamBar;       // вкладка «Потоки»: «Добавить ссылку»
    private const int StreamsTab = 6;
    private readonly TextView _drillTitle;
    private readonly TextView _drillSubtitle;
    private readonly ListView _list;
    private readonly LinearLayout _empty;
    private readonly TextView _emptyText;
    private readonly TextView _emptyHint;
    private readonly TextView _emptyButton;
    private readonly TextView _scanStatus;
    private readonly RowsAdapter _adapter;
    private readonly RowDragger _dragger;
    private readonly TextView _byNumber;

    // мини-плеер
    private readonly LinearLayout _mini;
    private readonly View _miniProgress;
    private readonly ImageView _miniCover;
    private readonly TextView _miniTitle;
    private readonly TextView _miniArtist;
    private readonly IconButton _miniPlay;
    private bool? _miniPlaying;

    private int _tab;
    private int _shownTab = -1;
    private LibraryGroup? _drill;
    private string _query = "";
    private List<LibraryTrack> _tracks = new();
    private List<LibraryGroup> _groups = new();
    private bool _grid;
    private int _columns = 2;

    public event Action<IList<LibraryTrack>, int>? PlayRequested;
    public event Action? AddFolderRequested;
    public event Action? SettingsRequested;
    public event Action? MiniPlayerClicked;
    public event Action? FoldersRequested;
    /// <summary>Свайп вверх по мини-плееру: палец тянет Now Playing снизу.</summary>
    public event Action<float>? MiniDragging;
    public event Action<float, float>? MiniReleased;

    public LibraryScreen(Activity host)
    {
        _host = host;
        Root = new FrameLayout(host);
        Root.Background = Skin.SceneBackground();

        _column = Skin.Column();
        Root.AddView(_column, new FrameLayout.LayoutParams(-1, -1));

        // ── шапка 56 ────────────────────────────────────────────────────────────
        var header = new FrameLayout(host);
        _title = Skin.Title(Tr.S(Resource.String.library_title));
        var titleLp = new FrameLayout.LayoutParams(-2, -2, GravityFlags.Left | GravityFlags.CenterVertical);
        header.AddView(_title, titleLp);

        _searchBar = Skin.Row2();
        _searchBar.Visibility = ViewStates.Gone;
        _searchBar.Background = Skin.Round(unchecked((int)0x1AFFFFFF), 18, 1, unchecked((int)0x33FFFFFF));
        _searchBar.SetPadding(Skin.Dp(12), 0, Skin.Dp(4), 0);
        _searchBar.AddView(new IconView(host, Icon.Search, unchecked((int)0x99FFFFFF)) { ScaleX = 0.92f, ScaleY = 0.92f },
                           Skin.Lp(Skin.Dp(16), Skin.Dp(16)));
        _searchBox = new EditText(host)
        {
            Hint = Tr.S(Resource.String.search_hint),
            Background = null,
        };
        _searchBox.SetTextSize(Android.Util.ComplexUnitType.Sp, 14);
        _searchBox.SetTextColor(new Color(Skin.Text));
        _searchBox.SetHintTextColor(new Color(unchecked((int)0x66FFFFFF)));
        _searchBox.SetSingleLine(true);
        _searchBox.ImeOptions = ImeAction.Search;
        _searchBox.SetPadding(Skin.Dp(10), 0, 0, 0);
        _searchBox.TextChanged += (_, _) => { _query = _searchBox.Text ?? ""; Refresh(); };
        _searchBar.AddView(_searchBox, Skin.Lp(0, -1, 1f));
        var searchClose = new IconButton(host, Icon.Close, unchecked((int)0xCCFFFFFF)) { ScaleX = 0.82f, ScaleY = 0.82f };
        searchClose.Clicked += CloseSearch;
        _searchBar.AddView(searchClose, Skin.Lp(Skin.Dp(30), Skin.Dp(30)));
        var searchLp = new FrameLayout.LayoutParams(-1, Skin.Dp(36), GravityFlags.CenterVertical);
        searchLp.RightMargin = Skin.Dp(92);
        header.AddView(_searchBar, searchLp);

        var icons = Skin.Row2();
        _searchButton = new IconButton(host, Icon.Search);
        _searchButton.Clicked += OpenSearch;
        icons.AddView(_searchButton, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        var add = new IconButton(host, Icon.Plus);
        add.Clicked += () => { if (InStreams) EditStream(null); else AddFolderRequested?.Invoke(); };
        icons.AddView(add, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        var gear = new IconButton(host, Icon.Gear);
        gear.Clicked += () => SettingsRequested?.Invoke();
        var gearLp = Skin.Lp(Skin.Dp(40), Skin.Dp(40));
        gearLp.LeftMargin = Skin.Dp(2);
        icons.AddView(gear, gearLp);
        header.AddView(icons, new FrameLayout.LayoutParams(-2, -2, GravityFlags.Right | GravityFlags.CenterVertical));
        var headerLp = Skin.Lp(-1, Skin.Dp(56));
        headerLp.SetMargins(Skin.Dp(20), 0, Skin.Dp(8), 0);
        _column.AddView(header, headerLp);

        // ── вкладки ─────────────────────────────────────────────────────────────
        var tabs = Skin.Row2();
        tabs.SetGravity(GravityFlags.Bottom);
        for (int i = 0; i < TabNames.Length; i++)
        {
            int index = i;
            var cell = Skin.Column();
            cell.SetGravity(GravityFlags.CenterHorizontal);
            var text = Skin.Label(TabNames[i], 14.5f, unchecked((int)0x80FFFFFF));
            text.SetPadding(0, Skin.Dp(10), 0, Skin.Dp(8));
            cell.AddView(text, Skin.Lp(-2, -2));
            var line = new View(host) { Alpha = 0f, ScaleX = 0.2f };
            line.Background = Skin.Round(Skin.Accent, 1);
            cell.AddView(line, Skin.Lp(-1, Skin.Dp(2)));
            cell.Clickable = true;
            cell.Click += (_, _) => SetTab(index);
            _tabTexts[i] = text;
            _tabCells[i] = cell;
            _tabLines[i] = line;
            var lp = Skin.Lp(-2, -2);
            lp.RightMargin = Skin.Dp(22);
            tabs.AddView(cell, lp);
        }
        var tabsScroll = _tabsScroll = new HorizontalScrollView(host) { HorizontalScrollBarEnabled = false };
        tabsScroll.AddView(tabs);
        var tabsLp = Skin.Lp(-1, -2);
        tabsLp.SetMargins(Skin.Dp(20), 0, Skin.Dp(12), 0);
        _column.AddView(tabsScroll, tabsLp);
        var divider = new View(host);
        divider.SetBackgroundColor(new Color(unchecked((int)0x1AFFFFFF)));
        _column.AddView(divider, Skin.Lp(-1, Math.Max(1, Skin.Dp(1))));

        // ── шапка вложенного списка ─────────────────────────────────────────────
        _drillHeader = Skin.Row2();
        _drillHeader.Visibility = ViewStates.Gone;
        var back = new IconButton(host, Icon.Back);
        back.Clicked += () => { _drill = null; Refresh(animateBack: true); };
        _drillHeader.AddView(back, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        var drillText = Skin.Column();
        _drillTitle = Skin.Label("", 16, Skin.Text);
        _drillTitle.SetSingleLine(true);
        _drillTitle.Ellipsize = TextUtils.TruncateAt.End;
        _drillSubtitle = Skin.Label("", 11.5f, unchecked((int)0x80FFFFFF));
        _drillSubtitle.SetSingleLine(true);
        _drillSubtitle.Ellipsize = TextUtils.TruncateAt.End;
        drillText.AddView(_drillTitle);
        drillText.AddView(_drillSubtitle);
        var drillTextLp = Skin.Lp(0, -2, 1f);
        drillTextLp.SetMargins(Skin.Dp(6), 0, Skin.Dp(8), 0);
        _drillHeader.AddView(drillText, drillTextLp);
        _byNumber = Skin.Pill(Tr.S(Resource.String.order_reset), () =>
        {
            if (_drill is null) return;
            _hub.ResetAlbumOrder(_drill);
            Refresh();
        });
        _drillHeader.AddView(_byNumber);
        var listen = Skin.Pill(Tr.S(Resource.String.listen), () =>
        {
            if (_tracks.Count > 0) PlayRequested?.Invoke(_tracks, 0);
        });
        ((LinearLayout.LayoutParams)listen.LayoutParameters!).RightMargin = 0;
        _drillHeader.AddView(listen);
        var drillLp = Skin.Lp(-1, -2);
        drillLp.SetMargins(Skin.Dp(8), Skin.Dp(6), Skin.Dp(16), Skin.Dp(2));
        _column.AddView(_drillHeader, drillLp);

        _streamBar = Skin.Row2();
        _streamBar.Visibility = ViewStates.Gone;
        _streamBar.AddView(Skin.Pill("+  " + Tr.S(Resource.String.stream_add), () => EditStream(null)));
        var streamLp = Skin.Lp(-1, -2);
        streamLp.SetMargins(Skin.Dp(16), Skin.Dp(10), Skin.Dp(16), Skin.Dp(4));
        _column.AddView(_streamBar, streamLp);

        // ── список / пустое состояние ───────────────────────────────────────────
        // страницы листаются пальцем вбок; внутри альбома свайп вправо — назад
        var stage = new PageStage(host) { CanStart = () => !_dragger!.Active && !SearchOpen };
        stage.Dragging += PageDrag;
        stage.Released += PageReleased;
        _list = new ListView(host)
        {
            Divider = null,
            DividerHeight = 0,
            CacheColorHint = Color.Transparent,
            VerticalScrollBarEnabled = false,
            Selector = new Android.Graphics.Drawables.ColorDrawable(Color.Transparent)
        };
        _list.SetClipToPadding(false);
        _list.SetPadding(0, Skin.Dp(4), 0, Skin.Dp(8));
        _adapter = new RowsAdapter(this);
        _list.Adapter = _adapter;
        stage.AddView(_list, new FrameLayout.LayoutParams(-1, -1));

        _empty = Skin.Column();
        _empty.SetGravity(GravityFlags.Center);
        _empty.SetPadding(Skin.Dp(30), 0, Skin.Dp(30), 0);
        _empty.Visibility = ViewStates.Gone;
        _emptyText = Skin.Label(Tr.S(Resource.String.library_empty), 16, Skin.Text, Skin.Light);
        _emptyText.Gravity = GravityFlags.Center;
        _emptyHint = Skin.Label("", 12.5f, unchecked((int)0x80FFFFFF));
        _emptyHint.Gravity = GravityFlags.Center;
        _emptyHint.SetPadding(0, Skin.Dp(8), 0, Skin.Dp(18));
        _emptyButton = Skin.Pill(Tr.S(Resource.String.add_music_folder), () => AddFolderRequested?.Invoke());
        ((LinearLayout.LayoutParams)_emptyButton.LayoutParameters!).RightMargin = 0;
        _empty.AddView(_emptyText);
        _empty.AddView(_emptyHint);
        _empty.AddView(_emptyButton);
        stage.AddView(_empty, new FrameLayout.LayoutParams(-1, -1));

        _scanStatus = Skin.Label("", 11.5f, unchecked((int)0x80FFFFFF));
        var scanLp = new FrameLayout.LayoutParams(-2, -2, GravityFlags.Bottom | GravityFlags.CenterHorizontal);
        scanLp.BottomMargin = Skin.Dp(8);
        stage.AddView(_scanStatus, scanLp);
        _column.AddView(stage, Skin.Lp(-1, 0, 1f));

        // ── мини-плеер: золотая полоса 2 сверху, обложка 48, название, ◀◀ ▶ ▶▶ ──
        var miniFrame = new SwipeLayout(host, -1);
        miniFrame.Dragging += dy => MiniDragging?.Invoke(dy);
        miniFrame.Released += (dy, v) => MiniReleased?.Invoke(dy, v);
        miniFrame.SetBackgroundColor(new Color(unchecked((int)0xF2161616)));
        var miniBorder = new View(host);
        miniBorder.SetBackgroundColor(new Color(unchecked((int)0x1FFFFFFF)));
        miniFrame.AddView(miniBorder, new FrameLayout.LayoutParams(-1, Math.Max(1, Skin.Dp(1)), GravityFlags.Top));
        _miniProgress = new View(host) { PivotX = 0f, ScaleX = 0f };
        _miniProgress.SetBackgroundColor(new Color(Skin.Accent));
        miniFrame.AddView(_miniProgress, new FrameLayout.LayoutParams(-1, Skin.Dp(2), GravityFlags.Top));

        _mini = Skin.Row2();
        _mini.SetPadding(Skin.Dp(12), Skin.Dp(10), Skin.Dp(8), Skin.Dp(10));
        var miniCoverFrame = new FrameLayout(host);
        miniCoverFrame.Background = Skin.Round(unchecked((int)0xFF2A2A2A), 5);
        miniCoverFrame.ClipToOutline = true;
        _miniCover = new ImageView(host);
        _miniCover.SetScaleType(ImageView.ScaleType.CenterCrop);
        miniCoverFrame.AddView(_miniCover, new FrameLayout.LayoutParams(-1, -1));
        _mini.AddView(miniCoverFrame, Skin.Lp(Skin.Dp(48), Skin.Dp(48)));
        var miniText = Skin.Column();
        _miniTitle = Skin.Label("", 14, Skin.Text);
        _miniTitle.SetSingleLine(true);
        _miniTitle.Ellipsize = TextUtils.TruncateAt.End;
        _miniArtist = Skin.Label("", 12, unchecked((int)0x99FFFFFF));
        _miniArtist.SetSingleLine(true);
        _miniArtist.Ellipsize = TextUtils.TruncateAt.End;
        _miniArtist.SetPadding(0, Skin.Dp(2), 0, 0);
        miniText.AddView(_miniTitle);
        miniText.AddView(_miniArtist);
        var miniTextLp = Skin.Lp(0, -2, 1f);
        miniTextLp.SetMargins(Skin.Dp(12), 0, Skin.Dp(6), 0);
        _mini.AddView(miniText, miniTextLp);
        var miniPrev = new IconButton(host, "prev", 38);
        miniPrev.Clicked += () => _hub.Previous();
        _mini.AddView(miniPrev, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        _miniPlay = new IconButton(host, "play", 46);
        _miniPlay.Clicked += () => { _hub.TogglePlay(); UpdateMiniPlayer(); };
        var miniPlayLp = Skin.Lp(Skin.Dp(46), Skin.Dp(46));
        miniPlayLp.LeftMargin = miniPlayLp.RightMargin = Skin.Dp(2);
        _mini.AddView(_miniPlay, miniPlayLp);
        var miniNext = new IconButton(host, "next", 38);
        miniNext.Clicked += () => _hub.Next();
        _mini.AddView(miniNext, Skin.Lp(Skin.Dp(40), Skin.Dp(40)));
        miniFrame.AddView(_mini, new FrameLayout.LayoutParams(-1, -2));
        miniFrame.Clickable = true;
        miniFrame.Click += (_, _) => MiniPlayerClicked?.Invoke();
        miniFrame.Visibility = ViewStates.Gone;
        _column.AddView(miniFrame, Skin.Lp(-1, -2));
        MiniFrame = miniFrame;

        Root.ViewTreeObserver!.GlobalLayout += (_, _) =>
        {
            float widthDp = Root.Width / Skin.Density;
            int columns = widthDp < 640 ? 2 : widthDp < 960 ? 3 : 4;
            if (columns != _columns && Root.Width > 0)
            {
                _columns = columns;
                _adapter.NotifyDataSetChanged();
            }
        };

        _list.ItemClick += (_, e) => OnRowClick(e.Position);
        _dragger = new RowDragger(_list, Root, (from, to) =>
        {
            if (from != to && _drill is { Kind: GroupKind.Album }) _hub.MoveInAlbum(_drill.Key, _tracks, from, to);
            Refresh();
        });
        _list.ItemLongClick += (_, e) =>
        {
            if (_drill is { Kind: GroupKind.Album }) _dragger.Lift(e.Position, e.View!);
            else OnRowLongClick(e.Position, e.View!);
        };
        SetTab(0);
    }

#if TESTBUILD
    internal void OpenAlbumForTest(string title) { _tab = 1; if (_hub.Albums.FirstOrDefault(g => g.Title == title) is { } g) Drill(g); }
#endif

    private FrameLayout MiniFrame { get; }

    /// <summary>Место маленькой обложки (null — мини-плеера нет).</summary>
    public Android.Graphics.RectF? MiniCoverRect(View ancestor)
        => MiniFrame.Visibility == ViewStates.Visible ? CoverFlight.RectIn((View)_miniCover.Parent!, ancestor) : null;

    /// <summary>Обложка сейчас в полёте: её место в мини-плеере пустует.</summary>
    public void SetMiniCoverAway(bool away) => _miniCover.Visibility = away ? ViewStates.Invisible : ViewStates.Visible;

    /// <summary>Отступы под строку состояния (шапка) и панель навигации (мини-плеер).</summary>
    public void ApplyInsets(int top, int bottom)
    {
        _column.SetPadding(0, top, 0, 0);
        MiniFrame.SetPadding(0, 0, 0, bottom);
        _list.SetPadding(0, Skin.Dp(4), 0, Skin.Dp(8) + (MiniFrame.Visibility == ViewStates.Visible ? 0 : bottom));
    }

    public bool SearchOpen => _searchBar.Visibility == ViewStates.Visible;
    public bool Drilled => _drill is not null;

    /// <summary>«Назад» внутри библиотеки: закрыть поиск или выйти из альбома/папки.</summary>
    public bool Back()
    {
        if (SearchOpen) { CloseSearch(); return true; }
        if (_drill is not null) { _drill = null; Refresh(animateBack: true); return true; }
        return false;
    }

    public void SetTab(int tab)
    {
        _tab = tab;
        _drill = null;
        Refresh();
    }

    private void OpenSearch()
    {
        _title.Visibility = ViewStates.Invisible;
        _searchButton.Visibility = ViewStates.Gone;
        _searchBar.Visibility = ViewStates.Visible;
        _tab = 0;
        _drill = null;
        _searchBox.RequestFocus();
        var ime = (InputMethodManager?)_host.GetSystemService(Context.InputMethodService);
        ime?.ShowSoftInput(_searchBox, ShowFlags.Implicit);
        Refresh();
    }

    private void CloseSearch()
    {
        var ime = (InputMethodManager?)_host.GetSystemService(Context.InputMethodService);
        ime?.HideSoftInputFromWindow(_searchBox.WindowToken, HideSoftInputFlags.None);
        _searchBox.Text = "";
        _query = "";
        _searchBar.Visibility = ViewStates.Gone;
        _title.Visibility = ViewStates.Visible;
        _searchButton.Visibility = ViewStates.Visible;
        Refresh();
    }

    // ── содержимое ──────────────────────────────────────────────────────────────
    public void Refresh(bool animateBack = false)
    {
        bool drilled = _drill is not null;
        for (int i = 0; i < _tabTexts.Length; i++)
        {
            bool active = i == _tab;
            _tabTexts[i].SetTextColor(new Color(active ? Skin.Text : unchecked((int)0x80FFFFFF)));
            if (active && _shownTab != _tab)
            {
                _tabLines[i].Animate()!.Alpha(1f).ScaleX(1f).SetDuration(280)
                    .SetInterpolator(new Android.Views.Animations.DecelerateInterpolator(1.5f))!.Start();
            }
            else if (!active)
            {
                _tabLines[i].Animate()!.Alpha(0f).ScaleX(0.2f).SetDuration(150).Start();
            }
        }
        if (_shownTab != _tab && _tabCells[_tab] is { } shown)
            _tabsScroll.Post(() => _tabsScroll.SmoothScrollTo(Math.Max(0, shown.Left - Skin.Dp(40)), 0));
        _shownTab = _tab;
#if TESTBUILD
        Files.Log($"pages: tab {_tab}");
#endif

        _drillHeader.Visibility = drilled ? ViewStates.Visible : ViewStates.Gone;
        _streamBar.Visibility = InStreams ? ViewStates.Visible : ViewStates.Gone;
        if (_dragger.Active) return;                   // строку держат пальцем: список обновится, когда её отпустят
        if (drilled && _drill!.Key.Length > 0)         // библиотеку пересобрали — берём свежую группу
            _drill = _hub.Albums.FirstOrDefault(g => g.Key == _drill.Key) ?? _drill;
        _byNumber.Visibility = drilled && _hub.AlbumOrders.ContainsKey(_drill!.Key) ? ViewStates.Visible : ViewStates.Gone;
        if (drilled)
        {
            _drillTitle.Text = _drill!.Title;
            _drillSubtitle.Text = _drill.Subtitle.Length > 0
                ? _drill.Subtitle + " · " + Tr.Tracks(_drill.Tracks.Count)
                : Tr.Tracks(_drill.Tracks.Count);
        }

        _grid = false;
        _groups = new List<LibraryGroup>();
        _tracks = new List<LibraryTrack>();
        _archive = new List<Hoditman.Core.Sound.TrackWear.Entry>();
        if (drilled)
        {
            _tracks = _drill!.Tracks.ToList();
        }
        else if (_query.Trim().Length > 0)
        {
            string q = _query.Trim();
            _tracks = _hub.SortedTracks.Where(t => Has(t.FileTitle, q) || Has(t.Artist, q) || Has(t.Album, q)).ToList();
        }
        else
        {
            switch (_tab)
            {
                case 0: _tracks = _hub.SortedTracks.ToList(); break;
                case 1: _grid = true; _groups = _hub.Albums.ToList(); break;
                case 2: _groups = _hub.Artists.ToList(); break;
                case 3: _groups = _hub.Folders.ToList(); break;
                case 4: _tracks = _hub.FavoriteTracks(); break;
                case StreamsTab: _tracks = _hub.StreamTracks(); break;
                default: (_tracks, _archive) = Archived(); break;
            }
        }

        bool empty = _tracks.Count == 0 && _groups.Count == 0;
        _adapter.NotifyDataSetChanged();
        _list.Visibility = empty ? ViewStates.Gone : ViewStates.Visible;
        _empty.Visibility = empty ? ViewStates.Visible : ViewStates.Gone;
        _emptyButton.Visibility = ViewStates.Gone;

        if (empty)
        {
            if (InStreams)
            {
                _emptyText.Text = Tr.S(Resource.String.streams_empty);
                _emptyHint.Text = Tr.S(Resource.String.streams_empty_hint);
            }
            else if (_hub.IsScanning)
            {
                _emptyText.Text = Tr.S(Resource.String.scanning_title);
                _emptyHint.Text = _hub.LibraryScanStatus;
            }
            else if (_query.Trim().Length > 0)
            {
                _emptyText.Text = Tr.S(Resource.String.nothing_found);
                _emptyHint.Text = Tr.S(Resource.String.try_another);
            }
            else if (!drilled && _tab == 5)
            {
                _emptyText.Text = Tr.S(Resource.String.archive_empty);
                _emptyHint.Text = Tr.S(Resource.String.archive_empty_hint);
            }
            else if (!drilled && _tab == 4)
            {
                _emptyText.Text = Tr.S(Resource.String.no_favorites);
                _emptyHint.Text = Tr.S(Resource.String.favorites_hint);
            }
            else
            {
                _emptyText.Text = Tr.S(Resource.String.library_empty);
                _emptyHint.Text = Tr.S(Resource.String.library_empty_hint);
                _emptyButton.Visibility = ViewStates.Visible;
            }
        }
        _scanStatus.Text = _hub.IsScanning && !empty ? _hub.LibraryScanStatus : "";

        if (animateBack)
        {
            _list.TranslationX = -Skin.Dp(30);
            _list.Alpha = 0.4f;
            _list.Animate()!.TranslationX(0).Alpha(1f).SetDuration(220).Start();
        }
    }

    // ── листание страниц ───────────────────────────────────────────────────────
    /// <summary>Куда уйдёт свайп со смещением <paramref name="offset"/>: −1/+1 — соседняя вкладка, 2 — назад из альбома, 0 — некуда.</summary>
    private int PageTarget(float offset)
    {
        if (_drill is not null) return offset > 0 ? 2 : 0;
        int to = _tab + (offset < 0 ? 1 : -1);
        return to >= 0 && to < _tabTexts.Length ? to - _tab : 0;
    }

    private View[] Pages => new View[] { _list, _empty };

    private void PageDrag(float offset)
    {
        // есть куда — страница идёт за пальцем; некуда — тянется резинкой
        float x = PageTarget(offset) != 0 ? offset : offset * 0.22f;
        float fade = 1f - 0.5f * Math.Min(1f, Math.Abs(x) / Math.Max(1f, Root.Width));
        foreach (var page in Pages) { page.Animate()!.Cancel(); page.TranslationX = x; page.Alpha = fade; }
    }

    private void PageReleased(float offset, float velocity)
    {
        int target = PageTarget(offset);
        float width = Math.Max(1f, Root.Width);
        bool flick = Math.Abs(velocity) > 900 && Math.Sign(velocity) == Math.Sign(offset);
        if (target == 0 || (Math.Abs(offset) < width * 0.22f && !flick))
        {
            foreach (var page in Pages) page.Animate()!.TranslationX(0).Alpha(1f).SetDuration(200).Start();
            return;
        }
        float side = Math.Sign(offset);
        _list.Animate()!.TranslationX(side * width * 0.5f).Alpha(0f).SetDuration(130).WithEndAction(new Java.Lang.Runnable(() =>
        {
            if (target == 2) _drill = null;
            else { _tab += target; _drill = null; }
            Refresh();
            _list.SetSelection(0);
            foreach (var page in Pages)
            {
                page.TranslationX = -side * width * 0.3f;
                page.Alpha = 0.3f;
                page.Animate()!.TranslationX(0).Alpha(1f).SetDuration(220)
                    .SetInterpolator(new Android.Views.Animations.DecelerateInterpolator(1.6f))!.Start();
            }
        }))!.Start();
        _empty.Animate()!.TranslationX(side * width * 0.5f).Alpha(0f).SetDuration(130).Start();
    }

    /// <summary>Слой под списком: перехватывает движение пальца вбок, вертикаль оставляет списку.</summary>
    private sealed class PageStage : FrameLayout
    {
        private readonly int _slop;
        private float _x0, _y0;
        private bool _tracking, _dragging;
        private VelocityTracker? _velocity;

        public Func<bool>? CanStart { get; set; }
        public event Action<float>? Dragging;
        public event Action<float, float>? Released;

        public PageStage(Context context) : base(context) => _slop = ViewConfiguration.Get(context)!.ScaledTouchSlop;

        private bool Track(MotionEvent e)
        {
            switch (e.ActionMasked)
            {
                case MotionEventActions.Down:
                    (_x0, _y0) = (e.RawX, e.RawY);
                    _tracking = CanStart?.Invoke() ?? true;
                    _dragging = false;
                    _velocity?.Recycle();
                    _velocity = VelocityTracker.Obtain();
                    _velocity!.AddMovement(e);
                    break;
                case MotionEventActions.Move:
                    if (!_tracking || _dragging) break;
                    _velocity?.AddMovement(e);
                    float dx = e.RawX - _x0, dy = e.RawY - _y0;
                    if (Math.Abs(dy) > _slop * 1.5f && Math.Abs(dy) > Math.Abs(dx)) _tracking = false;      // список листают вверх-вниз
                    else if (Math.Abs(dx) > _slop * 1.5f && Math.Abs(dx) > Math.Abs(dy) * 1.6f)
                    {
                        _dragging = true;
                        Parent?.RequestDisallowInterceptTouchEvent(true);
                    }
                    break;
                case MotionEventActions.Up:
                case MotionEventActions.Cancel:
                    _tracking = false;
                    break;
            }
            return _dragging;
        }

        public override bool OnInterceptTouchEvent(MotionEvent? e) => e is not null && Track(e);

        public override bool OnTouchEvent(MotionEvent? e)
        {
            if (e is null) return false;
            if (!_dragging) { Track(e); return true; }          // пустая страница: палец ловим сами
            _velocity?.AddMovement(e);
            float side = e.RawX - _x0;
            side -= Math.Sign(side) * Math.Min(_slop * 1.5f, Math.Abs(side));
            switch (e.ActionMasked)
            {
                case MotionEventActions.Move:
                    Dragging?.Invoke(side);
                    break;
                case MotionEventActions.Up:
                case MotionEventActions.Cancel:
                    _velocity?.ComputeCurrentVelocity(1000);
                    float v = e.ActionMasked == MotionEventActions.Cancel ? 0 : _velocity?.XVelocity ?? 0;
                    _dragging = _tracking = false;
                    _velocity?.Recycle();
                    _velocity = null;
                    Released?.Invoke(e.ActionMasked == MotionEventActions.Cancel ? 0 : side, v);
                    break;
            }
            return true;
        }
    }

    private static bool Has(string? text, string query)
        => !string.IsNullOrEmpty(text) && text.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Перерисовать строки (сменился играющий трек, подтянулись обложки).</summary>
    public void Invalidate() => _adapter.NotifyDataSetChanged();

    private bool InStreams => _drill is null && _query.Trim().Length == 0 && _tab == StreamsTab;

    /// <summary>Новая ссылка или новое имя станции. Подключения здесь нет: оно только при прослушивании.</summary>
    private void EditStream(Hoditman.Core.Streams.RadioStation? station)
    {
        var form = Skin.Column();
        form.SetPadding(Skin.Dp(22), Skin.Dp(12), Skin.Dp(22), 0);
        EditText Field(int hint, string text)
        {
            var box = new EditText(_host) { Hint = Tr.S(hint), Text = text };
            box.SetSingleLine(true);
            box.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
            box.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(Skin.Accent));
            form.AddView(box, Skin.Lp(-1, -2));
            return box;
        }
        var link = station is null ? Field(Resource.String.stream_link, "") : null;
        if (link is not null) link.InputType = InputTypes.ClassText | InputTypes.TextVariationUri;
        var name = Field(Resource.String.stream_name, station?.Name ?? "");
        var dialog = Dialogs.Show(_host, Tr.S(station is null ? Resource.String.stream_add : Resource.String.stream_rename), null, form, Tr.S(Resource.String.stream_save), () =>
        {
            if (station is not null) _hub.RenameStream(station, name.Text ?? "");
            else
            {
                if (Hoditman.Core.Streams.RadioLink.Clean(link!.Text) is not { } url) { link.Error = Tr.S(Resource.String.stream_bad_link); return false; }
                _hub.AddStream(url, name.Text ?? "");
            }
            Refresh();
            return true;
        });
        dialog.Window?.SetSoftInputMode(SoftInput.StateVisible);
        (link ?? name).RequestFocus();
    }

    private bool InArchive => _drill is null && _query.Trim().Length == 0 && _tab == 5;

    /// <summary>Треки с историей плёнки и их записи; трек ищется в библиотеке по тому же ключу, что у износа.</summary>
    private (List<LibraryTrack>, List<Hoditman.Core.Sound.TrackWear.Entry>) Archived()
    {
        var byKey = new Dictionary<string, LibraryTrack>(StringComparer.Ordinal);
        foreach (var t in _hub.SortedTracks.Concat(_hub.Queue))        // и треки, открытые мимо библиотеки
        {
            byKey.TryAdd(Hoditman.Core.Sound.TrackWear.KeyOf(t.Artist, t.Title, t.FileName), t);
            byKey.TryAdd(Hoditman.Core.Sound.TrackWear.KeyOf("", "", t.FileName), t);
            byKey.TryAdd(Hoditman.Core.Sound.TrackWear.KeyOf(t.Artist, t.FileTitle, t.FileName), t);
        }
        var tracks = new List<LibraryTrack>();
        var entries = new List<Hoditman.Core.Sound.TrackWear.Entry>();
        foreach (var e in _hub.Engine.Wear.Archive())
            if (byKey.TryGetValue(e.Key, out var t)) { tracks.Add(t); entries.Add(e); }
        return (tracks, entries);
    }

    /// <summary>«Прослушано 12 · обрывов 2 · кассету меняли 3».</summary>
    private static string ArchiveLine(Hoditman.Core.Sound.TrackWear.Entry e)
        => Tr.F(Resource.String.archive_line, e.Plays, e.AllTears, e.Changes);

    /// <summary>Нажали на трек в архиве: слушать, что на нынешней кассете, вернуть одну из старых.</summary>
    private void ArchiveMenu(int position, View row)
    {
        var e = _archive[position];
        var items = new List<(string?, Action?)>
        {
            (Tr.S(Resource.String.archive_listen), () => PlayRequested?.Invoke(_tracks, position)),
            (null, null),
            (Tr.F(Resource.String.archive_now, e.Plays, e.Tears, e.Splices), null)
        };
        for (int i = 0; i < e.Old.Count; i++)
        {
            int index = i;
            var tape = e.Old[i];
            items.Add((Tr.F(Resource.String.archive_restore, tape.Retired.ToString("d"), tape.Plays, tape.Tears), () =>
            {
                _hub.Engine.Wear.Restore(e.Key, index);
                _hub.ApplySound();
                Refresh();
            }));
        }
        Popups.ShowLight(row, items);
    }

    private void OnRowClick(int position)
    {
        if (_grid) return;   // в сетке нажимается плитка, а не строка
        if (InArchive) { if (position < _archive.Count && _list.GetChildAt(position - _list.FirstVisiblePosition) is { } row) ArchiveMenu(position, row); return; }
        if (_groups.Count > 0)
        {
            if (position < _groups.Count) Drill(_groups[position]);
            return;
        }
        if (position < _tracks.Count) PlayRequested?.Invoke(_tracks, position);
    }

    private void Drill(LibraryGroup group)
    {
        _drill = group;
        Refresh();
        _list.SetSelection(0);
        _list.TranslationX = Skin.Dp(30);
        _list.Alpha = 0.4f;
        _list.Animate()!.TranslationX(0).Alpha(1f).SetDuration(220).Start();
    }

    /// <summary>Долгое нажатие на папку — как правый клик в Windows: убрать папку или очистить библиотеку.</summary>
    private void OnRowLongClick(int position, View row)
    {
        if (InArchive && position < _archive.Count)
        {
            string key = _archive[position].Key;
            Popups.ShowLight(row, new List<(string?, Action?)>
            {
                (Tr.S(Resource.String.archive_forget), () => { _hub.Engine.Wear.Forget(key); _hub.ApplySound(); Refresh(); }),
                (null, null),
                (Tr.S(Resource.String.files_not_deleted), null)
            });
            return;
        }
        if (InStreams && position < _tracks.Count)
        {
            string url = _tracks[position].Uri;
            Popups.ShowLight(row, new List<(string?, Action?)>
            {
                (Tr.S(Resource.String.stream_rename), () => EditStream(_hub.Streams.Find(s => s.Url == url))),
                (Tr.S(Resource.String.stream_delete), () => { _hub.RemoveStream(url); Refresh(); })
            });
            return;
        }
        if (_grid || position >= _groups.Count) return;
        var group = _groups[position];
        if (group.Kind != GroupKind.Folder) return;
        string folder = group.Tracks.FirstOrDefault()?.Folder ?? group.Title;
        Popups.ShowLight(row, new List<(string?, Action?)>
        {
            (Tr.F(Resource.String.hide_folder, group.Title), () => { _hub.SetFolderHidden(folder, true); Refresh(); }),
            (Tr.S(Resource.String.choose_folders), () => FoldersRequested?.Invoke()),
            (null, null),
            (Tr.S(Resource.String.files_not_deleted), null)
        });
    }

    // ── мини-плеер ──────────────────────────────────────────────────────────────
    public void UpdateMiniPlayer(string? title = null, string? artist = null)
    {
        var track = _hub.Current;
        bool has = track is not null;
        bool wasVisible = MiniFrame.Visibility == ViewStates.Visible;
        MiniFrame.Visibility = has ? ViewStates.Visible : ViewStates.Gone;
        if (wasVisible != has) _list.RequestLayout();
        if (!has) return;

        _miniTitle.Text = title ?? (_hub.TagTitle.Length > 0 ? _hub.TagTitle : track!.FileTitle);
        _miniArtist.Text = artist ?? (_hub.TagArtist.Length > 0 ? _hub.TagArtist : track!.Artist);
        Images.LoadInto(_miniCover, _hub.CoverPath ?? track!.Cover, Skin.Dp(48), Assets.Bitmap("ui/no_track.png"));

        bool playing = _hub.IsPlaying;
        if (_miniPlaying != playing)
        {
            _miniPlay.SetAsset(playing ? "pause" : "play");
            _miniPlaying = playing;
        }
    }

    public void UpdateMiniProgress()
    {
        double d = _hub.Duration;
        _miniProgress.ScaleX = d > 0 ? (float)Math.Clamp(_hub.Position / d, 0, 1) : 0f;
        bool playing = _hub.IsPlaying;
        if (_miniPlaying != playing)
        {
            _miniPlay.SetAsset(playing ? "pause" : "play");
            _miniPlaying = playing;
        }
    }

    // ── строки ──────────────────────────────────────────────────────────────────
    private sealed class RowsAdapter : BaseAdapter
    {
        private readonly LibraryScreen _s;

        public RowsAdapter(LibraryScreen screen) { _s = screen; }

        public override int Count => _s._grid
            ? (int)Math.Ceiling(_s._groups.Count / (double)_s._columns)
            : (_s._groups.Count > 0 ? _s._groups.Count : _s._tracks.Count);

        public override int ViewTypeCount => 3;

        public override int GetItemViewType(int position) => _s._grid ? 2 : _s._groups.Count > 0 ? 1 : 0;

        public override Java.Lang.Object? GetItem(int position) => null;

        public override long GetItemId(int position) => position;

        public override bool IsEnabled(int position) => !_s._grid;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var context = _s._host;
            if (_s._grid)
            {
                var row = convertView as AlbumRow;
                if (row is null || row.Columns != _s._columns) row = new AlbumRow(context, _s._columns, g => _s.Drill(g));
                row.Bind(_s._groups, position * _s._columns);
                return row;
            }
            var line = convertView as LibraryRow ?? new LibraryRow(context);
            if (_s._groups.Count > 0) line.Bind(_s._groups[position]);
            else
            {
                var track = _s._tracks[position];
                bool album = _s._drill is { Kind: GroupKind.Album };
                line.Bind(track, PlayerHub.SameTrack(track, _s._hub.Current),
                          album ? Hoditman.Core.Library.AlbumOrder.Label(track.Number, _s._tracks.Any(t => t.Number >= 2000)) : "",
                          _s.InArchive && position < _s._archive.Count ? ArchiveLine(_s._archive[position]) : null);
            }
            _s._dragger.Apply(line, position);
            return line;
        }
    }
}

/// <summary>
/// Строка «стеклянного» списка (GlassList): отступ 8×1, скругление 10, внутренний отступ 10,
/// высота 60, при нажатии — #14FFFFFF. Трек: обложка 46 (скругление 5), название 14,
/// подпись 11.5 #80FFFFFF; играющий — золотом и с тремя полосками. Группа: круг (исполнитель)
/// или квадрат (папка) и шеврон.
/// </summary>
public sealed class LibraryRow : FrameLayout
{
    private readonly FrameLayout _thumb;
    private readonly ImageView _image;
    private readonly TextView _initial;
    private readonly TextView _title;
    private readonly TextView _subtitle;
    private readonly PlayingBars _bars;
    private readonly IconView _chevron;

    public LibraryRow(Context context) : base(context)
    {
        LayoutParameters = new AbsListView.LayoutParams(-1, Skin.Dp(62));
        var inner = Skin.Row2();
        inner.Background = Skin.Pressable(null, Skin.Round(unchecked((int)0x14FFFFFF), 10));
        inner.SetPadding(Skin.Dp(10), 0, Skin.Dp(10), 0);
        inner.DuplicateParentStateEnabled = true;
        var innerLp = new FrameLayout.LayoutParams(-1, -1);
        innerLp.SetMargins(Skin.Dp(8), Skin.Dp(1), Skin.Dp(8), Skin.Dp(1));
        AddView(inner, innerLp);

        _thumb = new FrameLayout(context) { ClipToOutline = true };
        _image = new ImageView(context);
        _image.SetScaleType(ImageView.ScaleType.CenterCrop);
        _thumb.AddView(_image, new FrameLayout.LayoutParams(-1, -1));
        _initial = Skin.Label("", 18, unchecked((int)0xB3FFFFFF), Skin.Light);
        _initial.Gravity = GravityFlags.Center;
        _thumb.AddView(_initial, new FrameLayout.LayoutParams(-1, -1));
        inner.AddView(_thumb, Skin.Lp(Skin.Dp(46), Skin.Dp(46)));

        var text = Skin.Column();
        _title = Skin.Label("", 14, Skin.Text);
        _title.SetSingleLine(true);
        _title.Ellipsize = TextUtils.TruncateAt.End;
        _subtitle = Skin.Label("", 11.5f, unchecked((int)0x80FFFFFF));
        _subtitle.SetSingleLine(true);
        _subtitle.Ellipsize = TextUtils.TruncateAt.End;
        _subtitle.SetPadding(0, Skin.Dp(3), 0, 0);
        text.AddView(_title);
        text.AddView(_subtitle);
        var textLp = Skin.Lp(0, -2, 1f);
        textLp.SetMargins(Skin.Dp(14), 0, Skin.Dp(8), 0);
        inner.AddView(text, textLp);

        _bars = new PlayingBars(context);
        var barsLp = Skin.Lp(Skin.Dp(15), Skin.Dp(16));
        barsLp.RightMargin = Skin.Dp(6);
        inner.AddView(_bars, barsLp);
        _chevron = new IconView(context, Icon.Chevron, unchecked((int)0x66FFFFFF));
        var chevLp = Skin.Lp(Skin.Dp(12), Skin.Dp(16));
        chevLp.RightMargin = Skin.Dp(6);
        inner.AddView(_chevron, chevLp);
    }

    /// <param name="number">Номер в альбоме (пусто — не показывать).</param>
    public void Bind(LibraryTrack track, bool current, string number = "", string? note = null)
    {
        _thumb.Background = Skin.Round(unchecked((int)0xFF2A2A2A), 5);
        _initial.Visibility = ViewStates.Gone;
        _image.Alpha = track.Cover is null ? 0.8f : 1f;
        Images.LoadInto(_image, track.Cover, Skin.Dp(46), Assets.Bitmap("ui/no_track.png"));
        _title.Text = track.FileTitle;
        _title.SetTextColor(new Color(current ? Skin.Accent : Skin.Text));
        _subtitle.Text = note ?? (number.Length > 0 ? number + " · " + track.Subtitle : track.Subtitle);
        _bars.Visibility = current ? ViewStates.Visible : ViewStates.Gone;
        _chevron.Visibility = ViewStates.Gone;
    }

    public void Bind(LibraryGroup group)
    {
        bool folder = group.Kind == GroupKind.Folder;
        _thumb.Background = folder ? Skin.Round(unchecked((int)0xFF2A2A2A), 5) : Skin.Circle(unchecked((int)0xFF2E2E2E));
        _image.Alpha = 1f;
        if (folder && group.Cover is null)
            Images.LoadInto(_image, null, 0, Assets.Bitmap("ui/no_track.png"));
        else
            Images.LoadInto(_image, group.Cover, Skin.Dp(46), null);
        _initial.Text = group.Initial;
        _initial.Visibility = !folder && group.Cover is null ? ViewStates.Visible : ViewStates.Gone;
        _title.Text = group.Title;
        _title.SetTextColor(new Color(Skin.Text));
        _subtitle.Text = group.Subtitle.Length > 0
            ? group.Subtitle + " · " + Tr.Tracks(group.Tracks.Count)
            : Tr.Tracks(group.Tracks.Count);
        _bars.Visibility = ViewStates.Gone;
        _chevron.Visibility = ViewStates.Visible;
    }

    /// <summary>
    /// «Играет сейчас»: три золотые полоски, которые прыгают под музыку — низ, середина и верх
    /// по уровням из звукового движка. На паузе опускаются.
    /// </summary>
    private sealed class PlayingBars : View
    {
        private readonly Paint _paint = Skin.Fill(Skin.Accent);
        private readonly float[] _shown = { 0.6f, 1f, 0.4f };
        // верх в музыке тише низа: подтягиваем, чтобы полоски двигались одинаково живо
        private static readonly float[] BoostDb = { 0f, 4f, 12f };
        private static readonly float[] Idle = { 0.2f, 0.2f, 0.2f };
        private long _last;

        public PlayingBars(Context context) : base(context) { }

        // Цикл анимации сам останавливается, когда на паузе полоски опустились. Снятие паузы
        // должно его разбудить — иначе после паузы полоски стоят до перерисовки списка.
        // Событие приходит и из звукового потока: PostInvalidateOnAnimation можно звать откуда угодно.
        private void OnStateChanged(object? sender, EventArgs e) => PostInvalidateOnAnimation();

        protected override void OnAttachedToWindow()
        {
            base.OnAttachedToWindow();
            PlayerHub.Instance.StateChanged += OnStateChanged;
            PostInvalidateOnAnimation();
        }

        protected override void OnDetachedFromWindow()
        {
            PlayerHub.Instance.StateChanged -= OnStateChanged;
            base.OnDetachedFromWindow();
        }

        protected override void OnDraw(Canvas canvas)
        {
            base.OnDraw(canvas);
            long now = Android.OS.SystemClock.UptimeMillis();
            float dt = _last == 0 ? 0.016f : Math.Clamp((now - _last) / 1000f, 0.001f, 0.1f);
            _last = now;

            var hub = PlayerHub.Instance;
            bool playing = hub.IsPlaying;
            var levels = playing ? hub.Engine.Levels : null;
            bool moving = false;
            for (int i = 0; i < 3; i++)
            {
                float target = Idle[i];
                if (levels is not null)
                {
                    double db = 20 * Math.Log10(Math.Max(1e-6, levels[i])) + BoostDb[i];
                    target = (float)Math.Clamp((db + 42) / 36.0, 0.12, 1.0);
                }
                // быстро вверх, плавно вниз — как стрелочный индикатор
                float rate = target > _shown[i] ? 22f : 7f;
                _shown[i] += (target - _shown[i]) * Math.Min(1f, rate * dt);
                if (Math.Abs(target - _shown[i]) > 0.005f) moving = true;
            }

            float w = Skin.Dp(3), gap = Skin.Dp(2), bottom = Height, max = Skin.Dp(16);
            for (int i = 0; i < 3; i++)
            {
                float h = Math.Max(Skin.Dp(2), max * _shown[i]);
                canvas.DrawRect(i * (w + gap), bottom - h, i * (w + gap) + w, bottom, _paint);
            }
            if ((playing || moving) && IsShown) PostInvalidateOnAnimation();
            else _last = 0;
        }

        protected override void OnVisibilityChanged(View changedView, ViewStates visibility)
        {
            base.OnVisibilityChanged(changedView, visibility);
            if (visibility == ViewStates.Visible) Invalidate();
        }
    }
}

/// <summary>Ряд плиток альбомов («AlbumTile»): обложка 1:1 со скруглением 6 и тенью, название 13.5, подпись 11.5.</summary>
public sealed class AlbumRow : LinearLayout
{
    private readonly Action<LibraryGroup> _open;
    private readonly List<(View Cell, ImageView Image, TextView Title, TextView Sub)> _cells = new();
    private readonly List<LibraryGroup?> _bound = new();

    public int Columns { get; }

    public AlbumRow(Context context, int columns, Action<LibraryGroup> open) : base(context)
    {
        Columns = columns;
        _open = open;
        Orientation = Orientation.Horizontal;
        SetPadding(Skin.Dp(8), 0, Skin.Dp(8), 0);
        LayoutParameters = new AbsListView.LayoutParams(-1, -2);
        for (int c = 0; c < columns; c++)
        {
            int index = c;
            var cell = Skin.Column();
            cell.SetPadding(Skin.Dp(6), Skin.Dp(6), Skin.Dp(6), Skin.Dp(12));
            cell.Background = Skin.Pressable(null, Skin.Round(unchecked((int)0x12FFFFFF), 10));
            var cover = new SquareFrame(context) { Elevation = Skin.Dp(6), ClipToOutline = true };
            cover.Background = Skin.Round(unchecked((int)0xFF2A2A2A), 6);
            var image = new ImageView(context);
            image.SetScaleType(ImageView.ScaleType.CenterCrop);
            cover.AddView(image, new FrameLayout.LayoutParams(-1, -1));
            cell.AddView(cover, Skin.Lp(-1, -2));
            var title = Skin.Label("", 13.5f, Skin.Text);
            title.SetSingleLine(true);
            title.Ellipsize = TextUtils.TruncateAt.End;
            title.SetPadding(Skin.Dp(2), Skin.Dp(9), Skin.Dp(2), 0);
            cell.AddView(title);
            var sub = Skin.Label("", 11.5f, unchecked((int)0x80FFFFFF));
            sub.SetSingleLine(true);
            sub.Ellipsize = TextUtils.TruncateAt.End;
            sub.SetPadding(Skin.Dp(2), Skin.Dp(2), Skin.Dp(2), 0);
            cell.AddView(sub);
            cell.Clickable = true;
            cell.Click += (_, _) => { if (_bound[index] is { } g) _open(g); };
            AddView(cell, Skin.Lp(0, -2, 1f));
            _cells.Add((cell, image, title, sub));
            _bound.Add(null);
        }
    }

    public void Bind(IList<LibraryGroup> groups, int start)
    {
        for (int c = 0; c < _cells.Count; c++)
        {
            int i = start + c;
            var (cell, image, title, sub) = _cells[c];
            if (i >= groups.Count)
            {
                _bound[c] = null;
                cell.Visibility = ViewStates.Invisible;
                continue;
            }
            var g = groups[i];
            _bound[c] = g;
            cell.Visibility = ViewStates.Visible;
            Images.LoadInto(image, g.Cover, Skin.Dp(200), Assets.Bitmap("ui/no_track.png"));
            title.Text = g.Title;
            sub.Text = g.Subtitle;
        }
    }

    private sealed class SquareFrame : FrameLayout
    {
        public SquareFrame(Context context) : base(context) { }

        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
            => base.OnMeasure(widthMeasureSpec, widthMeasureSpec);
    }
}
