using System;
using System.IO;
using System.Threading.Tasks;
using CoreGraphics;
using Foundation;
using Hoditman.Core.Library;
using Hoditman.Droid.Core;
using UIKit;

namespace Hoditman.Touch.Ui;

/// <summary>Текст песни из тегов: строка, которая поётся, светится, спетые слова ярче; второй голос теплее; нажатие — перемотка.</summary>
public sealed class LyricsView : UITableView, IUITableViewDataSource, IUITableViewDelegate
{
    private Lyrics? _lyrics;
    private LibraryTrack? _track;
    private int _line = -1, _sung = -1;

    public bool HasText => _lyrics is not null;
    public event Action? Loaded;

    public LyricsView() : base(CGRect.Empty, UITableViewStyle.Plain)
    {
        BackgroundColor = UIColor.Clear;
        SeparatorStyle = UITableViewCellSeparatorStyle.None;
        ShowsVerticalScrollIndicator = false;
        RowHeight = AutomaticDimension;
        EstimatedRowHeight = 50;
        ContentInset = new UIEdgeInsets(120, 0, 200, 0);
        RegisterClassForCellReuse(typeof(UITableViewCell), "line");
        DataSource = this;
        Delegate = this;
    }

    public async void Load(LibraryTrack? track)
    {
        if (ReferenceEquals(track, _track)) return;
        _track = track;
        _lyrics = null;
        _line = -1;
        ReloadData();
        Loaded?.Invoke();
        if (track is null) return;
        var found = await Task.Run(() =>
        {
            try { using var file = File.OpenRead(Player.PathOf(track)); return LyricsReader.Read(file); }
            catch (Exception) { return null; }
        });
        if (!ReferenceEquals(track, _track)) return;
        _lyrics = found;
        ReloadData();
        Loaded?.Invoke();
        Update(false);
    }

    public void Update(bool animated = true)
    {
        if (_lyrics is not { Synced: true } lyrics || Superview is { Hidden: true }) return;
        int line = lyrics.LineAt(Player.I.Position), old = _line, sung = line >= 0 ? Lyrics.Sung(lyrics.Lines[line], Player.I.Position) : -1;
        if (line == old && sung == _sung) return;
        (_line, _sung) = (line, sung);
        foreach (var path in IndexPathsForVisibleRows ?? Array.Empty<NSIndexPath>())
            if ((path.Row == line || path.Row == old) && CellAt(path) is { } cell) Fill(cell, path.Row);
        if (line != old && line >= 0 && !Dragging && !Decelerating)
            ScrollToRow(NSIndexPath.FromRowSection(line, 0), UITableViewScrollPosition.Middle, animated);
    }

    private void Fill(UITableViewCell cell, int row)
    {
        var line = _lyrics!.Lines[row];
        bool now = row == _line || !_lyrics.Synced;
        var lit = line.Voice > 1 ? Skin.Rgb(0xF0D595) : UIColor.White;
        var text = new NSMutableAttributedString(line.Text.Length > 0 ? line.Text : "♪", UIFont.SystemFontOfSize(_lyrics.Synced ? 21 : 16),
            !_lyrics.Synced ? Skin.White(0xE6) : now ? lit : Skin.White(0x66));
        if (_lyrics.Synced && now && line.Words.Count > 1)
        {
            int sung = Math.Clamp(Lyrics.Sung(line, Player.I.Position), 0, line.Text.Length);
            if (sung < line.Text.Length) text.AddAttribute(UIStringAttributeKey.ForegroundColor, Skin.White(0x8C), new NSRange(sung, line.Text.Length - sung));
        }
        var content = UIListContentConfiguration.CellConfiguration;
        content.AttributedText = text;
        content.TextProperties.Alignment = UIListContentTextAlignment.Center;
        cell.ContentConfiguration = content;
        cell.BackgroundColor = UIColor.Clear;
        cell.SelectionStyle = UITableViewCellSelectionStyle.None;
    }

    public nint RowsInSection(UITableView tableView, nint section) => _lyrics?.Lines.Count ?? 0;

    public UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
    {
        var cell = tableView.DequeueReusableCell("line", indexPath);
        Fill(cell, indexPath.Row);
        return cell;
    }

    [Export("tableView:didSelectRowAtIndexPath:")]
    public void RowSelected(UITableView tableView, NSIndexPath indexPath)
    {
        if (_lyrics is { Synced: true }) Player.I.Seek(_lyrics.Lines[indexPath.Row].Start);
    }
}
