using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Walkman.Player.Win;

/// <summary>
/// Где взять ffmpeg. Порядок:
/// 1) ffmpeg.exe рядом с WalkmanPlayer.exe;
/// 2) копия, зашитая в publish-сборку (сборка Walkman.Tools): при первом запуске распаковывается в
///    %LOCALAPPDATA%\WalkmanPlayer\tools\&lt;метка&gt;\ffmpeg.exe и дальше берётся оттуда;
/// 3) «ffmpeg» из PATH (Debug и обычный Release).
/// </summary>
public static class FFTools
{
    private static readonly Lazy<string> FfmpegPath = new(Resolve, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string Ffmpeg => FfmpegPath.Value;

    /// <summary>Распаковать заранее, в фоне (вызывается при запуске).</summary>
    public static void Warmup() => ThreadPool.QueueUserWorkItem(_ => { _ = Ffmpeg; });

    /// <summary>Метка встроенного ffmpeg (размер и дата исходника) — задаётся при publish, иначе null.</summary>
    public static string? BundledStamp => typeof(FFTools).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "FfmpegStamp")?.Value;

    private static string Resolve()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(local)) return local;

        string? stamp = BundledStamp;
        if (!string.IsNullOrEmpty(stamp))
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WalkmanPlayer", "tools", stamp);
                string target = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(target)) return target;
                if (Extract(dir, target)) return target;
            }
            catch (Exception)
            {
                // не вышло — попробуем PATH
            }
        }
        return "ffmpeg";
    }

    private static bool Extract(string dir, string target)
    {
        // отдельная сборка грузится только здесь, один раз — в обычные запуски она в память не попадает
        var tools = Assembly.Load("Walkman.Tools");
        using var source = tools.GetManifestResourceStream("ffmpeg.exe");
        if (source is null) return false;

        Directory.CreateDirectory(dir);
        string temp = target + "." + Environment.ProcessId + ".tmp";
        using (var file = File.Create(temp)) source.CopyTo(file);
        try
        {
            File.Move(temp, target);
        }
        catch (IOException) when (File.Exists(target))
        {
            File.Delete(temp);                 // вторая копия плеера успела раньше
        }

        // старые версии рядом — удалить
        foreach (var old in Directory.GetDirectories(Path.GetDirectoryName(dir)!))
        {
            if (string.Equals(old, dir, StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(old, recursive: true); } catch (Exception) { }
        }
        return true;
    }
}
