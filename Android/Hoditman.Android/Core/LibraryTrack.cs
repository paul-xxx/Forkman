using System;
using System.Collections.Generic;
using System.Linq;
using Hoditman.Core.Cassette;
using Hoditman.Core.Library;

namespace Hoditman.Droid.Core;

/// <summary>Трек в библиотеке и очереди. Один объект на трек — как <c>LibraryTrack</c> в Windows-плеере.</summary>
public sealed class LibraryTrack
{
    /// <summary>content:// (MediaStore или SAF) либо file:// — единственный «адрес» трека на Android.</summary>
    public required string Uri { get; init; }
    /// <summary>Настоящий путь, если он есть (MediaStore отдаёт data, SAF — нет).</summary>
    public string? FilePath { get; init; }
    public string FileName { get; init; } = "";
    public bool IsStream => Hoditman.Core.Streams.RadioLink.Is(Uri);
    public string Folder { get; init; } = "";
    /// <summary>Кассета по качеству файла: «FLAC», «MP3»… — как в списке Windows-плеера.</summary>
    public string Kind { get; set; } = "";
    private string _title = "";
    public string Title { get => _title; set => _title = Unescape(value); }
    private string _artist = "", _album = "";
    public string Artist { get => _artist; set => _artist = CleanTag(value); }
    public string Album { get => _album; set => _album = CleanTag(value); }

    private string _albumArtist = "";
    /// <summary>Исполнитель альбома: по нему альбом не рассыпается из-за песен с гостями.</summary>
    public string AlbumArtist { get => _albumArtist; set => _albumArtist = CleanTag(value); }
    /// <summary>Номер в альбоме: диск × 1000 + трек, 0 — неизвестен (<see cref="AlbumOrder"/>).</summary>
    public int Number { get; set; }

    /// <summary>MediaStore пишет «&lt;unknown&gt;», когда тега нет: для нас это просто пусто.</summary>
    public static string CleanTag(string? value)
    {
        string v = (value ?? "").Trim();
        return v.Equals("<unknown>", StringComparison.OrdinalIgnoreCase) ? "" : v;
    }
    public int SampleRate { get; set; }
    public int BitDepth { get; set; }
    public int BitRate { get; set; }
    public long DurationMs { get; set; }
    public bool HasTags { get; set; }
    /// <summary>Обложка альбома (файл кэша) — подставляется сканом обложек.</summary>
    public string? Cover { get; set; }
    public bool IsCurrent { get; set; }

    public string FileTitle => string.IsNullOrEmpty(Title) ? Unescape(System.IO.Path.GetFileNameWithoutExtension(FileName)) : Title;

    /// <summary>
    /// «%D0%9A%D0%BE%D0%BC…» → «Ком…»: файлы из браузера и мессенджеров часто называются
    /// в URL-кодировке. Расшифровываем, только если строка действительно так выглядит.
    /// </summary>
    public static string Unescape(string? value)
    {
        string v = value ?? "";
        if (v.Length < 3 || !System.Text.RegularExpressions.Regex.IsMatch(v, "%[0-9A-Fa-f]{2}")) return v;
        try
        {
            string decoded = System.Uri.UnescapeDataString(v.Replace('+', ' '));
            return decoded.Contains('\uFFFD') ? v : decoded;
        }
        catch (Exception) { return v; }
    }

    /// <summary>Вторая строка в списке: исполнитель · качество.</summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Artist)) parts.Add(Artist);
            if (!string.IsNullOrWhiteSpace(Kind)) parts.Add(Kind);
            if (DurationMs > 0) parts.Add(Time(TimeSpan.FromMilliseconds(DurationMs)));
            return string.Join(" · ", parts);
        }
    }

    private static string Time(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    public TrackInfo ToTrackInfo()
    {
        // у эфира файла нет: кассета выбирается по битрейту, как для MP3
        if (IsStream) return new TrackInfo { Path = "stream.mp3", SampleRate = 44_100, BitDepth = 16, Bitrate = BitRate > 0 ? BitRate : 128_000 };
        var info = new TrackInfo { Path = FilePath ?? FileName };
        if (SampleRate > 0) info.SampleRate = SampleRate;
        if (BitDepth > 0) info.BitDepth = BitDepth;
        if (BitRate > 0) info.Bitrate = BitRate;
        return info;
    }

    public CassetteKind Cassette
    {
        get
        {
            try { return ToTrackInfo().Decision.Kind; }
            catch (Exception) { return CassetteKind.Chf; }
        }
    }
}

public enum GroupKind { Album, Artist, Folder }

/// <summary>Группа библиотеки: альбом, исполнитель или папка.</summary>
public sealed class LibraryGroup
{
    public required GroupKind Kind { get; init; }
    public required string Title { get; init; }
    /// <summary>По этому ключу хранится свой порядок треков.</summary>
    public string Key { get; init; } = "";
    public string Subtitle { get; set; } = "";
    public List<LibraryTrack> Tracks { get; init; } = new();
    public string? Cover { get; set; }
    /// <summary>Первая буква для кружка у исполнителя.</summary>
    public string Initial => Title.Length > 0 ? Title[..1].ToUpperInvariant() : "?";
}

public static class LibraryGrouping
{
    public static List<LibraryTrack> SortAlbum(IEnumerable<LibraryTrack> tracks, IReadOnlyList<string>? own)
        => AlbumOrder.Sort(tracks, t => t.Number, t => t.FileName, t => t.Uri, own);

    /// <param name="order">Альбомы, где треки переставили руками: ключ альбома → адреса по порядку.</param>
    public static List<LibraryGroup> Albums(IEnumerable<LibraryTrack> tracks, IReadOnlyDictionary<string, List<string>> order)
    {
        var map = new Dictionary<string, LibraryGroup>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var t in tracks)
        {
            string album = string.IsNullOrWhiteSpace(t.Album) ? System.IO.Path.GetFileName(t.Folder) : t.Album;
            if (string.IsNullOrWhiteSpace(album)) album = Tr.S(Resource.String.no_album);
            string artist = t.AlbumArtist.Length > 0 ? t.AlbumArtist : t.Artist;
            string key = (album + "|" + artist).ToLowerInvariant();
            if (!map.TryGetValue(key, out var group))
            {
                group = new LibraryGroup { Kind = GroupKind.Album, Title = album, Key = key, Subtitle = artist };
                map[key] = group;
            }
            group.Tracks.Add(t);
        }
        foreach (var g in map.Values)
        {
            g.Subtitle = string.IsNullOrWhiteSpace(g.Subtitle) ? "" : g.Subtitle;
            var sorted = SortAlbum(g.Tracks, order.GetValueOrDefault(g.Key));
            g.Tracks.Clear();
            g.Tracks.AddRange(sorted);
            g.Cover = g.Tracks.FirstOrDefault(t => t.Cover is not null)?.Cover;
        }
        return map.Values.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<LibraryGroup> Artists(IEnumerable<LibraryTrack> tracks)
    {
        var map = new Dictionary<string, LibraryGroup>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var t in tracks)
        {
            string artist = string.IsNullOrWhiteSpace(t.Artist) ? Tr.S(Resource.String.unknown_artist) : t.Artist;
            if (!map.TryGetValue(artist, out var group))
            {
                group = new LibraryGroup { Kind = GroupKind.Artist, Title = artist };
                map[artist] = group;
            }
            group.Tracks.Add(t);
        }
        foreach (var g in map.Values)
        {
            var albums = g.Tracks.Select(t => t.Album).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().Count();
            g.Subtitle = Tr.Tracks(g.Tracks.Count) + (albums > 1 ? " · " + Tr.Albums(albums) : "");
            g.Cover = g.Tracks.FirstOrDefault(t => t.Cover is not null)?.Cover;
        }
        return map.Values.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<LibraryGroup> Folders(IEnumerable<LibraryTrack> tracks)
    {
        var map = new Dictionary<string, LibraryGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tracks)
        {
            string folder = string.IsNullOrEmpty(t.Folder) ? "—" : t.Folder;
            if (!map.TryGetValue(folder, out var group))
            {
                group = new LibraryGroup
                {
                    Kind = GroupKind.Folder,
                    Title = System.IO.Path.GetFileName(folder.TrimEnd('/', '\\')),
                    Subtitle = folder
                };
                if (string.IsNullOrEmpty(group.Title)) group = new LibraryGroup { Kind = GroupKind.Folder, Title = folder, Subtitle = folder };
                map[folder] = group;
            }
            group.Tracks.Add(t);
        }
        foreach (var g in map.Values)
        {
            g.Cover = g.Tracks.FirstOrDefault(t => t.Cover is not null)?.Cover;
        }
        return map.Values.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

