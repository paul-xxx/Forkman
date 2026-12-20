using System;
using Stream = System.IO.Stream;
using System.IO;
using Android.Media;
using Hoditman.Core.Library;

namespace Hoditman.Droid.Audio;

/// <summary>Параметры потока — то, что показывает строка формата под обложкой.</summary>
public sealed class TrackFormat
{
    public string CodecName { get; init; } = "";
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public int BitDepth { get; init; }
    public int BitRate { get; init; }
    public double Duration { get; init; }

    public bool IsHiRes => BitDepth > 16 || SampleRate > 48_000
                           || CodecName.Contains("dsd", StringComparison.OrdinalIgnoreCase);

    /// <summary>Строка как на экране Hoditman: «WAV 192 кГц / 24 бит», «MP3 320 кбит/с».</summary>
    public string Label
    {
        get
        {
            string codec = CodecName.ToUpperInvariant() switch
            {
                "FLAC" => "FLAC",
                "ALAC" => "ALAC",
                "MP3" => "MP3",
                "AAC" => "AAC",
                "PCM_S16LE" or "PCM_S24LE" or "PCM_F32LE" or "PCM_U8" or "PCM_S32LE" or "PCM" => "WAV",
                "PCM_S16BE" or "PCM_S24BE" or "PCM_F32BE" or "PCM_S32BE" => "AIFF",
                "DSD_LSBF" or "DSD_MSBF" or "DSD" => "DSD",
                "VORBIS" => "OGG",
                "OPUS" => "OPUS",
                "AAC_LC" => "AAC",
                var other => other
            };

            if (SampleRate > 0 && BitDepth > 0)
                return $"{codec} {FormatRate(SampleRate)} / {Tr.F(Resource.String.unit_bit, BitDepth)}";
            if (SampleRate > 0 && BitRate > 0)
                return $"{codec} {FormatRate(SampleRate)} / {Tr.F(Resource.String.unit_kbps, BitRate / 1000)}";
            if (BitRate > 0)
                return $"{codec} {Tr.F(Resource.String.unit_kbps, BitRate / 1000)}";
            return codec;
        }
    }

    private static string FormatRate(int sampleRate)
    {
        double khz = sampleRate / 1000.0;
        return khz >= 100 || Math.Abs(khz - Math.Round(khz)) < 0.05
            ? Tr.F(Resource.String.unit_khz, Math.Round(khz).ToString("0"))
            : Tr.F(Resource.String.unit_khz, khz.ToString("0.#"));
    }
}

public sealed record TrackTags(string Title, string Artist, string Album, int Number = 0, string AlbumArtist = "");

public sealed record ProbeResult(TrackFormat Format, TrackTags Tags, string? CoverPath);

/// <summary>
/// Разбор файла: параметры потока, теги и обложка. Замена ffmpeg-вызова Windows-плеера:
/// частоту/каналы/длительность даёт MediaExtractor, разрядность — свои читатели заголовков
/// (<see cref="StreamInfo"/>: FLAC STREAMINFO, WAV «fmt », AIFF COMM, DSF «fmt », первый кадр MP3),
/// теги и встроенную картинку — MediaMetadataRetriever.
/// </summary>
public static class AudioProbe
{
    public static string? LastError { get; private set; }

    public static ProbeResult Inspect(AudioSource source, string? coverCacheDir = null)
    {
        var format = ProbeFormat(source);
        var tags = ReadTags(source);
        string? cover = coverCacheDir is null ? null : ExtractCover(source, coverCacheDir);
        return new ProbeResult(format, tags, cover);
    }

    public static TrackFormat ProbeFormat(AudioSource source)
    {
        int sampleRate = 0, channels = 0, bitDepth = 0, bitRate = 0;
        double duration = 0;
        string codec = "";

        // 1) контейнер через MediaExtractor (работает и для content://)
        try
        {
            using var extractor = source.CreateExtractor();
            for (int i = 0; i < extractor.TrackCount; i++)
            {
                var f = extractor.GetTrackFormat(i)!;
                string? mime = f.GetString(MediaFormat.KeyMime);
                if (mime is null || !mime.StartsWith("audio/", StringComparison.Ordinal)) continue;
                if (f.ContainsKey(MediaFormat.KeySampleRate)) sampleRate = f.GetInteger(MediaFormat.KeySampleRate);
                if (f.ContainsKey(MediaFormat.KeyChannelCount)) channels = f.GetInteger(MediaFormat.KeyChannelCount);
                if (f.ContainsKey(MediaFormat.KeyDuration)) duration = f.GetLong(MediaFormat.KeyDuration) / 1_000_000.0;
                if (f.ContainsKey("bits-per-sample")) bitDepth = f.GetInteger("bits-per-sample");
                codec = CodecFromMime(mime);
                break;
            }
        }
        catch (Exception ex) { LastError = ex.Message; }

        // 2) точная разрядность и частота из заголовка файла
        if (source.FilePath is { } path)
        {
            try
            {
                var head = ReadHead(path, 16);
                codec = CodecFromHeader(head, path, codec);
            }
            catch (Exception) { }
            try
            {
                if (StreamInfo.TryRead(path, out int rate, out int depth, out int br))
                {
                    if (rate > 0) sampleRate = rate;
                    if (depth > 0) bitDepth = depth;
                    if (br > 0) bitRate = br;
                }
            }
            catch (Exception) { }
        }
        else
        {
            // content://: заголовок читаем через поток
            try
            {
                using var stream = source.OpenStream();
                var head = new byte[16];
                int got = 0;
                while (got < head.Length)
                {
                    int n = stream.Read(head, got, head.Length - got);
                    if (n <= 0) break;
                    got += n;
                }
                codec = CodecFromHeader(head, source.DisplayName, codec);
                stream.Position = 0;
                var full = ReadHeaderFromStream(stream, 16 * 1024);
                if (StreamInfo.TryReadHeader(full, out int sRate, out int depth, out int br))
                {
                    if (sRate > 0) sampleRate = sRate;
                    if (depth > 0) bitDepth = depth;
                    if (br > 0) bitRate = br;
                }
            }
            catch (Exception) { }
        }

        // 3) битрейт и длительность — из метаданных
        try
        {
            using var retriever = new MediaMetadataRetriever();
            SetSource(retriever, source);
            string? br = retriever.ExtractMetadata(MetadataKey.Bitrate);
            if (int.TryParse(br, out int brValue) && brValue > 0) bitRate = brValue;
            string? dur = retriever.ExtractMetadata(MetadataKey.Duration);
            if (double.TryParse(dur, out double durMs) && durMs > 0) duration = durMs / 1000.0;
        }
        catch (Exception) { }

        if (sampleRate <= 0) sampleRate = FallbackRate(codec);
        if (channels <= 0) channels = 2;
        if (codec.StartsWith("dsd", StringComparison.OrdinalIgnoreCase))
        {
            // DSD: 1-битный поток — «бит» в подписи не ставим, как и ffmpeg
            bitRate = sampleRate * channels;
            bitDepth = 0;
        }
        else if (IsLossy(codec))
        {
            bitDepth = 0;
        }

        return new TrackFormat
        {
            CodecName = codec,
            SampleRate = sampleRate,
            Channels = channels,
            BitDepth = bitDepth,
            BitRate = bitRate,
            Duration = duration
        };
    }

    private static int FallbackRate(string codec) => codec switch
    {
        "dsd_lsbf" or "dsd_msbf" => 2_822_400,
        _ => 44_100
    };

    private static bool IsLossy(string codec)
        => codec is "mp3" or "aac" or "vorbis" or "opus" or "amr";

    private static byte[] ReadHead(string path, int count)
    {
        using var fs = File.OpenRead(path);
        return ReadHeaderFromStream(fs, count);
    }

    private static byte[] ReadHeaderFromStream(Stream stream, int count)
    {
        var buffer = new byte[count];
        int got = 0;
        while (got < count)
        {
            int n = stream.Read(buffer, got, count - got);
            if (n <= 0) break;
            got += n;
        }
        if (got < buffer.Length) Array.Resize(ref buffer, got);
        return buffer;
    }

    /// <summary>Кодек по заголовку файла: так подпись совпадает с тем, что давал ffmpeg на Windows.</summary>
    private static string CodecFromHeader(byte[] head, string name, string fallback)
    {
        if (head.Length >= 4)
        {
            if (head[0] == 'f' && head[1] == 'L' && head[2] == 'a' && head[3] == 'C') return "flac";
            if (head[0] == 'O' && head[1] == 'g' && head[2] == 'g' && head[3] == 'S') return "vorbis";
            if (head[0] == 'D' && head[1] == 'S' && head[2] == 'D' && head[3] == ' ') return "dsd_lsbf";
            if (head[0] == 'F' && head[1] == 'R' && head[2] == 'M' && head[3] == '8') return "dsd_msbf";
        }
        if (head.Length >= 12 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F') return "pcm_s16le";
        if (head.Length >= 12 && head[0] == 'F' && head[1] == 'O' && head[2] == 'R' && head[3] == 'M') return "pcm_s16be";
        string extension = Path.GetExtension(name).ToLowerInvariant();
        return extension switch
        {
            ".mp3" => "mp3",
            ".m4a" or ".aac" or ".mp4" => "aac",
            ".ogg" => "vorbis",
            ".opus" => "opus",
            ".wma" => "wmav2",
            ".ape" => "ape",
            ".alac" => "alac",
            _ => fallback
        };
    }

    private static string CodecFromMime(string mime)
    {
        string m = mime.ToLowerInvariant();
        if (m.Contains("flac")) return "flac";
        if (m.Contains("mpeg")) return "mp3";
        if (m.Contains("alac")) return "alac";
        if (m.Contains("mp4a") || m.Contains("aac")) return "aac";
        if (m.Contains("vorbis")) return "vorbis";
        if (m.Contains("opus")) return "opus";
        if (m.Contains("raw")) return "pcm_s16le";
        if (m.Contains("amr")) return "amr";
        if (m.Contains("dsd")) return "dsd_lsbf";
        if (m.Contains("wma")) return "wmav2";
        return m.Replace("audio/", "");
    }

    private static void SetSource(MediaMetadataRetriever retriever, AudioSource source)
    {
        if (source.FilePath is not null) retriever.SetDataSource(source.FilePath);
        else retriever.SetDataSource(Boot.Ctx, source.Uri!);
    }

    public static TrackTags ReadTags(AudioSource source)
    {
        try
        {
            using var retriever = new MediaMetadataRetriever();
            SetSource(retriever, source);
            string title = retriever.ExtractMetadata(MetadataKey.Title) ?? "";
            string artist = retriever.ExtractMetadata(MetadataKey.Artist) ?? "";
            string album = retriever.ExtractMetadata(MetadataKey.Album) ?? "";
            if (artist.Length == 0) artist = retriever.ExtractMetadata(MetadataKey.Author) ?? "";
            int number = AlbumOrder.Number(retriever.ExtractMetadata(MetadataKey.CdTrackNumber), retriever.ExtractMetadata(MetadataKey.DiscNumber));
            return new TrackTags(title.Trim(), artist.Trim(), album.Trim(), number, (retriever.ExtractMetadata(MetadataKey.Albumartist) ?? "").Trim());
        }
        catch (Exception)
        {
            return new TrackTags("", "", "");
        }
    }

    /// <summary>Встроенная обложка → файл кэша. null — картинки нет.</summary>
    public static string? ExtractCover(AudioSource source, string cacheDir)
    {
        try
        {
            string stamp = Stamp(source);
            string target = Path.Combine(cacheDir, stamp + ".img");
            if (File.Exists(target) && new FileInfo(target).Length > 512) return target;

            byte[]? picture;
            using (var retriever = new MediaMetadataRetriever())
            {
                SetSource(retriever, source);
                picture = retriever.GetEmbeddedPicture();
            }
            if (picture is null || picture.Length < 512) return null;
            Directory.CreateDirectory(cacheDir);
            // целиком во временный файл: другой поток не должен увидеть половину картинки
            string temp = target + "." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temp, picture);
            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch (Exception ex)
        {
            Files.Log("cover: " + ex.Message);
            return null;
        }
    }

    private static string Stamp(AudioSource source)
    {
        long length = 0;
        try
        {
            if (source.FilePath is not null) length = new FileInfo(source.FilePath).Length;
        }
        catch (Exception) { }
        string key = (source.FilePath ?? source.Uri?.ToString() ?? "") + "|" + length;
        var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash);
    }
}
