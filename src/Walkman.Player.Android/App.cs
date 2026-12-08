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
/// Приложение целиком: один экземпляр настроек, движка и медиатеки — как одно окно на Windows.
/// </summary>
[Application(Label = "WALKMAN", HardwareAccelerated = true, AllowBackup = true)]
public class App : Application
{
    private static App? _self;

    /// <summary>Контекст приложения (не Activity): живёт всё время работы процесса.</summary>
    public static Context Ctx => _self!;

    public override void OnCreate()
    {
        base.OnCreate();
        _self = this;
        Skin.Init(this);
        Files.PrepareDirectories();
        PlayerHub.Instance.Init(this);
    }
}

/// <summary>Ассеты из APK: кассета, иконки экрана, данные прошивки.</summary>
public static class Assets
{
    public static Stream? Open(string path)
    {
        try { return App.Ctx.Assets!.Open(path.Replace('\\', '/').TrimStart('/')); }
        catch (Exception) { return null; }
    }

    public static bool Exists(string path)
    {
        try
        {
            using var s = App.Ctx.Assets!.Open(path.Replace('\\', '/').TrimStart('/'));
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
        BaseDir = App.Ctx.FilesDir!.AbsolutePath!;
        Directory.CreateDirectory(BaseDir);
        Directory.CreateDirectory(CoverDir);
    }

    private static readonly object LogLock = new();

    /// <summary>Журнал в файле: сбои видны без adb logcat (в UI показываем короткую строку).</summary>
    public static void Log(string message)
    {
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
