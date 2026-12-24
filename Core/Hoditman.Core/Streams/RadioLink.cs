using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Hoditman.Core.Streams;

/// <summary>Поток, который пользователь добавил в библиотеку.</summary>
public sealed class RadioStation
{
    public string Url { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Имя дал пользователь: станция своим его не заменит.</summary>
    public bool Named { get; set; }
    public string Codec { get; set; } = "";
    public int Kbps { get; set; }

    public string Line => (Codec + (Kbps > 0 ? " " + Kbps : "")).Trim();
}

/// <summary>Ссылки на потоки: что считать ссылкой, что внутри плейлистов, как разобрать название песни.</summary>
public static class RadioLink
{
    /// <summary>Это поток, а не файл.</summary>
    public static bool Is(string? address) => address is not null
        && (address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || address.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase));

    /// <summary>То, что ввели руками, → настоящая ссылка; null — это не ссылка.</summary>
    public static string? Clean(string? typed)
    {
        string text = (typed ?? "").Trim().Trim('"', '<', '>');
        if (text.Length == 0 || text.IndexOfAny(new[] { ' ', '\n', '\r', '\t' }) >= 0) return null;
        if (text.StartsWith("icy://", StringComparison.OrdinalIgnoreCase)) text = "http://" + text[6..];
        if (!text.Contains("://")) text = "http://" + text;
        if (!Is(text) || !Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        return uri.Host.Contains('.') || uri.Host.Contains(':') || uri.Host == "localhost" ? uri.AbsoluteUri : null;
    }

    /// <summary>Пока станция не назвалась сама — её адрес.</summary>
    public static string HostOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
        return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
    }

    /// <summary>Относительный адрес → полный. На Android и Linux .NET считает «/live» путём к файлу, поэтому такие собираем сами.</summary>
    public static Uri? Join(Uri from, string address)
    {
        address = address.Trim();
        if (address.StartsWith("//", StringComparison.Ordinal)) address = from.Scheme + ":" + address;
        else if (address.StartsWith('/')) address = from.GetLeftPart(UriPartial.Authority) + address;
        return Uri.TryCreate(from, address, out var uri) ? uri : null;
    }

    /// <summary>Адреса из M3U, PLS или XSPF; относительные — от адреса самого плейлиста.</summary>
    public static List<string> Playlist(string text, Uri from)
    {
        var found = new List<string>();
        void Add(string address)
        {
            address = address.Trim();
            if (address.StartsWith("icy://", StringComparison.OrdinalIgnoreCase)) address = "http://" + address[6..];
            if (address.Length > 0 && Join(from, address) is { } uri && Is(uri.AbsoluteUri) && !found.Contains(uri.AbsoluteUri)) found.Add(uri.AbsoluteUri);
        }
        string start = text.TrimStart('\uFEFF', ' ', '\r', '\n');
        if (start.StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase))
            foreach (Match m in Regex.Matches(start, @"^\s*File\d+\s*=(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)) Add(m.Groups[1].Value);
        else if (start.StartsWith('<'))
            foreach (Match m in Regex.Matches(start, @"<location>\s*([^<]+?)\s*</location>", RegexOptions.IgnoreCase)) Add(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value));
        else
            foreach (string line in start.Split('\n')) if (!line.TrimStart().StartsWith('#')) Add(line);
        return found;
    }

    /// <summary>«StreamTitle='Исполнитель - Песня';» → «Исполнитель - Песня».</summary>
    public static string? IcyTitle(string block)
    {
        const string key = "StreamTitle='";
        int at = block.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        at += key.Length;
        int end = block.IndexOf("';", at, StringComparison.Ordinal);      // апострофы внутри названия не экранируют
        if (end < 0) end = block.LastIndexOf('\'');
        return end >= at ? block[at..end].Trim() : null;
    }

    /// <summary>«Исполнитель - Песня» → две части; без дефиса — только песня.</summary>
    public static (string Artist, string Title) Split(string song)
    {
        int at = song.IndexOf(" - ", StringComparison.Ordinal);
        return at <= 0 || at + 3 >= song.Length ? ("", song.Trim()) : (song[..at].Trim(), song[(at + 3)..].Trim());
    }

    private static readonly Encoding Strict = new UTF8Encoding(false, true);

    /// <summary>Станции пишут то в UTF-8, то в Windows-1251, то в Latin-1 и нигде об этом не говорят.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        try { return Strict.GetString(bytes); }
        catch (DecoderFallbackException) { }
        int pairs = 0, single = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] < 0xC0) continue;
            if (i + 1 < bytes.Length && bytes[i + 1] >= 0xC0) pairs++;
            else if (i == 0 || bytes[i - 1] < 0xC0) single++;
        }
        // в русском тексте буквы старше 0xC0 идут подряд, в европейском — по одной
        if (pairs <= single) return Encoding.Latin1.GetString(bytes);
        return CodePagesEncodingProvider.Instance.GetEncoding(1251)!.GetString(bytes);
    }
}
