using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Walkman.Player.Win;

/// <summary>
/// Ассеты, зашитые в exe: картинки кассеты, vinylcoeff.csv, модель DSEE. Путь — как раньше на
/// диске («assets/cassette/pictures/chf.jpg»). Если рядом с exe лежит такой же файл, берётся он
/// (можно подменить без пересборки).
/// </summary>
public static class AppAssets
{
    private static readonly Assembly Self = typeof(AppAssets).Assembly;
    private static readonly HashSet<string> Names = new(Self.GetManifestResourceNames(), StringComparer.OrdinalIgnoreCase);

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    private static string DiskPath(string path) => Path.Combine(AppContext.BaseDirectory, Normalize(path).Replace('/', Path.DirectorySeparatorChar));

    public static bool Exists(string path) => File.Exists(DiskPath(path)) || Names.Contains(Normalize(path));

    /// <summary>Поток ассета или null, если его нет.</summary>
    public static Stream? Open(string path)
    {
        string disk = DiskPath(path);
        if (File.Exists(disk)) return File.OpenRead(disk);
        return Self.GetManifestResourceStream(Normalize(path));
    }

    public static byte[]? ReadAll(string path)
    {
        using var s = Open(path);
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Сколько ассетов в «папке» (для самопроверки).</summary>
    public static int Count(string folder, string extension)
    {
        string prefix = Normalize(folder).TrimEnd('/') + "/";
        return Names.Count(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                && n.IndexOf('/', prefix.Length) < 0
                                && n.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
    }
}
