using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Data;
using System.Windows.Markup;

namespace Walkman.Player.Win;

/// <summary>
/// Строки интерфейса на выбранном языке. Тексты лежат в Lang/&lt;код&gt;.txt (встроены в exe):
/// строка «ключ|текст», {0} — подстановки, «ключ.one|…», «.few», «.many», «.other» — формы
/// числа (как в Android-версии: те же ключи и те же переводы, где тексты совпадают).
/// Английский — запасной: если ключа нет в выбранном языке, берётся он.
/// В XAML: <c>Text="{local:Tr library_title}"</c> — привязка, текст меняется сразу при смене
/// языка; строки, собранные в коде, окна пересобирают по событию <see cref="Changed"/>.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc I { get; } = new();

    /// <summary>Языки в списке настроек: код и название на самом языке.</summary>
    public static readonly (string Code, string Name)[] Languages =
    {
        ("en", "English"), ("ru", "Русский"), ("uk", "Українська"), ("be", "Беларуская"),
        ("kk", "Қазақша"), ("de", "Deutsch"), ("fr", "Français"), ("es", "Español"),
        ("pt", "Português"), ("it", "Italiano"), ("pl", "Polski"), ("tr", "Türkçe"),
        ("zh", "中文"), ("ja", "日本語"), ("ko", "한국어"), ("id", "Bahasa Indonesia"),
        ("vi", "Tiếng Việt"), ("hi", "हिन्दी"),
    };

    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new();
    private static Dictionary<string, string> _current = new();
    private static Dictionary<string, string> _english = new();

    /// <summary>Код языка, на котором сейчас интерфейс.</summary>
    public static string Current { get; private set; } = "";

    /// <summary>Числа и единицы — по правилам языка интерфейса (44,1 кГц / 44.1 kHz).</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.CurrentCulture;

    /// <summary>Язык сменился: пересоберите строки, собранные в коде.</summary>
    public static event Action? Changed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => T(key);

    /// <summary>Выбрать язык; пустая строка — как в системе (если такого перевода нет — английский).</summary>
    public static void Set(string? code)
    {
        string resolved = Resolve(code);
        if (resolved == Current) return;
        _english = Table("en");
        _current = Table(resolved);
        Current = resolved;
        try { Culture = CultureInfo.GetCultureInfo(resolved); }
        catch (CultureNotFoundException) { Culture = CultureInfo.InvariantCulture; }
        I.PropertyChanged?.Invoke(I, new PropertyChangedEventArgs(Binding.IndexerName));
        Changed?.Invoke();
    }

    private static string Resolve(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code) && Languages.Any(l => l.Code == code)) return code;
        string system = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (system == "in") system = "id";
        return Languages.Any(l => l.Code == system) ? system : "en";
    }

    private static void EnsureLoaded()
    {
        if (Current.Length == 0) Set("");
    }

    public static string T(string key)
    {
        EnsureLoaded();
        if (_current.TryGetValue(key, out var text)) return text;
        if (_english.TryGetValue(key, out text)) return text;
        return key;
    }

    public static string F(string key, params object?[] args) => string.Format(Culture, T(key), args);

    /// <summary>«5 треков» / «5 tracks» — форма числа по правилам языка.</summary>
    public static string P(string key, long n)
    {
        EnsureLoaded();
        string form = Plural(Current, n);
        foreach (var k in new[] { $"{key}.{form}", $"{key}.other", $"{key}.many" })
        {
            if (_current.TryGetValue(k, out var text) || _english.TryGetValue(k, out text))
                return string.Format(Culture, text, n);
        }
        return n.ToString(Culture);
    }

    /// <summary>Категории CLDR для языков списка (дробей в счётчиках нет).</summary>
    private static string Plural(string lang, long n)
    {
        long mod10 = n % 10, mod100 = n % 100;
        switch (lang)
        {
            case "ru" or "uk" or "be":
                if (mod10 == 1 && mod100 != 11) return "one";
                if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14) return "few";
                return "many";
            case "pl":
                if (n == 1) return "one";
                if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14) return "few";
                return "many";
            case "fr" or "hi":
                return n is 0 or 1 ? "one" : "other";
            case "zh" or "ja" or "ko" or "id" or "vi":
                return "other";
            default:
                return n == 1 ? "one" : "other";
        }
    }

    private static Dictionary<string, string> Table(string code)
    {
        lock (Tables)
        {
            if (Tables.TryGetValue(code, out var table)) return table;
            table = new Dictionary<string, string>(StringComparer.Ordinal);
            var asm = typeof(Loc).Assembly;
            using var stream = asm.GetManifestResourceStream($"Lang.{code}.txt");
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    int bar = line.IndexOf('|');
                    if (bar <= 0) continue;
                    table[line[..bar].Trim()] = line[(bar + 1)..].TrimEnd().Replace("\\n", Environment.NewLine);
                }
            }
            Tables[code] = table;
            return table;
        }
    }
}

/// <summary>
/// <c>{local:Tr ключ}</c> в XAML: привязка к строке <see cref="Loc"/> — обновляется при смене языка.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }

    public TrExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
        => new Binding($"[{Key}]") { Source = Loc.I, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
