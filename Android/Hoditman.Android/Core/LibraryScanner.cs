using System;
using AudioSource = Hoditman.Droid.Audio.AudioSource;
using Path = System.IO.Path;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Android.Content;
using Android.Graphics;
using Android.Media;
using Android.Provider;
using Hoditman.Core.Library;
using Hoditman.Droid.Audio;

namespace Hoditman.Droid.Core;

/// <summary>
/// Медиатека телефона: MediaStore (все треки, которые видит система) и папки, выбранные
/// пользователем через SAF (ACTION_OPEN_DOCUMENT_TREE, с сохранением доступа).
/// Замена обхода диска из Windows-версии — на Android путь к файлу может быть недоступен,
/// поэтому «адрес» трека — это content:// URI.
/// </summary>
public static class LibraryScanner
{
    public static readonly string[] AudioExtensions =
    {
        ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".aiff", ".aif", ".wma", ".ape", ".dsf", ".dff"
    };

    private const int MaxTracks = 20000;

    public static bool LooksLikeAudio(string name)
    {
        string ext = Path.GetExtension(name).ToLowerInvariant();
        return Array.IndexOf(AudioExtensions, ext) >= 0;
    }

    private static string KindLabel(string name)
    {
        try
        {
            var info = new Hoditman.Core.Library.TrackInfo { Path = name };
            return info.Decision.Kind.ToString().ToUpperInvariant();
        }
        catch (Exception)
        {
            return "UNKNOWN";
        }
    }

    // ─── MediaStore ──────────────────────────────────────────────────────────
    public static List<LibraryTrack> ScanMediaStore(int limit = MaxTracks)
    {
        var result = new List<LibraryTrack>();
        var resolver = Boot.Ctx.ContentResolver!;
        string[] projection =
        {
            MediaStore.Audio.Media.InterfaceConsts.Id,
            MediaStore.Audio.Media.InterfaceConsts.Title,
            MediaStore.Audio.Media.InterfaceConsts.Artist,
            MediaStore.Audio.Media.InterfaceConsts.Album,
            MediaStore.Audio.Media.InterfaceConsts.Duration,
            MediaStore.Audio.Media.InterfaceConsts.Data,
            MediaStore.Audio.Media.InterfaceConsts.MimeType,
            MediaStore.Audio.Media.InterfaceConsts.DisplayName,
            MediaStore.Audio.Media.InterfaceConsts.Track,
            "album_artist"
        };

        try
        {
            using var cursor = resolver.Query(MediaStore.Audio.Media.ExternalContentUri!, projection,
                // Не требуем is_music: на телефоне музыка часто лежит в Telegram/Record, где флаг = 0.
                // Отсекаем только короткие звуки (меньше 10 с) - рингтоны и уведомления.
                "(" + MediaStore.Audio.Media.InterfaceConsts.IsMusic + " != 0 OR " +
                MediaStore.Audio.Media.InterfaceConsts.Duration + " > 10000)", null,
                MediaStore.Audio.Media.InterfaceConsts.Title + " COLLATE NOCASE ASC");
            if (cursor is null) return result;

            int idCol = cursor.GetColumnIndexOrThrow(projection[0]);
            int titleCol = cursor.GetColumnIndexOrThrow(projection[1]);
            int artistCol = cursor.GetColumnIndexOrThrow(projection[2]);
            int albumCol = cursor.GetColumnIndexOrThrow(projection[3]);
            int durationCol = cursor.GetColumnIndexOrThrow(projection[4]);
            int dataCol = cursor.GetColumnIndexOrThrow(projection[5]);
            int nameCol = cursor.GetColumnIndexOrThrow(projection[7]);
            int trackCol = cursor.GetColumnIndexOrThrow(projection[8]);
            int albumArtistCol = cursor.GetColumnIndexOrThrow(projection[9]);

            while (cursor.MoveToNext() && result.Count < limit)
            {
                long id = cursor.GetLong(idCol);
                string name = cursor.GetString(nameCol) ?? "";
                string? path = dataCol >= 0 && !cursor.IsNull(dataCol) ? cursor.GetString(dataCol) : null;
                var uri = Android.Net.Uri.WithAppendedPath(MediaStore.Audio.Media.ExternalContentUri!, id.ToString())!;
                var track = new LibraryTrack
                {
                    Uri = uri.ToString()!,
                    FilePath = path,
                    FileName = name,
                    Folder = path is not null ? (Path.GetDirectoryName(path) ?? "") : Tr.S(Resource.String.media_library),
                    Title = cursor.GetString(titleCol) ?? "",
                    Artist = cursor.GetString(artistCol) ?? "",
                    Album = cursor.GetString(albumCol) ?? "",
                    AlbumArtist = cursor.GetString(albumArtistCol) ?? "",
                    Number = AlbumOrder.Number(cursor.GetInt(trackCol)),
                    DurationMs = cursor.GetLong(durationCol),
                    Kind = KindLabel(name)
                };
                track.HasTags = track.Title.Length > 0 || track.Artist.Length > 0 || track.Album.Length > 0;
                result.Add(track);
            }
        }
        catch (Exception ex)
        {
            Files.Log("mediastore: " + ex.Message);
        }
        return result;
    }

    // ─── SAF: дерево, выбранное пользователем ────────────────────────────────
    public static List<LibraryTrack> ScanTree(Android.Net.Uri treeUri, IReadOnlyCollection<string> excluded,
        CancellationToken token = default)
    {
        var result = new List<LibraryTrack>();
        var resolver = Boot.Ctx.ContentResolver!;
        string? rootId = null;
        try { rootId = Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri); }
        catch (Exception ex) { Files.Log("saf tree id: " + ex.Message); }

        if (rootId is null) return result;
        var rootUri = Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(treeUri, rootId)!;
        string rootName = QueryDisplayName(resolver, rootUri) ?? "";
        Walk(rootUri, rootName, 0);
        return result;

        void Walk(Android.Net.Uri dirUri, string displayPath, int depth)
        {
            if (depth > 24 || result.Count >= MaxTracks) return;
            if (token.IsCancellationRequested) return;
            var children = ListChildren(dirUri);
            if (children is null) return;
            foreach (var (childUri, name, mime, docId) in children)
            {
                if (token.IsCancellationRequested || result.Count >= MaxTracks) return;
                if (mime == "vnd.android.document/directory")
                {
                    string child = string.IsNullOrEmpty(displayPath) ? name : displayPath + "/" + name;
                    if (IsExcluded(child, excluded)) continue;
                    Walk(childUri, child, depth + 1);
                    continue;
                }
                if (!LooksLikeAudio(name)) continue;
                string folder = displayPath;
                result.Add(new LibraryTrack
                {
                    Uri = childUri.ToString()!,
                    FilePath = null,
                    FileName = name,
                    Folder = folder,
                    Kind = KindLabel(name)
                });
            }
        }

        bool IsExcluded(string path, IReadOnlyCollection<string> list)
            => list.Any(x => path.Equals(x, StringComparison.OrdinalIgnoreCase)
                             || path.StartsWith(x + "/", StringComparison.OrdinalIgnoreCase));
    }

    private static string? QueryDisplayName(ContentResolver resolver, Android.Net.Uri uri)
    {
        try
        {
            using var cursor = resolver.Query(uri,
                new[] { Android.Provider.DocumentsContract.Document.ColumnDisplayName }, null, null, null);
            if (cursor is not null && cursor.MoveToFirst()) return cursor.GetString(0);
        }
        catch (Exception) { }
        return null;
    }

    /// <summary>Дети документа-папки: (uri, имя, mime, id).</summary>
    private static List<(Android.Net.Uri Uri, string Name, string Mime, string Id)>? ListChildren(Android.Net.Uri dirUri)
    {
        var list = new List<(Android.Net.Uri, string, string, string)>();
        try
        {
            string? docId = Android.Provider.DocumentsContract.GetDocumentId(dirUri);
            if (docId is null) return list;
            var childrenUri = Android.Provider.DocumentsContract.BuildChildDocumentsUriUsingTree(dirUri, docId)!;
            using var cursor = Boot.Ctx.ContentResolver!.Query(childrenUri, new[]
            {
                Android.Provider.DocumentsContract.Document.ColumnDocumentId,
                Android.Provider.DocumentsContract.Document.ColumnDisplayName,
                Android.Provider.DocumentsContract.Document.ColumnMimeType
            }, null, null, null);
            if (cursor is null) return list;
            int idCol = cursor.GetColumnIndexOrThrow(Android.Provider.DocumentsContract.Document.ColumnDocumentId);
            int nameCol = cursor.GetColumnIndexOrThrow(Android.Provider.DocumentsContract.Document.ColumnDisplayName);
            int mimeCol = cursor.GetColumnIndexOrThrow(Android.Provider.DocumentsContract.Document.ColumnMimeType);
            while (cursor.MoveToNext())
            {
                string? childId = cursor.GetString(idCol);
                string? name = cursor.GetString(nameCol);
                string? mime = cursor.GetString(mimeCol);
                if (childId is null || name is null) continue;
                var childUri = Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(dirUri, childId)!;
                list.Add((childUri, name, mime ?? "", childId));
            }
        }
        catch (Exception ex)
        {
            Files.Log("saf list: " + ex.Message);
        }
        return list;
    }

    /// <summary>Имя дерева SAF для заголовка библиотеки.</summary>
    public static string TreeTitle(Android.Net.Uri treeUri)
    {
        try
        {
            string? id = Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri);
            if (id is null) return treeUri.ToString()!;
            var docUri = Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(treeUri, id)!;
            return QueryDisplayName(Boot.Ctx.ContentResolver!, docUri) ?? id;
        }
        catch (Exception)
        {
            return treeUri.ToString()!;
        }
    }
}

/// <summary>
/// Обложки: у MediaStore берём готовый эскиз (быстро, без чтения файла),
/// у остальных — встроенную картинку через MediaMetadataRetriever. Кэш — файлы в filesDir/covers.
/// </summary>
public static class CoverLoader
{
    private static readonly Dictionary<string, string?> Cache = new(StringComparer.Ordinal);
    private static readonly object Lock = new();

    public static string? For(LibraryTrack track, int size = 512)
    {
        if (track.IsStream) return null;
        lock (Lock)
        {
            if (Cache.TryGetValue(track.Uri, out var known)) return known;
        }
        string? path = Load(track, size);
        lock (Lock) Cache[track.Uri] = path;
        return path;
    }

    private static string? Load(LibraryTrack track, int size)
    {
        try
        {
            var uri = Android.Net.Uri.Parse(track.Uri)!;
            string target = Path.Combine(Files.CoverDir, Hash("v2|" + track.Uri) + ".img");
            if (File.Exists(target) && new FileInfo(target).Length > 512) return target;

            // 1) встроенная обложка файла
            string? extracted = AudioProbe.ExtractCover(AudioSource.FromUri(uri), Files.CoverDir);
            if (extracted is not null) return extracted;

            // 2) эскиз этого трека из MediaStore (раньше номер трека подставлялся вместо номера
            //    альбома — могла прийти чужая обложка)
            if (track.Uri.StartsWith("content://media", StringComparison.Ordinal))
            {
                try
                {
                    using var bmp = Boot.Ctx.ContentResolver!.LoadThumbnail(uri, new Android.Util.Size(size, size), null);
                    if (bmp is not null) return Save(bmp, target);
                }
                catch (Exception) { }          // картинки нет — это не ошибка
            }
            return null;
        }
        catch (Exception ex)
        {
            Files.Log("cover load: " + ex.Message);
            return null;
        }
    }

    private static string? Save(Bitmap bmp, string target)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string temp = target + "." + Guid.NewGuid().ToString("N");
            using (var stream = File.Create(temp)) bmp.Compress(Bitmap.CompressFormat.Jpeg!, 92, stream);
            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Hash(string value)
    {
        var bytes = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes);
    }

    /// <summary>Теги для трека, у которого их ещё нет (SAF): MediaMetadataRetriever в фоне.</summary>
    public static void ReadTags(LibraryTrack track)
    {
        if (track.HasTags && track.SampleRate > 0) return;
        try
        {
            var source = AudioSource.FromUri(Android.Net.Uri.Parse(track.Uri)!);
            var format = AudioProbe.ProbeFormat(source);
            var tags = AudioProbe.ReadTags(source);
            if (!string.IsNullOrWhiteSpace(tags.Title)) track.Title = tags.Title;
            if (!string.IsNullOrWhiteSpace(tags.Artist)) track.Artist = tags.Artist;
            if (!string.IsNullOrWhiteSpace(tags.Album)) track.Album = tags.Album;
            if (tags.Number > 0) track.Number = tags.Number;
            if (!string.IsNullOrWhiteSpace(tags.AlbumArtist)) track.AlbumArtist = tags.AlbumArtist;
            track.SampleRate = format.SampleRate;
            track.BitDepth = format.BitDepth;
            track.BitRate = format.BitRate;
            if (track.DurationMs <= 0 && format.Duration > 0) track.DurationMs = (long)(format.Duration * 1000);
            track.HasTags = true;
            if (string.IsNullOrEmpty(track.Kind)) track.Kind = format.CodecName.ToUpperInvariant();
        }
        catch (Exception ex)
        {
            Files.Log("tags: " + track.FileName + ": " + ex.Message);
        }
    }
}

/// <summary>Кэш прочитанных тегов между запусками (как tags.json в Windows-плеере).</summary>
public static class TagCache
{
    private sealed class Entry
    {
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Album { get; set; } = "";
        public long Duration { get; set; }
        public string AlbumArtist { get; set; } = "";
        /// <summary>null — запись сделана до того, как плеер научился читать номера.</summary>
        public int? Number { get; set; }
    }

    private static Dictionary<string, Entry>? _map;
    private static readonly object Lock = new();

    private static Dictionary<string, Entry> Map
    {
        get
        {
            if (_map is not null) return _map;
            try
            {
                if (File.Exists(Files.TagCachePath))
                {
                    var text = File.ReadAllText(Files.TagCachePath);
                    _map = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Entry>>(text) ?? new();
                }
                else _map = new();
            }
            catch (Exception) { _map = new(); }
            return _map;
        }
    }

    public static void Apply(LibraryTrack track)
    {
        lock (Lock)
        {
            if (!Map.TryGetValue(track.Uri, out var entry)) return;
            if (string.IsNullOrEmpty(track.Title)) track.Title = entry.Title;
            if (string.IsNullOrEmpty(track.Artist)) track.Artist = entry.Artist;
            if (string.IsNullOrEmpty(track.Album)) track.Album = entry.Album;
            if (track.DurationMs <= 0) track.DurationMs = entry.Duration;
            if (track.AlbumArtist.Length == 0) track.AlbumArtist = entry.AlbumArtist;
            if (track.Number == 0) track.Number = entry.Number ?? 0;
        }
    }

    public static void Store(LibraryTrack track)
    {
        lock (Lock)
        {
            Map[track.Uri] = new Entry
            {
                Title = track.Title,
                Artist = track.Artist,
                Album = track.Album,
                Duration = track.DurationMs,
                AlbumArtist = track.AlbumArtist,
                Number = track.Number
            };
        }
    }

    public static void Save()
    {
        try
        {
            lock (Lock)
            {
                File.WriteAllText(Files.TagCachePath, System.Text.Json.JsonSerializer.Serialize(Map));
            }
        }
        catch (Exception ex)
        {
            Files.Log("tagcache save: " + ex.Message);
        }
    }
}
