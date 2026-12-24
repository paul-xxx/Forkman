using System;
using System.Collections.Generic;
using System.Linq;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Library;
using Hoditman.Droid;
using Hoditman.Droid.Core;
using UIKit;
using UniformTypeIdentifiers;

namespace Hoditman.Touch.Ui;

/// <summary>Корень: библиотека и мини-плеер под ней.</summary>
public sealed class RootController : UIViewController
{
    private readonly Player _p = Player.I;
    private readonly UINavigationController _library = new(new LibraryController(null));
    private readonly UIImageView _cover = new() { ContentMode = UIViewContentMode.ScaleAspectFill, ClipsToBounds = true };
    private readonly UILabel _title = Skin.Label(15, UIColor.White, UIFontWeight.Medium), _artist = Skin.Label(12, Skin.Dim);
    private readonly UIProgressView _progress = new() { ProgressTintColor = Skin.Accent, TrackTintColor = UIColor.Clear };
    private readonly PlayerController _player = new();
    private UIButton _play = null!;
    private UIView _mini = null!;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = Skin.Background;
        AddChildViewController(_library);
        Skin.Fill(_library.View!, View);
        _library.DidMoveToParentViewController(this);

        // мини-плеер — стеклянная плашка iOS 26
        var glass = new UIVisualEffectView(new UIGlassEffect { Interactive = true }) { TranslatesAutoresizingMaskIntoConstraints = false };
        glass.Layer.CornerRadius = 22;
        glass.ClipsToBounds = true;
        _mini = glass;
        View.AddSubview(glass);
        _cover.Layer.CornerRadius = 6;
        _cover.WidthAnchor.ConstraintEqualTo(44).Active = true;
        _cover.HeightAnchor.ConstraintEqualTo(44).Active = true;
        _play = Skin.Icon("play.fill", 20, Tr.S("play_pause"), _p.Toggle);
        var names = Skin.Stack(UILayoutConstraintAxis.Vertical, 2, _title, _artist);
        names.SetContentHuggingPriority(1, UILayoutConstraintAxis.Horizontal);
        _title.SetContentCompressionResistancePriority(1, UILayoutConstraintAxis.Horizontal);
        _artist.SetContentCompressionResistancePriority(1, UILayoutConstraintAxis.Horizontal);
        var row = Skin.Stack(UILayoutConstraintAxis.Horizontal, 10, _cover, names, _play, Skin.Icon("forward.fill", 18, Tr.S("next"), () => _p.Step(1)));
        row.Alignment = UIStackViewAlignment.Center;
        glass.ContentView.AddSubview(row);
        _progress.TranslatesAutoresizingMaskIntoConstraints = false;
        glass.ContentView.AddSubview(_progress);
        var safe = View.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            glass.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor, 12), glass.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor, -12),
            glass.BottomAnchor.ConstraintEqualTo(safe.BottomAnchor, -6), glass.HeightAnchor.ConstraintEqualTo(64),
            row.LeadingAnchor.ConstraintEqualTo(glass.LeadingAnchor, 12), row.TrailingAnchor.ConstraintEqualTo(glass.TrailingAnchor, -6),
            row.CenterYAnchor.ConstraintEqualTo(glass.CenterYAnchor),
            _progress.LeadingAnchor.ConstraintEqualTo(glass.LeadingAnchor, 20), _progress.TrailingAnchor.ConstraintEqualTo(glass.TrailingAnchor, -20),
            _progress.BottomAnchor.ConstraintEqualTo(glass.BottomAnchor)
        });
        glass.AddGestureRecognizer(new UITapGestureRecognizer(Open));
        glass.AddGestureRecognizer(new UISwipeGestureRecognizer(Open) { Direction = UISwipeGestureRecognizerDirection.Up });
        _library.AdditionalSafeAreaInsets = new UIEdgeInsets(0, 0, 74, 0);

        _p.TrackChanged += Refresh;
        _p.StateChanged += Refresh;
        _p.Tick += Progress;
        _p.Failed += Failed;
        Refresh();
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        if (View?.Window is not null || PresentedViewController is not null) return;
        // окно собрано заново (цвет, язык): эти экраны больше не нужны
        _p.TrackChanged -= Refresh;
        _p.StateChanged -= Refresh;
        _p.Tick -= Progress;
        _p.Failed -= Failed;
        _player.Detach();
        foreach (var page in _library.ViewControllers ?? Array.Empty<UIViewController>()) (page as LibraryController)?.Detach();
    }

    public void Open() { if (_p.Current is not null && PresentedViewController is null) PresentViewController(_player, true, null); }

    private void Refresh()
    {
        var track = _p.Current;
        _mini.Hidden = track is null;
        (_title.Text, _artist.Text) = (track?.FileTitle, track?.Artist);
        _cover.Image = Skin.Thumb(track?.Cover);
        Skin.SetIcon(_play, _p.IsPlaying ? "pause.fill" : "play.fill", 20);
        Progress();
    }

    private void Progress() => _progress.Progress = _p.Duration > 0 ? (float)(_p.Position / _p.Duration) : 0;

    private void Failed(string text)
    {
        var alert = UIAlertController.Create(Tr.S("open_failed").Split('\n')[0].Replace("{0}", "").Trim(), text, UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("OK", UIAlertActionStyle.Default, null));
        (PresentedViewController ?? this).PresentViewController(alert, true, null);
    }
}

/// <summary>Библиотека (вкладки листаются свайпом) или одна группа: альбом, исполнитель, папка.</summary>
public sealed class LibraryController : UIViewController, IUITableViewDataSource, IUITableViewDelegate, IUISearchResultsUpdating
{
    private static readonly string[] Tabs = { "tab_tracks", "tab_albums", "tab_artists", "tab_folders", "tab_favorites", "tab_archive" };
    private readonly Player _p = Player.I;
    private readonly LibraryGroup? _group;
    private readonly UITableView _table = new(CGRect.Empty, UITableViewStyle.Plain);
    private readonly UIButton[] _tabs = new UIButton[Tabs.Length];
    private readonly UIScrollView _strip = new() { ShowsHorizontalScrollIndicator = false };
    private int _tab;
    private string _query = "";
    private List<LibraryTrack> _tracks = new();
    private List<LibraryGroup> _groups = new();
    private List<Core.Sound.TrackWear.Entry> _archive = new();

    public LibraryController(LibraryGroup? group) => _group = group;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = Skin.Background;
        Title = _group?.Title ?? Tr.S("library_title");
        _table.BackgroundColor = UIColor.Clear;
        _table.SeparatorStyle = UITableViewCellSeparatorStyle.None;
        _table.RowHeight = 62;
        _table.RegisterClassForCellReuse(typeof(UITableViewCell), "row");
        _table.DataSource = this;
        _table.Delegate = this;
        _table.KeyboardDismissMode = UIScrollViewKeyboardDismissMode.OnDrag;
        Skin.Fill(_table, View);

        if (_group is null)
        {
            BuildTabs();
            NavigationItem.SearchController = new UISearchController((UIViewController?)null) { SearchResultsUpdater = this, ObscuresBackgroundDuringPresentation = false };
            NavigationItem.SearchController.SearchBar.Placeholder = Tr.S("search_hint");
            NavigationItem.RightBarButtonItems = new[]
            {
                new UIBarButtonItem(UIImage.GetSystemImage("gearshape"), UIBarButtonItemStyle.Plain, (_, _) => PresentViewController(new UINavigationController(new SettingsController()), true, null)),
                new UIBarButtonItem(UIImage.GetSystemImage("plus"), UIBarButtonItemStyle.Plain, (_, _) => Import())
            };
            foreach (var (way, step) in new[] { (UISwipeGestureRecognizerDirection.Left, 1), (UISwipeGestureRecognizerDirection.Right, -1) })
                _table.AddGestureRecognizer(new UISwipeGestureRecognizer(() => SetTab(_tab + step)) { Direction = way });
            var refresh = new UIRefreshControl();
            refresh.ValueChanged += async (_, _) => { await _p.ScanAsync(); refresh.EndRefreshing(); };
            _table.RefreshControl = refresh;
        }
        _p.LibraryChanged += Refresh;
        _p.TrackChanged += _table.ReloadData;
        _p.StateChanged += Refresh;
        Refresh();
    }

    public void Detach()
    {
        _p.LibraryChanged -= Refresh;
        _p.TrackChanged -= _table.ReloadData;
        _p.StateChanged -= Refresh;
    }

    public override void DidMoveToParentViewController(UIViewController? parent)
    {
        base.DidMoveToParentViewController(parent);
        if (parent is null && _group is not null) Detach();
    }

    private void BuildTabs()
    {
        var row = Skin.Stack(UILayoutConstraintAxis.Horizontal, 20);
        for (int i = 0; i < Tabs.Length; i++)
        {
            int index = i;
            var b = _tabs[i] = UIButton.FromType(UIButtonType.System);
            b.SetTitle(Tr.S(Tabs[i]), UIControlState.Normal);
            b.TitleLabel!.Font = UIFont.SystemFontOfSize(16, UIFontWeight.Medium);
            b.TouchUpInside += (_, _) => SetTab(index);
            row.AddArrangedSubview(b);
        }
        _strip.Frame = new CGRect(0, 0, 100, 44);
        _strip.AddSubview(row);
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            row.LeadingAnchor.ConstraintEqualTo(_strip.ContentLayoutGuide.LeadingAnchor, 16), row.TrailingAnchor.ConstraintEqualTo(_strip.ContentLayoutGuide.TrailingAnchor, -16),
            row.TopAnchor.ConstraintEqualTo(_strip.ContentLayoutGuide.TopAnchor), row.BottomAnchor.ConstraintEqualTo(_strip.ContentLayoutGuide.BottomAnchor),
            row.HeightAnchor.ConstraintEqualTo(_strip.FrameLayoutGuide.HeightAnchor)
        });
        _table.TableHeaderView = _strip;
    }

    private void SetTab(int tab)
    {
        if (tab < 0 || tab >= Tabs.Length || tab == _tab) return;
        var slide = CATransition.CreateAnimation();
        slide.Type = CATransition.TransitionPush;
        slide.Subtype = tab > _tab ? CATransition.TransitionFromRight : CATransition.TransitionFromLeft;
        slide.Duration = 0.25;
        _table.Layer.AddAnimation(slide, "tab");
        _tab = tab;
        Refresh();
        _strip.ScrollRectToVisible(_tabs[tab].ConvertRectToView(_tabs[tab].Bounds.Inset(-30, 0), _strip), true);
    }

    public void UpdateSearchResultsForSearchController(UISearchController searchController)
    {
        _query = searchController.SearchBar.Text?.Trim() ?? "";
        Refresh();
    }

    private bool Has(string text) => text.Contains(_query, StringComparison.CurrentCultureIgnoreCase);
    private bool InArchive => _group is null && _query.Length == 0 && _tab == 5;

    private void Refresh()
    {
        (_tracks, _groups, _archive) = (new(), new(), new());
        var none = new Dictionary<string, List<string>>();
        if (_group is not null) _tracks = _group.Tracks;
        else if (_query.Length > 0) _tracks = _p.Library.Where(t => Has(t.FileTitle) || Has(t.Artist) || Has(t.Album)).ToList();
        else switch (_tab)
        {
            case 0: _tracks = _p.Library; break;
            case 1: _groups = LibraryGrouping.Albums(_p.Library, none); break;
            case 2: _groups = LibraryGrouping.Artists(_p.Library); break;
            case 3: _groups = LibraryGrouping.Folders(_p.Library); break;
            case 4: _tracks = _p.Library.Where(_p.IsFavorite).ToList(); break;
            default: foreach (var (track, entry) in _p.Archive()) { _tracks.Add(track); _archive.Add(entry); } break;
        }
        for (int i = 0; i < _tabs.Length; i++) if (_tabs[i] is { } b) b.TintColor = i == _tab ? Skin.Accent : Skin.Dim;
        _table.ReloadData();

        UIContentUnavailableConfiguration? empty = null;
        if (_tracks.Count + _groups.Count == 0 && _group is null)
        {
            empty = _p.Scanning ? UIContentUnavailableConfiguration.CreateLoadingConfiguration() : UIContentUnavailableConfiguration.CreateEmptyConfiguration();
            empty.Text = _p.Scanning ? Tr.S("reading_tags").Split('{')[0] : _query.Length > 0 ? Tr.S("nothing_found")
                : _p.Library.Count == 0 ? Tr.S("library_empty") : InArchive ? Tr.S("archive_empty") : Tr.S("no_favorites");
            if (!_p.Scanning && _p.Library.Count == 0)
            {
                empty.Button.Title = Tr.S("add_music_folder");
                empty.ButtonProperties.PrimaryAction = UIAction.Create("", null, null, _ => Import());
            }
        }
        // вкладки должны остаться видны и над пустым списком: заглушка ложится фоном таблицы
        _table.BackgroundView = empty is null ? null : new UIContentUnavailableView(empty);
    }

    private void Import()
    {
        var picker = new UIDocumentPickerViewController(new[] { UTTypes.Audio, UTTypes.Folder }, false) { AllowsMultipleSelection = true };
        picker.DidPickDocumentAtUrls += (_, e) => _ = _p.ImportAsync(e.Urls);
        PresentViewController(picker, true, null);
    }

    public nint RowsInSection(UITableView tableView, nint section) => _groups.Count > 0 ? _groups.Count : _tracks.Count;

    public UITableViewCell GetCell(UITableView tableView, NSIndexPath path)
    {
        var cell = tableView.DequeueReusableCell("row", path);
        var c = UIListContentConfiguration.SubtitleCellConfiguration;
        c.TextProperties.NumberOfLines = c.SecondaryTextProperties.NumberOfLines = 1;
        c.SecondaryTextProperties.Color = Skin.Dim;
        c.ImageProperties.MaximumSize = new CGSize(46, 46);
        c.ImageProperties.ReservedLayoutSize = new CGSize(46, 46);
        c.ImageProperties.CornerRadius = 6;
        if (_groups.Count > 0)
        {
            var g = _groups[path.Row];
            (c.Text, c.Image) = (g.Title, Skin.Thumb(g.Cover));
            c.SecondaryText = g.Kind == GroupKind.Artist ? g.Subtitle : string.Join(" · ", new[] { g.Kind == GroupKind.Album ? g.Subtitle : "", Tr.Tracks(g.Tracks.Count) }.Where(s => s.Length > 0));
        }
        else
        {
            var t = _tracks[path.Row];
            bool now = ReferenceEquals(t, _p.Current);
            (c.Text, c.Image) = (t.FileTitle, Skin.Thumb(t.Cover));
            c.TextProperties.Color = now ? Skin.Accent : UIColor.White;
            string number = _group?.Kind == GroupKind.Album ? AlbumOrder.Label(t.Number, _tracks.Any(x => x.Number >= 2000)) : "";
            c.SecondaryText = InArchive && path.Row < _archive.Count
                ? Tr.F("archive_line", _archive[path.Row].Plays, _archive[path.Row].AllTears, _archive[path.Row].Changes)
                : number.Length > 0 ? number + " · " + t.Subtitle : t.Subtitle;
        }
        cell.ContentConfiguration = c;
        cell.BackgroundColor = UIColor.Clear;
        cell.Accessory = _groups.Count > 0 ? UITableViewCellAccessory.DisclosureIndicator : UITableViewCellAccessory.None;
        return cell;
    }

    [Export("tableView:didSelectRowAtIndexPath:")]
    public void RowSelected(UITableView tableView, NSIndexPath path)
    {
        tableView.DeselectRow(path, true);
        if (_groups.Count > 0) { NavigationController!.PushViewController(new LibraryController(_groups[path.Row]), true); return; }
        if (InArchive) { ArchiveMenu(path); return; }
        _p.PlayList(_tracks, path.Row);
        (View!.Window?.RootViewController as RootController)?.Open();
    }

    private void ArchiveMenu(NSIndexPath path)
    {
        var e = _archive[path.Row];
        var menu = UIAlertController.Create(_tracks[path.Row].FileTitle, Tr.F("archive_now", e.Plays, e.Tears, e.Splices), UIAlertControllerStyle.ActionSheet);
        menu.AddAction(UIAlertAction.Create(Tr.S("archive_listen"), UIAlertActionStyle.Default, _ => _p.PlayList(_tracks, path.Row)));
        for (int i = 0; i < e.Old.Count; i++)
        {
            int index = i;
            var tape = e.Old[i];
            menu.AddAction(UIAlertAction.Create(Tr.F("archive_restore", tape.Retired.ToString("d"), tape.Plays, tape.Tears), UIAlertActionStyle.Default,
                _ => { _p.Engine.Wear.Restore(e.Key, index); _p.Apply(); Refresh(); }));
        }
        menu.AddAction(UIAlertAction.Create(Tr.S("cancel"), UIAlertActionStyle.Cancel, null));
        if (menu.PopoverPresentationController is { } pop) (pop.SourceView, pop.SourceRect) = (_table, _table.RectForRowAtIndexPath(path));
        PresentViewController(menu, true, null);
    }

    /// <summary>Долгое нажатие: избранное; в архиве — удалить историю плёнки.</summary>
    [Export("tableView:contextMenuConfigurationForRowAtIndexPath:point:")]
    public UIContextMenuConfiguration? ContextMenu(UITableView tableView, NSIndexPath path, CGPoint point)
    {
        if (_groups.Count > 0) return null;
        var track = _tracks[path.Row];
        UIAction action;
        if (InArchive)
        {
            string key = _archive[path.Row].Key;
            action = UIAction.Create(Tr.S("archive_forget"), UIImage.GetSystemImage("trash"), null, _ => { _p.Engine.Wear.Forget(key); _p.Apply(); Refresh(); });
            action.Attributes = UIMenuElementAttributes.Destructive;
        }
        else action = UIAction.Create(Tr.S("tab_favorites"), UIImage.GetSystemImage(_p.IsFavorite(track) ? "star.fill" : "star"), null, _ => _p.ToggleFavorite(track));
        return UIContextMenuConfiguration.Create(null, null, _ => UIMenu.Create("", new UIMenuElement[] { action }));
    }
}
