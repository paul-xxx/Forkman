using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Walkman.Player.Win;

/// <summary>
/// Публичная ссылка на обложку для Discord: Discord показывает только картинки по https,
/// локальную обложку передать нельзя. Ищем альбом (или трек, если альбома нет) по
/// исполнителю в открытых каталогах iTunes, затем Deezer. Берём результат, только если
/// исполнитель и альбом/название совпали — чужую обложку лучше не показывать, тогда
/// остаётся логотип WALKMAN. Найденные ссылки хранятся на диске, ненайденные — до выхода.
/// В каталоги уходят только исполнитель и альбом/название.
/// </summary>
public sealed class CoverLookup
{
    private static readonly HttpClient Http = CreateHttp();
    private readonly object _gate = new();
    private readonly Dictionary<string, string?> _cache = new();
    private readonly HashSet<string> _pending = new();
    private readonly string? _file;

    /// <param name="cacheFile">Файл кэша найденных ссылок (null — только в памяти).</param>
    public CoverLookup(string? cacheFile)
    {
        _file = cacheFile;
        try
        {
            if (_file is not null && File.Exists(_file) &&
                JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_file)) is { } saved)
                foreach (var (k, v) in saved) _cache[k] = v;
        }
        catch (Exception) { }
    }

    public static string DefaultCacheFile()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WalkmanPlayer");
        return Path.Combine(dir, "discord-covers.json");
    }

    /// <summary>
    /// Ссылка из кэша; если трека там ещё нет — запускает поиск в фоне и возвращает null
    /// (таймер интерфейса спросит снова).
    /// </summary>
    public string? Get(string artist, string album, string title)
    {
        string? key = Key(artist, album, title);
        if (key is null) return null;
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var url)) return url;
            if (!_pending.Add(key)) return null;
        }
        _ = Task.Run(async () =>
        {
            string? url = null;
            try { url = await FindAsync(artist, album, title).ConfigureAwait(false); }
            catch (Exception) { }
            lock (_gate)
            {
                _pending.Remove(key);
                _cache[key] = url;
                if (url is not null) Save();
            }
        });
        return null;
    }

    private static string? Key(string artist, string album, string title)
    {
        string a = Norm(artist);
        if (a.Length == 0 || Norm(album).Length + Norm(title).Length == 0) return null;
        return Norm(album).Length > 0 ? a + "|" + Norm(album) : a + "||" + Norm(title);
    }

    private void Save()
    {
        if (_file is null) return;
        try
        {
            var found = _cache.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value!);
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(found));
        }
        catch (Exception) { }
    }

    /// <summary>Поиск по сети: iTunes, затем Deezer.</summary>
    public static async Task<string?> FindAsync(string artist, string album, string title)
    {
        bool byAlbum = Norm(album).Length > 0;
        string term = Uri.EscapeDataString(artist + " " + (byAlbum ? album : title));
        string itunes = byAlbum
            ? $"https://itunes.apple.com/search?media=music&entity=album&limit=15&term={term}"
            : $"https://itunes.apple.com/search?media=music&entity=song&limit=15&term={term}";
        string? url = await TryAsync(itunes, j => PickItunes(j, artist, byAlbum ? album : title, byAlbum)).ConfigureAwait(false);
        if (url is not null) return url;
        string deezer = byAlbum
            ? $"https://api.deezer.com/search/album?limit=15&q={term}"
            : $"https://api.deezer.com/search?limit=15&q={term}";
        return await TryAsync(deezer, j => PickDeezer(j, artist, byAlbum ? album : title, byAlbum)).ConfigureAwait(false);
    }

    private static async Task<string?> TryAsync(string url, Func<JsonNode, string?> pick)
    {
        try
        {
            string json = await Http.GetStringAsync(url).ConfigureAwait(false);
            return JsonNode.Parse(json) is { } j ? pick(j) : null;
        }
        catch (Exception) { return null; }
    }

    // ─── разбор ответов (static — для автотеста без сети) ────────────────
    public static string? PickItunes(JsonNode json, string artist, string name, bool byAlbum)
    {
        if (json["results"] is not JsonArray results) return null;
        foreach (var r in results)
        {
            string a = Str(r?["artistName"]), n = Str(r?[byAlbum ? "collectionName" : "trackName"]);
            string art = Str(r?["artworkUrl100"]);
            if (art.StartsWith("https://") && Same(artist, a) && Same(name, n))
                return art.Replace("100x100bb", "512x512bb");
        }
        return null;
    }

    public static string? PickDeezer(JsonNode json, string artist, string name, bool byAlbum)
    {
        if (json["data"] is not JsonArray data) return null;
        foreach (var r in data)
        {
            string a = Str(r?["artist"]?["name"]), n = Str(r?["title"]);
            string art = Str(byAlbum ? r?["cover_xl"] : r?["album"]?["cover_xl"]);
            if (art.StartsWith("https://") && Same(artist, a) && Same(name, n)) return art;
        }
        return null;
    }

    private static string Str(JsonNode? n)
    {
        try { return n?.GetValue<string>() ?? ""; } catch (Exception) { return ""; }
    }

    /// <summary>
    /// Совпадение без учёта регистра, знаков, «ё», приписок вроде «(Deluxe)», «- Remastered»
    /// и «feat.»: одно должно целиком входить в другое.
    /// </summary>
    public static bool Same(string mine, string theirs)
    {
        string a = Norm(Core(mine)), b = Norm(Core(theirs));
        if (a.Length == 0 || b.Length == 0) return false;
        return a == b || (a.Length >= 4 && b.Length >= 4 && (a.Contains(b) || b.Contains(a)));
    }

    private static string Core(string s)
    {
        int cut = s.Length;
        foreach (string mark in new[] { " (", " [", " - ", " feat", " ft.", " featuring" })
        {
            int i = s.IndexOf(mark, StringComparison.OrdinalIgnoreCase);
            if (i > 0 && i < cut) cut = i;
        }
        return s[..cut];
    }

    private static string Norm(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c == 'ё' || c == 'Ё' ? 'е' : c));
        }
        // «й» после FormD теряет кратку — не страшно, сравниваются обе стороны одинаково
        return sb.ToString();
    }

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("WalkmanPlayer/1.0");
        return h;
    }

    /// <summary>Автотест: разбор ответов и сравнение названий (без сети); live — ещё и настоящий поиск.</summary>
    public static string SelfTest(bool live)
    {
        var log = new StringBuilder();
        void Check(bool ok, string what) => log.AppendLine((ok ? "[ok] " : "[ОШИБКА] ") + what);

        Check(Same("Daft Punk", "daft punk"), "регистр");
        Check(Same("Discovery", "Discovery (Deluxe Edition)"), "приписка (Deluxe)");
        Check(Same("Ёлка", "Елка"), "ё = е");
        Check(Same("Beyoncé", "Beyonce"), "диакритика");
        Check(!Same("Discovery", "Homework"), "разные альбомы не совпадают");
        Check(!Same("A", "ABBA"), "короткое не цепляется за длинное");

        var itunes = JsonNode.Parse("""
            {"results":[
              {"artistName":"Someone Else","collectionName":"Discovery","artworkUrl100":"https://x/1/100x100bb.jpg"},
              {"artistName":"Daft Punk","collectionName":"Discovery","artworkUrl100":"https://x/2/100x100bb.jpg"}]}
            """)!;
        Check(PickItunes(itunes, "Daft Punk", "Discovery", true) == "https://x/2/512x512bb.jpg", "iTunes: выбран нужный исполнитель, 512 px");
        Check(PickItunes(itunes, "EmpireB", "B-Show #006", true) is null, "iTunes: нет совпадения → null (останется логотип)");

        var deezer = JsonNode.Parse("""
            {"data":[{"title":"Get Lucky","artist":{"name":"Daft Punk"},"album":{"cover_xl":"https://d/xl.jpg"}}]}
            """)!;
        Check(PickDeezer(deezer, "Daft Punk", "Get Lucky (Radio Edit)", false) == "https://d/xl.jpg", "Deezer: трек без альбома → обложка его альбома");

        string tmp = Path.Combine(Path.GetTempPath(), "walkman-covers-test-" + Environment.ProcessId + ".json");
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Dictionary<string, string> { ["daftpunk|discovery"] = "https://cached" }));
        var c = new CoverLookup(tmp);
        Check(c.Get("Daft Punk", "Discovery", "One More Time") == "https://cached", "кэш с диска, без запроса в сеть");
        Check(c.Get("", "Album", "T") is null, "без исполнителя не ищем");
        File.Delete(tmp);

        if (live)
        {
            string? a = FindAsync("Daft Punk", "Discovery", "").GetAwaiter().GetResult();
            Check(a?.StartsWith("https://") == true, "сеть: Daft Punk — Discovery → " + (a ?? "нет"));
            string? b = FindAsync("Daft Punk", "", "Get Lucky").GetAwaiter().GetResult();
            Check(b?.StartsWith("https://") == true, "сеть: трек Get Lucky → " + (b ?? "нет"));
        }
        return log.ToString();
    }
}
