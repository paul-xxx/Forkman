using System;
using System.Collections.Generic;
using System.Linq;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Library;
using Hoditman.Core.Sound;
using Hoditman.Droid;
using Hoditman.Droid.Core;
using UIKit;
using UniformTypeIdentifiers;

namespace Hoditman.Touch.Ui;

/// <summary>Библиотека, как на Android: шапка с поиском, вкладки с чертой, строки и плитки альбомов; страницы листаются пальцем.</summary>
public sealed class LibraryController : UIViewController, IUITableViewDataSource, IUITableViewDelegate
{
    private static readonly string[] Tabs = { "tab_tracks", "tab_albums", "tab_artists", "tab_folders", "tab_favorites", "tab_archive" };
    private const int ArchiveTab = 5;
    private readonly Player _p = Player.I;

    private readonly UILabel _heading = Skin.Label(Tr.S("library_title"), 20, Skin.Text, UIFontWeight.Medium);
    private readonly UIView _searchBar = new() { Hidden = true };
    private readonly UITextField _search = new() { TextColor = Skin.Text, Font = UIFont.SystemFontOfSize(14), ReturnKeyType = UIReturnKeyType.Search, AutocorrectionType = UITextAutocorrectionType.No };
    private readonly IconButton _find = new(Icon.Search, Tr.S("search_hint")), _add = new(Icon.Plus, Tr.S("add_music_folder")), _gear = new(Icon.Gear, Tr.S("settings_title"));
    private readonly PageScroll _strip = new();
    private readonly UILabel[] _tabs = new UILabel[Tabs.Length];
    private readonly UIView[] _lines = new UIView[Tabs.Length];
    private readonly UIView _divider = new() { BackgroundColor = Skin.White(0x1A) };

    private readonly UIView _drillBar = new() { Hidden = true };
    private readonly UILabel _drillTitle = Skin.Label(16, Skin.Text), _drillNote = Skin.Label((nfloat)11.5, Skin.Half);
    private readonly UIView _stage = new() { ClipsToBounds = true }, _empty = new() { Hidden = true };
    private readonly UITableView _table = new(CGRect.Empty, UITableViewStyle.Plain);
    private readonly UILabel _emptyText = Skin.Note("", 16, Skin.Text, UITextAlignment.Center), _emptyHint = Skin.Note("", (nfloat)12.5, Skin.Half, UITextAlignment.Center), _scan = Skin.Label((nfloat)11.5, Skin.Half, UIFontWeight.Regular, UITextAlignment.Center);
    private Pill _emptyButton = null!;

    private int _tab, _shownTab = -1;
    private LibraryGroup? _drill;
    private string _query = "";
    private List<LibraryTrack> _tracks = new();
    private List<LibraryGroup> _groups = new();
    private List<TrackWear.Entry> _archive = new();
    private bool _grid;
    private int _columns = 2;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var view = View!;
        Skin.Fill(GradientView.Scene(), view);

        Skin.Round(_searchBar, Skin.White(0x1A), 18, Skin.White(0x33));
        _search.AttributedPlaceholder = new NSAttributedString(Tr.S("search_hint"), foregroundColor: Skin.White(0x66));
        _search.EditingChanged += (_, _) => { _query = _search.Text?.Trim() ?? ""; Refresh(); };
        _search.ShouldReturn = field => { field.ResignFirstResponder(); return true; };
        var lens = new IconView(Icon.Search, Skin.White(0x99)) { Frame = new CGRect(12, 10, 16, 16) };
        var clear = new IconButton(Icon.Close, Tr.S("cancel"), Skin.White(0xCC));
        clear.Clicked += CloseSearch;
        _searchBar.AddSubview(lens);
        _searchBar.AddSubview(_search);
        _searchBar.AddSubview(clear);
        _search.Frame = new CGRect(38, 0, 60, 36);
        _search.AutoresizingMask = UIViewAutoresizing.FlexibleWidth;
        clear.Frame = new CGRect(100, 3, 30, 30);
        clear.AutoresizingMask = UIViewAutoresizing.FlexibleLeftMargin;
        _searchBar.Frame = new CGRect(0, 0, 134, 36);
        _find.Clicked += OpenSearch;
        _add.Clicked += Import;
        _gear.Clicked += () => PresentViewController(new SettingsController(), true, null);
        foreach (var part in new UIView[] { _heading, _searchBar, _find, _add, _gear, _strip, _divider, _drillBar, _stage }) view.AddSubview(part);

        for (int i = 0; i < Tabs.Length; i++)
        {
            int index = i;
            _tabs[i] = Skin.Label(Tr.S(Tabs[i]), (nfloat)14.5, Skin.Half);
            _lines[i] = new UIView { BackgroundColor = Skin.Accent, Alpha = 0 };
            _lines[i].Layer.CornerRadius = 1;
            _strip.AddSubview(_tabs[i]);
            _strip.AddSubview(_lines[i]);
            _tabs[i].AccessibilityTraits = UIAccessibilityTrait.Button;
            Skin.Tap(_tabs[i], () => SetTab(index));
        }

        var back = new IconButton(Icon.Back, Tr.S("library_title"));
        back.Clicked += LeaveGroup;
        var text = Skin.Column(1, _drillTitle, _drillNote);
        text.SetContentHuggingPriority(1, UILayoutConstraintAxis.Horizontal);
        foreach (var label in new[] { _drillTitle, _drillNote }) label.SetContentCompressionResistancePriority(1, UILayoutConstraintAxis.Horizontal);
        Skin.Fill(Skin.Row(8, Skin.Sized(back, 40, 40), text, new Pill(Tr.S("listen"), () => { if (_tracks.Count > 0) _p.PlayList(_tracks, 0); })), _drillBar);

        _table.BackgroundColor = UIColor.Clear;
        _table.SeparatorStyle = UITableViewCellSeparatorStyle.None;
        _table.ShowsVerticalScrollIndicator = false;
        _table.ContentInset = new UIEdgeInsets(4, 0, 8, 0);
        _table.ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Never;
        _table.KeyboardDismissMode = UIScrollViewKeyboardDismissMode.OnDrag;
        _table.DataSource = this;
        _table.Delegate = this;
        var refresh = new UIRefreshControl { TintColor = Skin.Accent };
        refresh.ValueChanged += async (_, _) => { await _p.ScanAsync(); refresh.EndRefreshing(); };
        _table.RefreshControl = refresh;
        _stage.AddSubview(_table);
        _emptyText.Font = UIFont.SystemFontOfSize(16, UIFontWeight.Light);
        _emptyButton = new Pill(Tr.S("add_music_folder"), Import);
        // надписи во всю ширину: по центру их ширину задал бы первый, ещё пустой расчёт экрана
        var button = Skin.Column(0, _emptyButton);
        button.Alignment = UIStackViewAlignment.Center;
        var middle = Skin.Column(8, _emptyText, _emptyHint, button);
        middle.SetCustomSpacing(18, _emptyHint);
        _empty.AddSubview(middle);
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            middle.CenterYAnchor.ConstraintEqualTo(_empty.CenterYAnchor), middle.LeadingAnchor.ConstraintEqualTo(_empty.LeadingAnchor, 30), middle.TrailingAnchor.ConstraintEqualTo(_empty.TrailingAnchor, -30)
        });
        _stage.AddSubview(_empty);
        _stage.AddSubview(_scan);
        _stage.AddGestureRecognizer(new UIPanGestureRecognizer(Page)
        {
            ShouldBegin = g => { var v = ((UIPanGestureRecognizer)g).VelocityInView(_stage); return _searchBar.Hidden && Math.Abs(v.X) > Math.Abs(v.Y) * 1.6; }
        });

        _p.LibraryChanged += Refresh;
        _p.TrackChanged += _table.ReloadData;
        Refresh();
    }

    public void Detach()
    {
        _p.LibraryChanged -= Refresh;
        _p.TrackChanged -= _table.ReloadData;
    }

    /// <summary>Поля экрана; снизу — только когда мини-плеера нет.</summary>
    public UIEdgeInsets Insets { set { if (_insets.Equals(value)) return; _insets = value; _table.ContentInset = new UIEdgeInsets(4, 0, 8 + value.Bottom, 0); View!.SetNeedsLayout(); } }
    private UIEdgeInsets _insets;

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        var safe = _insets;
        double left = safe.Left, right = View!.Bounds.Width - safe.Right, top = safe.Top, h = View.Bounds.Height;
        Skin.Put(_heading, left + 20, top + 14, right - left - 160, 28);
        Skin.Put(_gear, right - 48, top + 8, 40, 40);
        Skin.Put(_add, right - 90, top + 8, 40, 40);
        Skin.Put(_find, right - 130, top + 8, 40, 40);
        Skin.Put(_searchBar, left + 20, top + 10, right - left - 120, 36);
        Skin.Put(_strip, left, top + 56, right - left, 38);
        double x = 20;
        for (int i = 0; i < _tabs.Length; i++)
        {
            double width = Math.Ceiling(_tabs[i].IntrinsicContentSize.Width);
            Skin.Put(_tabs[i], x, 0, width, 36);
            Skin.Put(_lines[i], x, 36, width, 2);
            x += width + 22;
        }
        _strip.ContentSize = new CGSize(x, 38);
        Skin.Put(_divider, 0, top + 94, View.Bounds.Width, 1);
        double y = top + 95;
        Skin.Put(_drillBar, left + 8, y + 6, right - left - 24, 40);
        if (!_drillBar.Hidden) y += 48;
        Skin.Put(_stage, 0, y, View.Bounds.Width, h - y);
        Skin.Put(_table, left, 0, right - left, h - y);
        Skin.Put(_empty, left, 0, right - left, h - y);
        Skin.Put(_scan, 0, h - y - 24, View.Bounds.Width, 16);
        int columns = right - left < 640 ? 2 : right - left < 960 ? 3 : 4;
        if (columns != _columns || _grid && _table.RowHeight != TileHeight) { _columns = columns; Heights(); _table.ReloadData(); }
    }

    private nfloat TileHeight => (nfloat)Math.Floor((Math.Max(120, _table.Bounds.Width) - 16) / _columns) - 12 + 60;
    private void Heights() => _table.RowHeight = _grid ? TileHeight : 62;

    // ─── поиск и вкладки ─────────────────────────────────────────────────────
    private void OpenSearch()
    {
        (_heading.Hidden, _find.Hidden, _searchBar.Hidden) = (true, true, false);
        (_tab, _drill) = (0, null);
        _search.BecomeFirstResponder();
        Refresh();
    }

    private void CloseSearch()
    {
        _search.ResignFirstResponder();
        (_search.Text, _query) = ("", "");
        (_heading.Hidden, _find.Hidden, _searchBar.Hidden) = (false, false, true);
        Refresh();
    }

    private void SetTab(int tab)
    {
        (_tab, _drill) = (tab, null);
        Refresh();
        ToTop();
    }

    private void ToTop() => _table.SetContentOffset(new CGPoint(0, -_table.AdjustedContentInset.Top), false);

    private void LeaveGroup() { _drill = null; Refresh(); SlideIn(-30); }

    private void SlideIn(double from)
    {
        _table.Transform = CGAffineTransform.MakeTranslation((nfloat)from, 0);
        _table.Alpha = 0.4f;
        UIView.Animate(0.22, () => { _table.Transform = CGAffineTransform.MakeIdentity(); _table.Alpha = 1; });
    }

    private bool Has(string text) => text.Contains(_query, StringComparison.CurrentCultureIgnoreCase);
    private bool InArchive => _drill is null && _query.Length == 0 && _tab == ArchiveTab;

    private void Refresh()
    {
        if (_shownTab != _tab)
        {
            _shownTab = _tab;
            UIView.Animate(0.25, () =>
            {
                for (int i = 0; i < _tabs.Length; i++)
                {
                    _tabs[i].TextColor = i == _tab ? Skin.Text : Skin.Half;
                    _lines[i].Alpha = i == _tab ? 1 : 0;
                    _lines[i].Transform = CGAffineTransform.MakeScale(i == _tab ? 1 : 0.2f, 1);
                }
            });
            if (_strip.ContentSize.Width > _strip.Bounds.Width)
                _strip.SetContentOffset(new CGPoint(Math.Clamp(_tabs[_tab].Center.X - _tabs[_tab].Bounds.Width / 2 - 60, 0, _strip.ContentSize.Width - _strip.Bounds.Width), 0), true);
        }

        (_tracks, _groups, _archive, _grid) = (new(), new(), new(), false);
        var own = new Dictionary<string, List<string>>();
        if (_drill is not null)
        {
            if (_drill.Kind == GroupKind.Album) _drill = LibraryGrouping.Albums(_p.Library, own).Find(g => g.Key == _drill.Key) ?? _drill;
            _tracks = _drill.Tracks;
            _drillTitle.Text = _drill.Title;
            _drillNote.Text = (_drill.Subtitle.Length > 0 ? _drill.Subtitle + " · " : "") + Tr.Tracks(_drill.Tracks.Count);
        }
        else if (_query.Length > 0) _tracks = _p.Library.Where(t => Has(t.FileTitle) || Has(t.Artist) || Has(t.Album)).ToList();
        else switch (_tab)
        {
            case 0: _tracks = _p.Library; break;
            case 1: _grid = true; _groups = LibraryGrouping.Albums(_p.Library, own); break;
            case 2: _groups = LibraryGrouping.Artists(_p.Library); break;
            case 3: _groups = LibraryGrouping.Folders(_p.Library); break;
            case 4: _tracks = _p.Library.Where(_p.IsFavorite).ToList(); break;
            default: foreach (var (track, entry) in _p.Archive()) { _tracks.Add(track); _archive.Add(entry); } break;
        }
        if (_drillBar.Hidden != (_drill is null)) { _drillBar.Hidden = _drill is null; View!.SetNeedsLayout(); }
        Heights();
        _table.ReloadData();

        bool empty = _tracks.Count + _groups.Count == 0;
        (_table.Hidden, _empty.Hidden) = (empty && _p.Library.Count > 0, !empty);
        _scan.Text = _p.Scanning && !empty ? Tr.S("scanning_title") : "";
        if (!empty) return;
        var (title, hint) = _p.Scanning ? ("scanning_title", "") : _query.Length > 0 ? ("nothing_found", "try_another")
            : _tab == ArchiveTab ? ("archive_empty", "archive_empty_hint") : _tab == 4 ? ("no_favorites", "favorites_hint") : ("library_empty", "");
        (_emptyText.Text, _emptyHint.Text) = (Tr.S(title), hint.Length > 0 ? Tr.S(hint) : "");
        _emptyButton.Hidden = title != "library_empty";
    }

    // ─── страницы под пальцем ────────────────────────────────────────────────
    /// <summary>−1/+1 — соседняя вкладка, 2 — назад из альбома, 0 — некуда.</summary>
    private int Target(double offset)
    {
        if (_drill is not null) return offset > 0 ? 2 : 0;
        int way = offset < 0 ? 1 : -1;
        return _tab + way >= 0 && _tab + way < Tabs.Length ? way : 0;
    }

    private void Shift(double x, double alpha)
    {
        foreach (var page in new UIView[] { _table, _empty }) { page.Transform = CGAffineTransform.MakeTranslation((nfloat)x, 0); page.Alpha = (nfloat)alpha; }
    }

    private void Page(UIPanGestureRecognizer g)
    {
        double x = g.TranslationInView(_stage).X, speed = g.VelocityInView(_stage).X, width = Math.Max(1, _stage.Bounds.Width);
        int target = Target(x);
        if (g.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed)
        {
            double to = target != 0 ? x : x * 0.22;                     // некуда — тянется резинкой
            Shift(to, 1 - 0.5 * Math.Min(1, Math.Abs(to) / width));
            return;
        }
        bool flick = Math.Abs(speed) > 500 && Math.Sign(speed) == Math.Sign(x);
        if (g.State != UIGestureRecognizerState.Ended || target == 0 || Math.Abs(x) < width * 0.22 && !flick) { UIView.Animate(0.2, () => Shift(0, 1)); return; }
        double side = Math.Sign(x);
        UIView.Animate(0.13, () => Shift(side * width * 0.5, 0), () =>
        {
            if (target != 2) _tab += target;
            _drill = null;
            Refresh();
            ToTop();
            Shift(-side * width * 0.3, 0.3);
            UIView.Animate(0.22, 0, UIViewAnimationOptions.CurveEaseOut | UIViewAnimationOptions.AllowUserInteraction, () => Shift(0, 1), () => { });
        });
    }

    private void Import()
    {
        var picker = new UIDocumentPickerViewController(new[] { UTTypes.Audio, UTTypes.Folder }, false) { AllowsMultipleSelection = true };
        picker.DidPickDocumentAtUrls += (_, e) => _ = _p.ImportAsync(e.Urls);
        PresentViewController(picker, true, null);
    }

    // ─── строки ──────────────────────────────────────────────────────────────
    public nint RowsInSection(UITableView tableView, nint section) => _grid ? (_groups.Count + _columns - 1) / _columns : _groups.Count > 0 ? _groups.Count : _tracks.Count;

    public UITableViewCell GetCell(UITableView tableView, NSIndexPath path)
    {
        if (_grid)
        {
            string id = "tiles" + _columns;
            var tiles = tableView.DequeueReusableCell(id) as TilesCell ?? new TilesCell(id, _columns, Drill);
            tiles.Bind(_groups, path.Row * _columns);
            return tiles;
        }
        var row = tableView.DequeueReusableCell(RowCell.Id) as RowCell ?? new RowCell();
        if (_groups.Count > 0) { row.Bind(_groups[path.Row]); return row; }
        var track = _tracks[path.Row];
        string number = _drill?.Kind == GroupKind.Album ? AlbumOrder.Label(track.Number, _tracks.Any(x => x.Number >= 2000)) : "";
        row.Bind(track, ReferenceEquals(track, _p.Current), InArchive && path.Row < _archive.Count
            ? Tr.F("archive_line", _archive[path.Row].Plays, _archive[path.Row].AllTears, _archive[path.Row].Changes)
            : number.Length > 0 ? number + " · " + track.Subtitle : track.Subtitle);
        return row;
    }

    private void Drill(LibraryGroup group)
    {
        _drill = group;
        Refresh();
        ToTop();
        SlideIn(30);
    }

    [Export("tableView:didSelectRowAtIndexPath:")]
    public void RowSelected(UITableView tableView, NSIndexPath path)
    {
        tableView.DeselectRow(path, true);
        if (_grid) return;
        if (_groups.Count > 0) Drill(_groups[path.Row]);
        else if (InArchive) ArchiveMenu(path);
        else _p.PlayList(_tracks, path.Row);              // «Сейчас играет» открывается мини-плеером
    }

    private void ArchiveMenu(NSIndexPath path)
    {
        var e = _archive[path.Row];
        var items = new List<(string?, Action?)>
        {
            (Tr.S("archive_listen"), () => _p.PlayList(_tracks, path.Row)), (null, null), (Tr.F("archive_now", e.Plays, e.Tears, e.Splices), null)
        };
        for (int i = 0; i < e.Old.Count; i++)
        {
            int index = i;
            var tape = e.Old[i];
            items.Add((Tr.F("archive_restore", tape.Retired.ToString("d"), tape.Plays, tape.Tears), () => { _p.Engine.Wear.Restore(e.Key, index); _p.Apply(); Refresh(); }));
        }
        if (_table.CellAt(path) is { } cell) Popups.ShowLight(cell, items.ToArray());
    }

    /// <summary>Долгое нажатие: избранное; в архиве — удалить историю плёнки.</summary>
    [Export("tableView:contextMenuConfigurationForRowAtIndexPath:point:")]
    public UIContextMenuConfiguration? ContextMenu(UITableView tableView, NSIndexPath path, CGPoint point)
    {
        if (_groups.Count > 0 || path.Row >= _tracks.Count) return null;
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

/// <summary>Строка списка: обложка 46, название 14, подпись 11,5; играющий — акцентом и с тремя полосками.</summary>
public sealed class RowCell : UITableViewCell
{
    public const string Id = "row";
    private readonly UIView _back = new();
    private readonly UIImageView _thumb = new() { ContentMode = UIViewContentMode.ScaleAspectFill, ClipsToBounds = true };
    private readonly UILabel _initial = Skin.Label(18, Skin.Meta, UIFontWeight.Light, UITextAlignment.Center), _title = Skin.Label(14, Skin.Text), _note = Skin.Label((nfloat)11.5, Skin.Half);
    private readonly PlayingBars _bars = new() { Hidden = true };
    private readonly IconView _chevron = new(Icon.Chevron, Skin.White(0x66));

    public RowCell() : base(UITableViewCellStyle.Default, Id)
    {
        BackgroundColor = UIColor.Clear;
        SelectionStyle = UITableViewCellSelectionStyle.None;
        _back.Layer.CornerRadius = 10;
        foreach (var part in new UIView[] { _back, _thumb, _initial, _title, _note, _bars, _chevron }) ContentView.AddSubview(part);
    }

    public override void SetHighlighted(bool highlighted, bool animated)
    {
        base.SetHighlighted(highlighted, animated);
        _back.BackgroundColor = highlighted ? Skin.White(0x14) : UIColor.Clear;
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        nfloat w = ContentView.Bounds.Width, h = ContentView.Bounds.Height;
        _back.Frame = new CGRect(8, 1, w - 16, h - 2);
        _thumb.Frame = _initial.Frame = new CGRect(18, (h - 46) / 2, 46, 46);
        bool mark = !_bars.Hidden || !_chevron.Hidden;
        nfloat text = w - 78 - (mark ? 48 : 26);
        _title.Frame = new CGRect(78, h / 2 - 18, text, 18);
        _note.Frame = new CGRect(78, h / 2 + 3, text, 15);
        _bars.Frame = new CGRect(w - 39, h / 2 - 8, 15, 16);
        _chevron.Frame = new CGRect(w - 36, h / 2 - 8, 12, 16);
    }

    public void Bind(LibraryTrack track, bool current, string note)
    {
        Paint(5, 0x2A2A2A);
        _thumb.Image = Skin.Thumb(track.Cover);
        _thumb.Alpha = track.Cover is null ? 0.8f : 1;
        (_title.Text, _note.Text, _title.TextColor) = (track.FileTitle, note, current ? Skin.Accent : Skin.Text);
        (_initial.Hidden, _chevron.Hidden, _bars.Hidden) = (true, true, !current);
        SetNeedsLayout();
    }

    public void Bind(LibraryGroup group)
    {
        bool folder = group.Kind == GroupKind.Folder;
        Paint(folder ? 5 : 23, folder ? 0x2A2A2Au : 0x2E2E2E);
        _thumb.Image = folder || group.Cover is not null ? Skin.Thumb(group.Cover) : null;
        _thumb.Alpha = 1;
        _initial.Text = group.Initial;
        _initial.Hidden = folder || group.Cover is not null;
        (_title.Text, _title.TextColor) = (group.Title, Skin.Text);
        _note.Text = (group.Subtitle.Length > 0 && group.Kind != GroupKind.Artist ? group.Subtitle + " · " : "") + Tr.Tracks(group.Tracks.Count);
        (_chevron.Hidden, _bars.Hidden) = (false, true);
        SetNeedsLayout();
    }

    private void Paint(double radius, uint color) { _thumb.Layer.CornerRadius = (nfloat)radius; _thumb.BackgroundColor = Skin.Rgb(color); }
}

/// <summary>«Играет сейчас»: три полоски прыгают под низ, середину и верх музыки, на паузе опускаются.</summary>
public sealed class PlayingBars : UIView
{
    private static readonly double[] Boost = { 0, 4, 12 };           // верх в музыке тише низа
    private readonly UIView[] _bars = { new(), new(), new() };
    private readonly double[] _shown = { 0.6, 1, 0.4 };
    private CADisplayLink? _link;
    private double _last;

    public PlayingBars() { foreach (var bar in _bars) { bar.BackgroundColor = Skin.Accent; AddSubview(bar); } }

    public override bool Hidden { get => base.Hidden; set { base.Hidden = value; Watch(); } }
    public override void MovedToWindow() { base.MovedToWindow(); Watch(); }

    private void Watch()
    {
        bool on = Window is not null && !Hidden;
        if (on == _link is not null) return;
        if (!on) { _link!.Invalidate(); _link = null; return; }
        _last = CAAnimation.CurrentMediaTime();
        _link = CADisplayLink.Create(Tick);
        _link.PreferredFrameRateRange = CAFrameRateRange.Create(20, 60, 30);
        _link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
    }

    private void Tick()
    {
        double now = CAAnimation.CurrentMediaTime(), dt = Math.Clamp(now - _last, 0.001, 0.1);
        _last = now;
        bool playing = Player.I.IsPlaying;
        var levels = Player.I.Engine.Levels;
        for (int i = 0; i < 3; i++)
        {
            double target = playing ? Math.Clamp((20 * Math.Log10(Math.Max(1e-6, levels[i])) + Boost[i] + 42) / 36, 0.12, 1) : 0.2;
            _shown[i] += (target - _shown[i]) * Math.Min(1, (target > _shown[i] ? 22 : 7) * dt);       // быстро вверх, плавно вниз
            double height = Math.Max(2, 16 * _shown[i]);
            _bars[i].Frame = new CGRect(i * 5, 16 - height, 3, height);
        }
    }
}

/// <summary>Ряд плиток альбомов: обложка 1:1, название 13,5, подпись 11,5.</summary>
public sealed class TilesCell : UITableViewCell
{
    private sealed class Tile : UIControl
    {
        public readonly UIImageView Cover = new() { ContentMode = UIViewContentMode.ScaleAspectFill, ClipsToBounds = true, BackgroundColor = Skin.Rgb(0x2A2A2A) };
        public readonly UILabel Title = Skin.Label((nfloat)13.5, Skin.Text), Note = Skin.Label((nfloat)11.5, Skin.Half);
        public LibraryGroup? Group;

        public Tile()
        {
            Layer.CornerRadius = 10;
            Cover.Layer.CornerRadius = 6;
            foreach (var part in new UIView[] { Cover, Title, Note }) AddSubview(part);
        }

        public override bool Highlighted { get => base.Highlighted; set { base.Highlighted = value; BackgroundColor = value ? Skin.CardBg : UIColor.Clear; } }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            nfloat side = Bounds.Width - 12;
            Cover.Frame = new CGRect(6, 6, side, side);
            Title.Frame = new CGRect(8, side + 14, side - 4, 18);
            Note.Frame = new CGRect(8, side + 33, side - 4, 15);
        }
    }

    private readonly Tile[] _tiles;

    public TilesCell(string id, int columns, Action<LibraryGroup> open) : base(UITableViewCellStyle.Default, id)
    {
        BackgroundColor = UIColor.Clear;
        SelectionStyle = UITableViewCellSelectionStyle.None;
        _tiles = new Tile[columns];
        for (int i = 0; i < columns; i++)
        {
            var tile = _tiles[i] = new Tile();
            tile.TouchUpInside += (_, _) => { if (tile.Group is { } group) open(group); };
            ContentView.AddSubview(tile);
        }
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        nfloat width = (ContentView.Bounds.Width - 16) / _tiles.Length;
        for (int i = 0; i < _tiles.Length; i++) _tiles[i].Frame = new CGRect(8 + i * width, 0, width, ContentView.Bounds.Height);
    }

    public void Bind(List<LibraryGroup> groups, int start)
    {
        for (int i = 0; i < _tiles.Length; i++)
        {
            var tile = _tiles[i];
            tile.Group = start + i < groups.Count ? groups[start + i] : null;
            tile.Hidden = tile.Group is null;
            if (tile.Group is not { } group) continue;
            tile.Cover.Image = Skin.Thumb(group.Cover, 480);
            (tile.Title.Text, tile.Note.Text) = (group.Title, group.Subtitle);
        }
    }
}
