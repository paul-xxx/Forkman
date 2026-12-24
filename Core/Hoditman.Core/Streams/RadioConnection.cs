using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Hoditman.Core.Streams;

/// <summary>
/// Открытая ссылка: плейлисты пройдены до самого звука. Дальше либо байты звука (<see cref="Body"/>),
/// либо адрес HLS или RTSP: на ПК его откроет ffmpeg, на телефоне — <see cref="Packets"/>.
/// </summary>
public sealed class RadioConnection : IDisposable
{
    public enum Form { Audio, Hls, Rtsp }

    public Form Kind { get; private init; }
    public string Url { get; private init; } = "";
    public Stream? Body => _reply?.Body;
    /// <summary>Файл известной длины, а не эфир: доиграет и кончится.</summary>
    public bool Finite => _reply?.Finite ?? false;
    public string Name { get; private init; } = "";
    public string Codec { get; private init; } = "";
    public int Kbps { get; private init; }

    private HttpReply? _reply;
    private string _list = "";

    public static RadioConnection Open(string url, Action<string> title, CancellationToken stop) => Open(url, title, stop, 0);

    private static RadioConnection Open(string url, Action<string> title, CancellationToken stop, int depth)
    {
        if (depth > 4) throw new IOException("плейлисты ссылаются друг на друга");
        var address = new Uri(url);
        if (address.Scheme.Equals("rtsp", StringComparison.OrdinalIgnoreCase)) return new RadioConnection { Kind = Form.Rtsp, Url = url };
        if (!RadioLink.Is(url)) throw new IOException("это не ссылка на поток");
        var reply = HttpReply.Get(address, stop, title);
        try
        {
            string mime = reply["Content-Type"].Split(';')[0].Trim().ToLowerInvariant(), end = Path.GetExtension(reply.Url.AbsolutePath).ToLowerInvariant();
            string start = System.Text.Encoding.Latin1.GetString(reply.Body.Peek(16)).TrimStart('\u00EF', '\u00BB', '\u00BF', ' ', '\r', '\n');
            bool list = start.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase) || start.StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase)
                || mime.Contains("mpegurl") || mime.Contains("scpls") || mime.Contains("xspf")
                || (end is ".m3u" or ".m3u8" or ".pls" or ".xspf" && !mime.StartsWith("audio/mpeg") && !mime.StartsWith("audio/aac"));
            if (!list)
            {
                if (mime is "text/html" or "application/xhtml+xml") throw new IOException("по ссылке страница сайта, а не поток");
                int.TryParse(reply["icy-br"].Split(',')[0], out int kbps);
                return new RadioConnection { _reply = reply, Url = reply.Url.AbsoluteUri, Name = NameOf(reply["icy-name"]), Codec = CodecOf(mime), Kbps = kbps, Kind = Form.Audio };
            }
            string text = reply.Text();
            var from = reply.Url;
            reply.Dispose();
            if (text.Contains("#EXT-X-", StringComparison.Ordinal))
                return new RadioConnection { Kind = Form.Hls, Url = from.AbsoluteUri, _list = text, Codec = "AAC" };
            Exception? last = null;
            foreach (string entry in RadioLink.Playlist(text, from).Take(5))
            {
                try { return Open(entry, title, stop, depth + 1); }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException && !stop.IsCancellationRequested) { last = ex; }
            }
            throw last ?? new IOException("в плейлисте нет ссылок");
        }
        catch { reply.Dispose(); throw; }
    }

    /// <summary>Заглушки вместо имени, которые серверы ставят по умолчанию.</summary>
    private static string NameOf(string name)
        => name.Trim() is var n && (n.Length < 2 || n.Equals("no name", StringComparison.OrdinalIgnoreCase) || n.StartsWith("This is my server", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Unspecified", StringComparison.OrdinalIgnoreCase)) ? "" : n;

    private static string CodecOf(string mime) => mime switch
    {
        "audio/mpeg" or "audio/mp3" => "MP3",
        "audio/aac" or "audio/aacp" or "audio/x-aac" => "AAC",
        "application/ogg" or "audio/ogg" or "audio/vorbis" => "OGG",
        "audio/opus" => "OPUS",
        "audio/flac" or "audio/x-flac" => "FLAC",
        _ => ""
    };

    /// <summary>Сжатые пакеты для системного декодера телефона.</summary>
    public IPacketSource Packets(Action<string> title, CancellationToken stop) => Kind switch
    {
        Form.Rtsp => RtspSource.Open(new Uri(Url), stop),
        Form.Hls => PacketSource.Detect(new HlsStream(new Uri(Url), _list, stop), title),
        _ => PacketSource.Detect(_reply!.Body, title)
    };

    public void Dispose() => _reply?.Dispose();
}

/// <summary>Выбор качества в HLS — для проверок.</summary>
public static class HlsProbe
{
    public static string? Best(string text, Uri from) => HlsStream.Variant(text, from)?.AbsoluteUri;
}

/// <summary>HLS: сервер отдаёт эфир кусками по несколько секунд, здесь они склеиваются обратно.</summary>
internal sealed class HlsStream : ReadOnlyStream
{
    private readonly CancellationToken _stop;
    private readonly Queue<Uri> _next = new();
    private Uri _url;
    private string? _text;
    private long _seen = -1;
    private double _target = 6;
    private bool _ended, _started;
    private HttpReply? _part;

    public HlsStream(Uri url, string text, CancellationToken stop)
    {
        (_url, _text, _stop) = (url, text, stop);
        if (Variant(text, url) is { } best) (_url, _text) = (best, null);
    }

    /// <summary>Из нескольких качеств — лучшее без видео, а если видео везде — самое лёгкое.</summary>
    internal static Uri? Variant(string text, Uri from)
    {
        (Uri Url, long Rate, bool Video)? best = null;
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (!line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)) continue;
            int j = i + 1;
            while (j < lines.Length && (lines[j].Trim().Length == 0 || lines[j].TrimStart().StartsWith('#'))) j++;
            if (j >= lines.Length || !Uri.TryCreate(from, lines[j].Trim(), out var url)) continue;
            var rate = System.Text.RegularExpressions.Regex.Match(line, @"[:,]BANDWIDTH=(\d+)");
            long bits = rate.Success ? long.Parse(rate.Groups[1].Value) : 0;
            bool video = line.Contains("RESOLUTION=", StringComparison.Ordinal) || line.Contains("avc1", StringComparison.Ordinal) || line.Contains("hvc1", StringComparison.Ordinal);
            if (best is not { } b || (b.Video && !video) || (b.Video == video && (video ? bits < b.Rate : bits > b.Rate))) best = (url, bits, video);
        }
        return best?.Url;
    }

    private void Refresh()
    {
        string text = _text ?? Load();
        _text = null;
        long number = 0;
        var parts = new List<(long Number, Uri Url)>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal)) long.TryParse(line[22..], out number);
            else if (line.StartsWith("#EXT-X-TARGETDURATION:", StringComparison.Ordinal) && double.TryParse(line[22..], System.Globalization.CultureInfo.InvariantCulture, out double t)) _target = Math.Clamp(t, 1, 30);
            else if (line.StartsWith("#EXT-X-ENDLIST", StringComparison.Ordinal)) _ended = true;
            else if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal) && !line.Contains("METHOD=NONE", StringComparison.Ordinal)) throw new NotSupportedException("поток зашифрован");
            else if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal)) throw new NotSupportedException("HLS в формате fMP4 пока не поддерживается");
            else if (line.Length > 0 && line[0] != '#' && Uri.TryCreate(_url, line, out var url) && RadioLink.Is(url.AbsoluteUri)) parts.Add((number + parts.Count, url));
        }
        // эфир начинаем с трёх последних кусков: этого хватает на запас, и отставание небольшое
        if (!_started && !_ended && parts.Count > 3) parts.RemoveRange(0, parts.Count - 3);
        _started = true;
        if (parts.Count > 0 && parts[^1].Number < _seen) _seen = -1;      // сервер перезапустили, счёт пошёл заново
        foreach (var (n, url) in parts)
            if (n > _seen) { _next.Enqueue(url); _seen = n; }
    }

    private string Load()
    {
        using var reply = HttpReply.Get(_url, _stop);
        _url = reply.Url;
        return reply.Text();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        for (int idle = 0; ;)
        {
            _stop.ThrowIfCancellationRequested();
            if (_part is not null)
            {
                int n = _part.Body.Read(buffer, offset, count);
                if (n > 0) return n;
                _part.Dispose();
                _part = null;
            }
            if (_next.TryDequeue(out var url))
            {
                _part = HttpReply.Get(url, _stop);
                SkipTag(_part.Body);
                idle = 0;
                continue;
            }
            if (_ended) return 0;
            int before = _next.Count;
            if (_started) _stop.WaitHandle.WaitOne((int)(_target * 500));
            Refresh();
            if (_next.Count == before && ++idle > 12) throw new IOException("эфир остановился");
        }
    }

    /// <summary>Каждый кусок с голым AAC начинается с метки ID3: в звуке ей не место.</summary>
    internal static void SkipTag(PeekStream body)
    {
        var head = body.Peek(10);
        if (head.Length < 10 || head[0] != 'I' || head[1] != 'D' || head[2] != '3') return;
        int size = 10 + ((head[6] & 127) << 21 | (head[7] & 127) << 14 | (head[8] & 127) << 7 | (head[9] & 127));
        var skip = new byte[4096];
        while (size > 0)
        {
            int n = body.Read(skip, 0, Math.Min(size, skip.Length));
            if (n <= 0) return;
            size -= n;
        }
    }

    protected override void Dispose(bool disposing) { if (disposing) _part?.Dispose(); base.Dispose(disposing); }
}
