using System;
using Path = System.IO.Path;
using System.IO;
using Android.App;
using Android.Content;
using Android.Graphics;
using Walkman.Player.Droid.Audio;
using Walkman.Player.Droid.Core;
using Walkman.Player.Droid.Ui;

namespace Walkman.Player.Droid;

/// <summary>
/// Старт приложения: контекст, дизайн-токены, каталоги и движок.
/// Раньше это был класс-наследник Android.App.Application, но на OnePlus/ColorOS (Android 13)
/// активация managed-Application падала с «Unable to activate instance of type …App from
/// native handle». Поэтому инициализация идёт из MainActivity и строго один раз.
/// </summary>
public static class Boot
{
    private static readonly object Gate = new();
    private static bool _done;

    /// <summary>Контекст приложения (не Activity): живёт всё время работы процесса.</summary>
    public static Context Ctx { get; private set; } = null!;

    public static void Init(Context context)
    {
        lock (Gate)
        {
            if (_done) return;
            _done = true;
        }

        Ctx = context.ApplicationContext ?? context;
        Tr.Init(Ctx);
        Skin.Init(Ctx);
        Files.PrepareDirectories();
        PlayerHub.Instance.Init(Ctx);
        MediaControl.Init(Ctx);
    }
}

/// <summary>Ассеты из APK: кассета, иконки экрана, данные прошивки.</summary>
public static class Assets
{
    public static Stream? Open(string path)
    {
        try { return Boot.Ctx.Assets!.Open(path.Replace('\\', '/').TrimStart('/')); }
        catch (Exception) { return null; }
    }

    public static bool Exists(string path)
    {
        try
        {
            using var s = Boot.Ctx.Assets!.Open(path.Replace('\\', '/').TrimStart('/'));
            return s is not null;
        }
        catch (Exception) { return false; }
    }

    public static byte[]? ReadAll(string path)
    {
        using var s = Open(path);
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public static string? ReadText(string path)
    {
        using var s = Open(path);
        if (s is null) return null;
        using var reader = new StreamReader(s);
        return reader.ReadToEnd();
    }

    private static readonly System.Collections.Generic.Dictionary<string, Bitmap> BitmapCache = new();

    /// <summary>Картинка из ассетов с кэшем (кассета: 9 корпусов + 171 кадр катушек).</summary>
    public static Bitmap? Bitmap(string path)
    {
        if (BitmapCache.TryGetValue(path, out var cached)) return cached;
        using var s = Open(path);
        if (s is null) return null;
        var bmp = BitmapFactory.DecodeStream(s);
        if (bmp is not null) BitmapCache[path] = bmp;
        return bmp;
    }
}

/// <summary>Каталоги приложения: состояние, кэш обложек.</summary>
public static class Files
{
    public static string BaseDir { get; private set; } = "";

    public static string SessionPath => Path.Combine(BaseDir, "session.json");

    public static string TagCachePath => Path.Combine(BaseDir, "tags.json");

    public static string CoverDir => Path.Combine(BaseDir, "covers");

    public static string LogPath => Path.Combine(BaseDir, "walkman.log");

    public static void PrepareDirectories()
    {
        try
        {
            BaseDir = Boot.Ctx.FilesDir!.AbsolutePath!;
            Directory.CreateDirectory(BaseDir);
            Directory.CreateDirectory(CoverDir);
        }
        catch (Exception)
        {
            BaseDir = Boot.Ctx.CacheDir!.AbsolutePath!;
        }
    }

    private static readonly object LogLock = new();

    /// <summary>Журнал в файле: сбои видны без adb logcat (в UI показываем короткую строку).</summary>
    public static void Log(string message)
    {
        try { Android.Util.Log.Info("WALKMAN", message); } catch (Exception) { }
        try
        {
            lock (LogLock)
            {
                if (new FileInfo(LogPath).Exists && new FileInfo(LogPath).Length > 512 * 1024)
                    File.Delete(LogPath);
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch (Exception) { }
    }
}

/// <summary>
/// Строки интерфейса на выбранном языке. Тексты лежат в Resources/values-*/strings.xml
/// (английский — по умолчанию, плюс 17 переводов); склонения «1 трек / 2 трека / 5 треков» —
/// через &lt;plurals&gt;, по правилам каждого языка. Язык — «как в системе» или выбранный в настройках.
/// </summary>
public static class Tr
{
    /// <summary>Языки интерфейса: тег (BCP 47) и самоназвание. Пустой тег — как в системе.</summary>
    public static readonly (string Tag, string Name)[] Languages =
    {
        ("en", "English"), ("ru", "Русский"), ("uk", "Українська"), ("be", "Беларуская"), ("kk", "Қазақша"),
        ("de", "Deutsch"), ("fr", "Français"), ("es", "Español"), ("pt", "Português"), ("it", "Italiano"),
        ("pl", "Polski"), ("tr", "Türkçe"), ("zh", "中文"), ("ja", "日本語"), ("ko", "한국어"),
        ("id", "Bahasa Indonesia"), ("vi", "Tiếng Việt"), ("hi", "हिन्दी")
    };

    private const string PrefsName = "walkman-ui";
    private const string KeyLanguage = "language";
    private static Context? _ctx;
    private static bool _loaded;

    /// <summary>Выбранный язык ("" — как в системе).</summary>
    public static string Language { get; private set; } = "";

    private static void Load(Context context)
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            var prefs = context.ApplicationContext!.GetSharedPreferences(PrefsName, FileCreationMode.Private);
            Language = prefs?.GetString(KeyLanguage, "") ?? "";
        }
        catch (Exception) { Language = ""; }
    }

    /// <summary>Контекст с нужным языком (для Activity — в AttachBaseContext).</summary>
    public static Context Wrap(Context context)
    {
        Load(context);
        if (string.IsNullOrEmpty(Language)) return context;
        var config = new Android.Content.Res.Configuration(context.Resources!.Configuration);
        var locale = Java.Util.Locale.ForLanguageTag(Language)!;
        config.SetLocale(locale);
        config.SetLayoutDirection(locale);
        return context.CreateConfigurationContext(config) ?? context;
    }

    public static void Init(Context appContext)
    {
        Load(appContext);
        _ctx = Wrap(appContext);
    }

    /// <summary>Сменить язык (Activity после этого пересоздаётся).</summary>
    public static void SetLanguage(Context context, string tag)
    {
        Language = tag ?? "";
        try
        {
            context.ApplicationContext!.GetSharedPreferences(PrefsName, FileCreationMode.Private)!
                .Edit()!.PutString(KeyLanguage, Language)!.Apply();
        }
        catch (Exception) { }
        _ctx = Wrap(context.ApplicationContext ?? context);
    }

    private static Context Ctx => _ctx ?? Boot.Ctx;

    public static string S(int id) => Ctx.GetString(id) ?? "";

    public static string F(int id, params object?[] args)
    {
        try { return string.Format(S(id), args); }
        catch (FormatException) { return S(id); }
    }

    private static string Plural(int id, int n)
    {
        try { return string.Format(Ctx.Resources!.GetQuantityString(id, n) ?? "{0}", n); }
        catch (Exception) { return n.ToString(); }
    }

    /// <summary>«5 треков», «1 track», «3 canciones».</summary>
    public static string Tracks(int n) => Plural(Resource.Plurals.tracks, n);

    public static string Albums(int n) => Plural(Resource.Plurals.albums, n);
}
