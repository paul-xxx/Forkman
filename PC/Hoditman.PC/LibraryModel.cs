using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Hoditman.PC;

public abstract class Notifier : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Один трек библиотеки/очереди. На каждый путь — один объект (см. MainWindow.Canon).</summary>
public sealed class LibraryTrack : Notifier
{
    public required string Path { get; init; }
    public string Kind { get; init; } = "";

    private string _title = "", _artist = "", _album = "";
    private ImageSource? _cover;
    private bool _isCurrent;

    public bool HasTags { get; private set; }
    /// <summary>Номер в альбоме: диск × 1000 + трек; 0 — нет в тегах, −1 — ещё не прочитан.</summary>
    public int Number { get; private set; } = -1;
    private string _place = "";
    /// <summary>Номер перед исполнителем — только в открытом альбоме.</summary>
    public string Place { get => _place; set { if (_place == value) return; _place = value; Raise(nameof(Subtitle)); } }
    public string FileTitle => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string FolderName => System.IO.Path.GetFileName(Folder);

    public string Title => _title.Length > 0 ? _title : FileTitle;
    public string Artist => _artist;
    public string Album => _album;
    public string ArtistOrUnknown => _artist.Length > 0 ? _artist : Loc.T("unknown_artist");
    public bool IsStream => Hoditman.Core.Streams.RadioLink.Is(Path);
    /// <summary>Поток: кодек и битрейт вместо папки.</summary>
    public string StreamLine { get; set; } = "";
    public string Subtitle => IsStream ? StreamLine : (_place.Length > 0 ? _place + "   ·   " : "") + (_artist.Length > 0 ? _artist : FolderName) + (Kind.Length > 0 ? "   ·   " + Kind : "");

    public ImageSource? Cover { get => _cover; set { _cover = value; Raise(); } }
    public bool IsCurrent { get => _isCurrent; set { if (_isCurrent == value) return; _isCurrent = value; Raise(); } }

    public void SetTags(string title, string artist, string album, int number = -1)
    {
        if (number >= 0) Number = number;
        _title = title ?? ""; _artist = artist ?? ""; _album = album ?? "";
        HasTags = true;
        Raise(nameof(Title)); Raise(nameof(Artist)); Raise(nameof(Album)); Raise(nameof(Subtitle));
    }
}

public enum GroupKind { Album, Artist, Folder }

/// <summary>Альбом / исполнитель / папка в библиотеке.</summary>
public sealed class LibraryGroup : Notifier
{
    public required GroupKind Kind { get; init; }
    public required string Title { get; init; }
    /// <summary>По этому ключу хранится свой порядок треков.</summary>
    public string Key { get; init; } = "";
    public string Subtitle { get; set; } = "";
    public List<LibraryTrack> Tracks { get; } = new();
    public string Initial => Title.Length > 0 ? char.ToUpperInvariant(Title[0]).ToString() : "?";

    private ImageSource? _cover;
    public ImageSource? Cover { get => _cover; set { _cover = value; Raise(); } }
}

/// <summary>Кэш тегов: ffprobe на каждый файл медленный, поэтому теги храним между запусками.</summary>
public static class TagCache
{
    private sealed record Entry(string T, string A, string Al, long W, long S, int? N = null);

    private static readonly object Gate = new();
    private static Dictionary<string, Entry> _map = new(StringComparer.OrdinalIgnoreCase);
    private static string? _file;
    private static bool _dirty;

    public static void Load(string file)
    {
        _file = file;
        try
        {
            if (File.Exists(file))
                _map = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file))
                       is { } m ? new Dictionary<string, Entry>(m, StringComparer.OrdinalIgnoreCase) : _map;
        }
        catch (Exception) { }
    }

    public static void Save()
    {
        lock (Gate)
        {
            if (!_dirty || _file is null) return;
            try { File.WriteAllText(_file, JsonSerializer.Serialize(_map)); _dirty = false; }
            catch (Exception) { }
        }
    }

    /// <summary>Теги из кэша, если файл не менялся; иначе null.</summary>
    public static TrackTags? TryGet(string path)
    {
        try
        {
            var info = new FileInfo(path);
            lock (Gate)
            {
                if (_map.TryGetValue(path, out var e) && e.W == info.LastWriteTimeUtc.Ticks && e.S == info.Length)
                    return new TrackTags(e.T, e.A, e.Al, e.N ?? -1);      // старая запись: название есть, номер дочитаем
            }
        }
        catch (Exception) { }
        return null;
    }

    public static TrackTags Read(string path)
    {
        if (TryGet(path) is { Number: >= 0 } cached) return cached;
        var tags = MediaProbe.ReadTags(path);
        try
        {
            var info = new FileInfo(path);
            lock (Gate)
            {
                _map[path] = new Entry(tags.Title, tags.Artist, tags.Album, info.LastWriteTimeUtc.Ticks, info.Length, tags.Number);
                _dirty = true;
            }
        }
        catch (Exception) { }
        return tags;
    }
}

/// <summary>Обложки для плиток библиотеки: картинка в папке альбома или встроенная в файл.</summary>
public static class CoverCache
{
    private static readonly string[] FolderImages =
        { "cover.jpg", "folder.jpg", "front.jpg", "cover.png", "folder.png", "albumart.jpg" };

    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Миниатюра (≈ 240 px) для трека. Можно звать в фоне; результат заморожен.</summary>
    public static ImageSource? Thumbnail(string trackPath)
    {
        string folder = Path.GetDirectoryName(trackPath) ?? "";
        lock (Cache)
            if (Cache.TryGetValue(trackPath, out var hit)) return hit;

        string? file = null;
        foreach (var name in FolderImages)
        {
            string candidate = Path.Combine(folder, name);
            if (File.Exists(candidate)) { file = candidate; break; }
        }
        file ??= MediaProbe.ExtractCover(trackPath, Path.Combine(Path.GetTempPath(), "hoditman-covers"));

        ImageSource? image = null;
        if (file is not null)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 240;
                bmp.UriSource = new Uri(file, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                image = bmp;
            }
            catch (Exception) { }
        }
        lock (Cache) Cache[trackPath] = image;
        return image;
    }
}

public static class LibraryGrouping
{
    public static List<LibraryTrack> SortAlbum(IEnumerable<LibraryTrack> tracks, IReadOnlyList<string>? own)
        => Hoditman.Core.Library.AlbumOrder.Sort(tracks, t => t.Number, t => t.Path, t => t.Path, own);

    /// <param name="order">Альбомы, где треки переставили руками: ключ альбома → пути по порядку.</param>
    public static List<LibraryGroup> Albums(IEnumerable<LibraryTrack> tracks, IReadOnlyDictionary<string, List<string>> order)
    {
        var groups = new List<LibraryGroup>();
        foreach (var g in tracks.GroupBy(t => t.Album.Length > 0 ? "a:" + t.Album.ToLowerInvariant() : "f:" + t.Folder,
                     StringComparer.OrdinalIgnoreCase))
        {
            var first = g.First();
            var group = new LibraryGroup { Kind = GroupKind.Album, Key = g.Key.ToLowerInvariant(), Title = first.Album.Length > 0 ? first.Album : first.FolderName };
            group.Tracks.AddRange(SortAlbum(g, order.GetValueOrDefault(group.Key)));
            string artist = g.Where(t => t.Artist.Length > 0).GroupBy(t => t.Artist)
                .OrderByDescending(a => a.Count()).Select(a => a.Key).FirstOrDefault() ?? "";
            group.Subtitle = artist.Length > 0 ? artist : Words.Tracks(group.Tracks.Count);
            groups.Add(group);
        }
        return groups.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<LibraryGroup> Artists(IEnumerable<LibraryTrack> tracks)
    {
        var groups = new List<LibraryGroup>();
        foreach (var g in tracks.GroupBy(t => t.ArtistOrUnknown, StringComparer.CurrentCultureIgnoreCase))
        {
            var group = new LibraryGroup { Kind = GroupKind.Artist, Title = g.Key };
            group.Tracks.AddRange(g.OrderBy(t => t.Album, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(t => t.Number <= 0 ? int.MaxValue : t.Number).ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase));
            int albums = g.Select(t => t.Album).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            group.Subtitle = $"{Words.Albums(albums)} · {Words.Tracks(group.Tracks.Count)}";
            groups.Add(group);
        }
        string unknown = Loc.T("unknown_artist");
        return groups.OrderBy(g => g.Title == unknown ? 1 : 0)
            .ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<LibraryGroup> Folders(IEnumerable<LibraryTrack> tracks)
    {
        var groups = new List<LibraryGroup>();
        foreach (var g in tracks.GroupBy(t => t.Folder, StringComparer.OrdinalIgnoreCase))
        {
            var group = new LibraryGroup { Kind = GroupKind.Folder, Title = Path.GetFileName(g.Key) is { Length: > 0 } n ? n : g.Key };
            group.Tracks.AddRange(g.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase));
            group.Subtitle = $"{Words.Tracks(group.Tracks.Count)}   ·   {g.Key}";
            groups.Add(group);
        }
        return groups.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

/// <summary>Счётчики с числом: «5 треков» / «5 tracks» — по правилам языка интерфейса.</summary>
public static class Words
{
    public static string Tracks(int n) => Loc.P("tracks", n);
    public static string Albums(int n) => Loc.P("albums", n);
}
