using System;
using Stream = System.IO.Stream;
using System.IO;
using Android.Content;
using Android.Media;

namespace Hoditman.Droid.Audio;

/// <summary>
/// Откуда читать трек: обычный путь к файлу или content:// из SAF/MediaStore.
/// Всё остальное (декодер, MediaExtractor) работает через этот объект.
/// </summary>
public sealed class AudioSource
{
    public string? FilePath { get; }
    public Android.Net.Uri? Uri { get; }
    /// <summary>Для строки формата и выбора кассеты — имя файла.</summary>
    public string DisplayName { get; }
    /// <summary>Ссылка на поток из сети, а не файл.</summary>
    public string? StreamUrl { get; private init; }
    public static AudioSource FromStream(string url) => new(null, Android.Net.Uri.Parse(url)) { StreamUrl = url };

    private AudioSource(string? path, Android.Net.Uri? uri)
    {
        FilePath = path;
        Uri = uri;
        DisplayName = path is not null ? Path.GetFileName(path) : (uri?.LastPathSegment ?? "track");
    }

    public static AudioSource FromFile(string path) => new(path, Android.Net.Uri.FromFile(new Java.IO.File(path)));

    public static AudioSource FromUri(Android.Net.Uri uri) => new(uri.Scheme == "file" ? uri.Path : null, uri);

    /// <summary>Тип по мнению системы: у content:// в адресе нет расширения.</summary>
    public string Mime
    {
        get
        {
            if (FilePath is not null) return "";
            try { return Boot.Ctx.ContentResolver!.GetType(Uri!) ?? ""; }
            catch (Exception) { return ""; }
        }
    }

    public Stream OpenStream()
    {
        if (FilePath is not null) return File.OpenRead(FilePath);
        var stream = Boot.Ctx.ContentResolver!.OpenInputStream(Uri!);
        if (stream is null) throw new IOException("не удалось открыть " + Uri);
        return stream;
    }

    public MediaExtractor CreateExtractor()
    {
        var extractor = new MediaExtractor();
        if (FilePath is not null) extractor.SetDataSource(FilePath);
        else extractor.SetDataSource(Boot.Ctx, Uri!, null);
        return extractor;
    }

    public override string ToString() => FilePath ?? Uri?.ToString() ?? "";
}
