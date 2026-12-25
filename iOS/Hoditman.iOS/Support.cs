using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Foundation;

namespace Hoditman.Droid;

/// <summary>Ключи строк для файлов, общих с Android: там это идентификаторы ресурсов, здесь — сами ключи.</summary>
public static class Resource
{
    public static class String
    {
        public const string unit_bit = "unit_bit", unit_kbps = "unit_kbps", unit_khz = "unit_khz";
        public const string no_album = "unknown_artist", unknown_artist = "unknown_artist";
    }
}

/// <summary>Строки интерфейса: файлы Lang/*.txt плеера для Windows, «ключ|текст», английский — запасной.</summary>
public static class Tr
{
    public static readonly (string Tag, string Name)[] Languages =
    {
        ("en", "English"), ("ru", "Русский"), ("uk", "Українська"), ("be", "Беларуская"), ("kk", "Қазақша"),
        ("de", "Deutsch"), ("fr", "Français"), ("es", "Español"), ("pt", "Português"), ("it", "Italiano"),
        ("pl", "Polski"), ("tr", "Türkçe"), ("zh", "中文"), ("ja", "日本語"), ("ko", "한국어"),
        ("id", "Bahasa Indonesia"), ("vi", "Tiếng Việt"), ("hi", "हिन्दी")
    };

    private static readonly Dictionary<string, string> English = Table("en");
    private static Dictionary<string, string> _table = English;
    private static string _code = "en";
    private static CultureInfo _culture = CultureInfo.InvariantCulture;

    /// <summary>Пустой код — как в системе.</summary>
    public static void Set(string? code)
    {
        string want = string.IsNullOrEmpty(code) ? (NSLocale.PreferredLanguages.FirstOrDefault() ?? "en").Split('-')[0] : code;
        _code = Languages.Any(l => l.Tag == want) ? want : "en";
        _table = _code == "en" ? English : Table(_code);
        try { _culture = CultureInfo.GetCultureInfo(_code); } catch (CultureNotFoundException) { }
    }

    public static string S(string key) => _table.TryGetValue(key, out var v) || English.TryGetValue(key, out v) ? v : key;
    public static string F(string key, params object[] args) => string.Format(_culture, S(key), args);
    public static string Tracks(int n) => Plural("tracks", n);
    public static string Albums(int n) => Plural("albums", n);

    private static string Plural(string key, int n)
    {
        int d = n % 10, h = n % 100;
        string form = _code switch
        {
            "ru" or "uk" or "be" => d == 1 && h != 11 ? "one" : d is >= 2 and <= 4 && (h < 12 || h > 14) ? "few" : "many",
            "pl" => n == 1 ? "one" : d is >= 2 and <= 4 && (h < 12 || h > 14) ? "few" : "many",
            "fr" or "hi" => n < 2 ? "one" : "other",
            "zh" or "ja" or "ko" or "id" or "vi" => "other",
            _ => n == 1 ? "one" : "other"
        };
        foreach (string k in new[] { key + "." + form, key + ".other", key + ".many" })
            if (_table.TryGetValue(k, out var v) || English.TryGetValue(k, out v)) return string.Format(_culture, v, n);
        return n.ToString(_culture);
    }

    /// <summary>Строки, которые есть только у телефонной версии: strings.xml плеера для Android.</summary>
    private static Dictionary<string, string> Android(string code)
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = typeof(Tr).Assembly.GetManifestResourceStream("Strings." + (code == "en" ? "values" : "values-" + (code == "id" ? "in" : code)) + ".xml");
        if (stream is null) return table;
        foreach (var item in System.Xml.Linq.XDocument.Load(stream).Root!.Elements("string"))
            if (item.Attribute("name")?.Value is { } key) table[key] = item.Value.Replace("\\n", "\n").Replace("\\'", "'").Replace("\\\"", "\"");
        return table;
    }

    private static Dictionary<string, string> Table(string code)
    {
        var table = Android(code);
        using var stream = typeof(Tr).Assembly.GetManifestResourceStream($"Lang.{code}.txt");
        if (stream is null) return table;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            int bar = line.IndexOf('|');
            if (bar > 0 && line[0] != '#') table[line[..bar].Trim()] = line[(bar + 1)..].Trim().Replace("\\n", "\n");
        }
        return table;
    }
}

/// <summary>Папки приложения. Музыка лежит в Documents: она видна в «Файлах» как папка HODITMAN.</summary>
public static class Files
{
    public static readonly string Music = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public static readonly string Data = Ensure(NSSearchPath.GetDirectories(NSSearchPathDirectory.ApplicationSupportDirectory, NSSearchPathDomain.User)[0]);
    public static readonly string Covers = Ensure(Path.Combine(Data, "covers"));

    private static string Ensure(string folder) { Directory.CreateDirectory(folder); return folder; }
    public static string Asset(string path) => Path.Combine(NSBundle.MainBundle.BundlePath, path);
    public static void Log(string text) => Console.WriteLine("HODITMAN " + text);
}
