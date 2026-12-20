using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Hoditman.PC;

/// <summary>Параметры потока и обложка: берём через ffmpeg (он же декодирует).</summary>
public sealed class TrackFormat
{
    public string CodecName { get; init; } = "";
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public int BitDepth { get; init; }
    public int BitRate { get; init; }
    /// <summary>Длительность из контейнера, с (0 — неизвестна).</summary>
    public double Duration { get; init; }
    public bool IsHiRes => BitDepth > 16 || SampleRate > 48_000 || CodecName.Contains("dsd", StringComparison.OrdinalIgnoreCase);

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
                "PCM_S16LE" or "PCM_S24LE" or "PCM_F32LE" or "PCM" => "WAV",
                "DSD_LSBF" or "DSD_MSBF" or "DSD" => "DSD",
                "VORBIS" => "OGG",
                "OPUS" => "OPUS",
                var other => other
            };

            if (SampleRate > 0 && BitDepth > 0)
                return $"{codec} {FormatRate(SampleRate)} / {Loc.F("unit_bit", BitDepth)}";
            if (SampleRate > 0 && BitRate > 0)
                return $"{codec} {FormatRate(SampleRate)} / {Loc.F("unit_kbps", BitRate / 1000)}";
            if (BitRate > 0)
                return $"{codec} {Loc.F("unit_kbps", BitRate / 1000)}";
            return codec;
        }
    }

    private static string FormatRate(int sampleRate)
    {
        double khz = sampleRate / 1000.0;
        return khz >= 100 || Math.Abs(khz - Math.Round(khz)) < 0.05
            ? Loc.F("unit_khz", Math.Round(khz).ToString("0", Loc.Culture))
            : Loc.F("unit_khz", khz.ToString("0.#", Loc.Culture));
    }
}

/// <param name="Number">Диск × 1000 + трек; 0 — номера в тегах нет, −1 — ещё не читали.</param>
public sealed record TrackTags(string Title, string Artist, string Album, int Number = 0);

public static class MediaProbe
{
    /// <summary>Теги (название/исполнитель/альбом).</summary>
    public static TrackTags ReadTags(string path) => Inspect(path).Tags;

    /// <summary>Параметры потока. Ошибки не критичны — вернём пустую структуру.</summary>
    public static TrackFormat Probe(string path) => Inspect(path).Format;

    // ─── один вызов ffmpeg на файл ─────────────────────────────────────────
    // ffprobe не нужен: «ffmpeg -i файл» печатает в stderr те же сведения — теги контейнера,
    // длительность и строку потока («Audio: flac, 96000 Hz, stereo, s32 (24 bit)»).
    // Формат и теги при открытии трека берутся из одного запуска (последний результат в кэше).
    private sealed record MediaInfo(TrackFormat Format, TrackTags Tags);

    private static readonly object CacheLock = new();
    private static (string Key, MediaInfo Info)? _last;

    private static MediaInfo Inspect(string path)
    {
        string key;
        try
        {
            var fi = new FileInfo(path);
            key = path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
        }
        catch (Exception) { key = path; }

        lock (CacheLock)
            if (_last is { } last && last.Key == key) return last.Info;

        var info = Run(path);
        lock (CacheLock) _last = (key, info);
        return info;
    }

    private static MediaInfo Run(string path)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = FFTools.Ffmpeg,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // теги в UTF-8; без этого .NET читал вывод в кодировке консоли (Windows-1251)
                // и русские названия превращались в «РўРµСЃС‚…»
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in new[] { "-hide_banner", "-nostdin", "-i", path })
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null) return Empty;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            string output = proc.StandardError.ReadToEnd();
            proc.WaitForExit(10_000);
            _ = stdout.Result;
            return Parse(output);
        }
        catch (Exception)
        {
            return Empty;
        }
    }

    private static MediaInfo Empty => new(new TrackFormat(), new TrackTags("", "", ""));

    /// <summary>Разбор вывода «ffmpeg -i» (public — для самопроверки).</summary>
    internal static (TrackFormat Format, TrackTags Tags) ParseForTest(string output)
    {
        var info = Parse(output);
        return (info.Format, info.Tags);
    }

    private static MediaInfo Parse(string output)
    {
        string title = "", artist = "", albumArtist = "", album = "", track = "", disc = "";
        string streamTitle = "", streamArtist = "", streamAlbum = "";
        string codec = "";
        int rate = 0, channels = 0, bitDepth = 0, bitRate = 0;
        double duration = 0;
        bool inInput = false, inFormatMeta = false, inAudioMeta = false, audioFound = false;

        foreach (var raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("Input #", StringComparison.Ordinal))
            {
                if (inInput) break;                       // только первый вход
                inInput = true;
                continue;
            }
            if (!inInput) continue;

            string trimmed = line.TrimStart();
            int indent = line.Length - trimmed.Length;

            if (indent == 2 && trimmed.StartsWith("Metadata:", StringComparison.Ordinal))
            {
                inFormatMeta = true; inAudioMeta = false;
                continue;
            }
            if (indent == 2 && trimmed.StartsWith("Duration:", StringComparison.Ordinal))
            {
                inFormatMeta = false;
                duration = ParseDuration(trimmed);
                continue;
            }
            if (indent == 2 && trimmed.StartsWith("Stream #", StringComparison.Ordinal))
            {
                inFormatMeta = false;
                inAudioMeta = false;
                int audio = trimmed.IndexOf(": Audio: ", StringComparison.Ordinal);
                if (audio < 0 || audioFound) continue;
                audioFound = true;
                inAudioMeta = true;
                ParseAudioStream(trimmed[(audio + 9)..], out codec, out rate, out channels, out bitDepth, out bitRate);
                continue;
            }
            if (indent <= 2) { inFormatMeta = false; inAudioMeta = false; continue; }

            if (!inFormatMeta && !(inAudioMeta && indent >= 6)) continue;
            int colon = trimmed.IndexOf(':');
            if (colon <= 0) continue;
            string key = trimmed[..colon].Trim().ToLowerInvariant();
            string value = FixLegacyCyrillic(trimmed[(colon + 1)..].Trim());
            if (key.Length == 0) continue;                 // продолжение многострочного значения
            if (key == "track" && track.Length == 0) track = value;
            if (key == "disc" && disc.Length == 0) disc = value;
            if (inFormatMeta)
            {
                switch (key)
                {
                    case "title": if (title.Length == 0) title = value; break;
                    case "artist": if (artist.Length == 0) artist = value; break;
                    case "album_artist": if (albumArtist.Length == 0) albumArtist = value; break;
                    case "album": if (album.Length == 0) album = value; break;
                }
            }
            else
            {
                // Ogg / Opus держат теги на уровне потока
                switch (key)
                {
                    case "title": if (streamTitle.Length == 0) streamTitle = value; break;
                    case "artist": if (streamArtist.Length == 0) streamArtist = value; break;
                    case "album": if (streamAlbum.Length == 0) streamAlbum = value; break;
                }
            }
        }

        if (artist.Length == 0) artist = albumArtist;
        if (title.Length == 0) title = streamTitle;
        if (artist.Length == 0) artist = streamArtist;
        if (album.Length == 0) album = streamAlbum;

        var format = new TrackFormat
        {
            CodecName = codec,
            SampleRate = rate,
            Channels = channels,
            BitDepth = bitDepth,
            BitRate = bitRate,
            Duration = duration
        };
        return new MediaInfo(format, new TrackTags(title, artist, album, Hoditman.Core.Library.AlbumOrder.Number(track, disc)));
    }

    /// <summary>«Duration: 00:03:14.25, start: 0.000000, bitrate: 331 kb/s».</summary>
    private static double ParseDuration(string line)
    {
        int start = "Duration:".Length;
        int comma = line.IndexOf(',', start);
        string value = (comma < 0 ? line[start..] : line[start..comma]).Trim();
        var parts = value.Split(':');
        if (parts.Length != 3) return 0;
        return int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)
               && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)
               && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec)
            ? h * 3600 + m * 60 + sec
            : 0;
    }

    /// <summary>
    /// «flac, 96000 Hz, stereo, s32 (24 bit)», «mp3 (mp3float), 44100 Hz, stereo, fltp, 320 kb/s»,
    /// «pcm_s16le ([1][0][0][0] / 0x0001), 44100 Hz, stereo, s16, 1411 kb/s».
    /// </summary>
    private static void ParseAudioStream(string text, out string codec, out int rate, out int channels, out int bitDepth, out int bitRate)
    {
        rate = 0; channels = 0; bitDepth = 0; bitRate = 0;
        // запятые внутри скобок не разделяют поля
        var fields = new List<string>();
        int depth = 0, from = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(' || c == '[') depth++;
            else if ((c == ')' || c == ']') && depth > 0) depth--;
            else if (c == ',' && depth == 0) { fields.Add(text[from..i].Trim()); from = i + 1; }
        }
        fields.Add(text[from..].Trim());

        string first = fields[0];
        int space = first.IndexOf(' ');
        codec = space < 0 ? first : first[..space];
        bool lossless = codec.StartsWith("pcm_", StringComparison.Ordinal) || codec is "flac" or "alac" or "ape" or "wavpack" or "tta" or "mlp" or "truehd";

        foreach (var f in fields.Skip(1))
        {
            if (f.EndsWith(" Hz", StringComparison.Ordinal))
                int.TryParse(f[..^3], NumberStyles.Integer, CultureInfo.InvariantCulture, out rate);
            else if (f.EndsWith(" kb/s", StringComparison.Ordinal) || f.Contains(" kb/s ", StringComparison.Ordinal))
            {
                string n = f[..f.IndexOf(" kb/s", StringComparison.Ordinal)];
                if (int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out int kb)) bitRate = kb * 1000;
            }
            else if (f == "mono") channels = 1;
            else if (f == "stereo") channels = 2;
            else if (f.EndsWith(" channels", StringComparison.Ordinal))
                int.TryParse(f[..^9], NumberStyles.Integer, CultureInfo.InvariantCulture, out channels);
            else if (char.IsDigit(f[0]) && f.Contains('.') && channels == 0)
            {
                // «5.1(side)», «7.1» → 6, 8
                var lr = f.Split('(')[0].Split('.');
                if (lr.Length == 2 && int.TryParse(lr[0], out int a) && int.TryParse(lr[1], out int b)) channels = a + b;
            }
            else if (bitDepth == 0)
            {
                // формат отсчётов: «s16», «s32p», «s32 (24 bit)», «flt», «dbl»
                int bits = f.IndexOf(" bit)", StringComparison.Ordinal);
                int open = f.IndexOf('(');
                if (bits > 0 && open >= 0 && int.TryParse(f[(open + 1)..bits], out int real)) { bitDepth = real; continue; }
                string fmt = f.TrimEnd('p');
                if (fmt is "s16") bitDepth = 16;
                else if (fmt is "s24") bitDepth = 24;
                else if (fmt is "s32") bitDepth = lossless ? 32 : 0;
                else if (fmt is "u8") bitDepth = 8;
                else if (fmt is "flt") bitDepth = codec.StartsWith("pcm_", StringComparison.Ordinal) ? 32 : 0;
                else if (fmt is "dbl") bitDepth = codec.StartsWith("pcm_", StringComparison.Ordinal) ? 64 : 0;
            }
        }
        // у сжатия с потерями «бит» не бывает — только кбит/с (как отдавал ffprobe)
        if (!lossless && !codec.StartsWith("dsd", StringComparison.Ordinal)) bitDepth = 0;
        // у lossless ffprobe не давал битрейт потока (FLAC/ALAC) — на экране «бит», не «кбит/с»
        if (codec is "flac" or "alac" or "ape" or "wavpack") bitRate = 0;
    }

    /// <summary>
    /// Старые русские MP3: ID3v1/ID3v2 с кодировкой «ISO-8859-1», а байты на самом деле Windows-1251.
    /// ffmpeg честно отдаёт их как латиницу («Ïðèâåò»). Если строка целиком из символов
    /// U+0000…U+00FF и в ней есть буквы верхней половины (À…ÿ) — перечитываем её как 1251.
    /// </summary>
    public static string FixLegacyCyrillic(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        int upper = 0, letters = 0;
        foreach (char c in value)
        {
            if (c > 0xFF) return value;            // уже настоящий Юникод — не трогаем
            if (c >= 0xC0) { upper++; letters++; }
            else if (char.IsLetter(c)) letters++;
        }
        // в русском тексте почти все буквы — из верхней половины; в «Björk Guðmundsdóttir»,
        // «Motörhead», «Café» таких букв мало — их не трогаем
        if (upper < 3 || upper < letters * 0.6) return value;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            byte[] raw = Encoding.Latin1.GetBytes(value);
            return Encoding.GetEncoding(1251).GetString(raw);
        }
        catch (Exception)
        {
            return value;
        }
    }

    /// <summary>Достаёт встроенную обложку в файл кэша. null — обложки нет.</summary>
    public static string? ExtractCover(string audioPath, string cacheDir)
    {
        try
        {
            Directory.CreateDirectory(cacheDir);
            string stamp = BitConverter.ToString(System.Security.Cryptography.SHA1.HashData(
                System.Text.Encoding.UTF8.GetBytes(audioPath + new FileInfo(audioPath).Length))).Replace("-", "");
            string target = Path.Combine(cacheDir, stamp + ".jpg");
            if (File.Exists(target)) return target;

            var psi = new ProcessStartInfo
            {
                FileName = FFTools.Ffmpeg,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", audioPath, "-map", "0:v:0", "-frames:v", "1", "-q:v", "3", target })
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null) return null;
            proc.StandardError.ReadToEnd();
            proc.WaitForExit(15_000);
            return proc.ExitCode == 0 && File.Exists(target) && new FileInfo(target).Length > 512 ? target : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
