using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Hoditman.Core.Streams;

/// <summary>Звуковая дорожка из описания RTSP (SDP).</summary>
internal sealed record SdpAudio(string Control, int Type, string Codec, int Rate, int Channels, byte[] Config, int SizeBits, int IndexBits)
{
    public static SdpAudio? Parse(string sdp)
    {
        bool audio = false;
        int type = -1;
        string control = "", map = "", format = "";
        foreach (string raw in sdp.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("m=", StringComparison.Ordinal))
            {
                if (audio) break;
                audio = line.StartsWith("m=audio", StringComparison.Ordinal);
                var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (audio && (words.Length < 4 || !int.TryParse(words[3], out type))) return null;
            }
            else if (!audio) continue;
            else if (line.StartsWith("a=control:", StringComparison.Ordinal)) control = line[10..].Trim();
            else if (line.StartsWith($"a=rtpmap:{type} ", StringComparison.Ordinal)) map = line[(line.IndexOf(' ') + 1)..];
            else if (line.StartsWith($"a=fmtp:{type} ", StringComparison.Ordinal)) format = line[(line.IndexOf(' ') + 1)..];
        }
        if (!audio) return null;
        if (map.Length == 0) map = type switch { 0 => "PCMU/8000", 8 => "PCMA/8000", 14 => "MPA/90000", _ => "" };
        var parts = map.Split('/');
        int rate = parts.Length > 1 && int.TryParse(parts[1], out int r) ? r : 0, channels = parts.Length > 2 && int.TryParse(parts[2], out int c) ? c : 1;
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pair in format.Split(';'))
            if (pair.IndexOf('=') is > 0 and var at) options[pair[..at].Trim()] = pair[(at + 1)..].Trim();
        int Number(string key, int none) => options.TryGetValue(key, out var v) && int.TryParse(v, out int n) ? n : none;
        byte[] config;
        try { config = Convert.FromHexString(options.GetValueOrDefault("config", "")); }
        catch (FormatException) { config = Array.Empty<byte>(); }
        return new SdpAudio(control, type, parts[0].ToUpperInvariant(), rate, channels, config, Number("sizelength", 13), Number("indexlength", 3));
    }
}

/// <summary>RTSP: разговор с сервером, а звук идёт по тому же соединению пакетами RTP.</summary>
internal sealed class RtspSource : IPacketSource
{
    private readonly PeekStream _wire;
    private readonly Uri _url;
    private readonly SdpAudio _track;
    private readonly Queue<byte[]> _ready = new();
    private readonly MemoryStream _split = new();
    private readonly byte[] _four = new byte[4];
    private string _session = "";
    private int _count;
    private long _kept = Environment.TickCount64;

    public PacketFormat? Format { get; }

    public static IPacketSource Open(Uri url, CancellationToken stop)
    {
        var wire = new PeekStream(Wire.Connect(url, url.Port > 0 ? url.Port : 554, false, stop));
        try
        {
            var source = new RtspSource(wire, url);
            // MP3 внутри RTP — обычный поток кадров: дальше его режет тот же код, что и радио
            return source._track.Codec == "MPA" ? new FramePackets(new PeekStream(new Mpa(source))) : source;
        }
        catch { wire.Dispose(); throw; }
    }

    private RtspSource(PeekStream wire, Uri url)
    {
        _wire = wire;
        _url = new UriBuilder(url) { UserName = "", Password = "", Port = url.Port > 0 ? url.Port : 554 }.Uri;
        Ask("OPTIONS", _url.AbsoluteUri, "", url);
        var (about, sdp) = Ask("DESCRIBE", _url.AbsoluteUri, "Accept: application/sdp\r\n", url);
        _track = SdpAudio.Parse(sdp) ?? throw new IOException("в потоке нет звука");
        Format = _track.Codec switch
        {
            "MPA" => null,
            "MPEG4-GENERIC" when _track.Config.Length >= 2 => new PacketFormat("audio/mp4a-latm", "AAC", _track.Rate, _track.Channels, new[] { _track.Config }),
            "OPUS" => new PacketFormat("audio/opus", "OPUS", 48_000, 2, new[]
                { new byte[] { (byte)'O', (byte)'p', (byte)'u', (byte)'s', (byte)'H', (byte)'e', (byte)'a', (byte)'d', 1, 2, 0, 0, 0x80, 0xBB, 0, 0, 0, 0, 0 }, new byte[8], BitConverter.GetBytes(80_000_000L) }),
            "PCMU" => new PacketFormat("audio/g711-mlaw", "G.711", _track.Rate, _track.Channels, Array.Empty<byte[]>()),
            "PCMA" => new PacketFormat("audio/g711-alaw", "G.711", _track.Rate, _track.Channels, Array.Empty<byte[]>()),
            _ => throw new NotSupportedException("кодек RTSP не поддерживается: " + _track.Codec)
        };
        string root = about.GetValueOrDefault("Content-Base", _url.AbsoluteUri);
        string control = _track.Control.Length == 0 || _track.Control == "*" ? root
            : _track.Control.Contains("://") ? _track.Control : root.TrimEnd('/') + "/" + _track.Control;
        var (setup, _) = Ask("SETUP", control, "Transport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n", url);
        _session = setup.GetValueOrDefault("Session", "").Split(';')[0].Trim();
        Ask("PLAY", root, "Range: npt=0.000-\r\n", url);
    }

    private void Send(string method, string target, string extra, Uri? login)
        => _wire.Send(Encoding.ASCII.GetBytes($"{method} {target} RTSP/1.0\r\nCSeq: {++_count}\r\nUser-Agent: HODITMAN\r\n"
            + (_session.Length > 0 ? $"Session: {_session}\r\n" : "") + extra + (login is null ? "" : Wire.Basic(login)) + "\r\n"));

    private (Dictionary<string, string> Headers, string Body) Ask(string method, string target, string extra, Uri login)
    {
        Send(method, target, extra, login);
        while (true)
        {
            var ahead = _wire.Peek(1);
            if (ahead.Length == 0) throw new IOException("сервер закрыл соединение");
            if (ahead[0] == '$') { Frame(); continue; }
            var (code, headers, body) = Reply();
            if (code == 200) return (headers, body);
            throw new IOException($"RTSP {code}" + (code == 401 ? ": нужен пароль" : ""));
        }
    }

    private (int Code, Dictionary<string, string> Headers, string Body) Reply()
    {
        var status = (_wire.Line() ?? "").Split(' ', 3);
        if (status.Length < 2 || !status[0].StartsWith("RTSP/", StringComparison.Ordinal) || !int.TryParse(status[1], out int code)) throw new IOException("сервер ответил не по RTSP");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (_wire.Line() is { Length: > 0 } line)
            if (line.IndexOf(':') is > 0 and var colon && headers.Count < 200) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        string body = "";
        if (headers.TryGetValue("Content-Length", out var size) && int.TryParse(size, out int length) && length is > 0 and < 1 << 20)
        {
            var bytes = new byte[length];
            if (!_wire.Fill(bytes, length)) throw new IOException("ответ оборвался");
            body = Encoding.UTF8.GetString(bytes);
        }
        return (code, headers, body);
    }

    /// <summary>Один пакет RTP из соединения; пустой — это была служебная посылка.</summary>
    private (byte[] Data, int At, int End, bool Last)? Frame()
    {
        if (!_wire.Fill(_four, 4)) return null;
        int size = _four[2] << 8 | _four[3];
        var data = new byte[size];
        if (!_wire.Fill(data, size)) return null;
        if (_four[1] != 0 || size < 12) return (data, 0, 0, false);
        int at = 12 + (data[0] & 15) * 4, end = size;
        if ((data[0] & 0x10) != 0 && at + 4 <= size) at += 4 + (data[at + 2] << 8 | data[at + 3]) * 4;
        if ((data[0] & 0x20) != 0) end -= data[size - 1];
        return at >= end || (data[1] & 127) != _track.Type ? (data, 0, 0, false) : (data, at, end, (data[1] & 128) != 0);
    }

    private ArraySegment<byte>? Payload(out bool last)
    {
        last = false;
        while (true)
        {
            if (Environment.TickCount64 - _kept > 25_000)          // молчаливого слушателя сервер отключит
            {
                _kept = Environment.TickCount64;
                Send("OPTIONS", _url.AbsoluteUri, "", null);
            }
            var ahead = _wire.Peek(1);
            if (ahead.Length == 0) return null;
            if (ahead[0] != '$') { Reply(); continue; }
            if (Frame() is not { } f) return null;
            last = f.Last;
            if (f.End > f.At) return new ArraySegment<byte>(f.Data, f.At, f.End - f.At);
        }
    }

    public ArraySegment<byte>? Next()
    {
        while (true)
        {
            if (_ready.TryDequeue(out var unit)) return unit;
            if (Payload(out bool last) is not { } data) return null;
            if (_track.Codec != "MPEG4-GENERIC") return data;
            Units(data, last, _track.SizeBits, _track.IndexBits, _split, _ready);
        }
    }

    /// <summary>AAC в RTP: сначала список размеров, потом сами кадры; большой кадр разрезан на несколько пакетов.</summary>
    internal static void Units(ArraySegment<byte> data, bool last, int sizeBits, int indexBits, MemoryStream split, Queue<byte[]> ready)
    {
        var b = data.AsSpan();
        if (b.Length < 2 || sizeBits + indexBits <= 0) return;
        int bits = b[0] << 8 | b[1], each = sizeBits + indexBits, count = bits / each, at = 2 + (bits + 7) / 8;
        for (int i = 0; i < count && at < b.Length; i++)
        {
            int size = 0;
            for (int k = 0; k < sizeBits; k++)
            {
                int bit = 16 + i * each + k;
                if (bit / 8 >= b.Length) return;
                size = size << 1 | (b[bit / 8] >> (7 - bit % 8)) & 1;
            }
            int have = Math.Min(size, b.Length - at);
            if (count == 1 && (size > have || split.Length > 0))
            {
                split.Write(b.Slice(at, have));
                if (!last && split.Length < size) return;
                if (split.Length == size) ready.Enqueue(split.ToArray());
                split.SetLength(0);
                return;
            }
            if (have == size && size > 0) ready.Enqueue(b.Slice(at, size).ToArray());
            at += size;
        }
    }

    public void Dispose() => _wire.Dispose();

    private sealed class Mpa : ReadOnlyStream
    {
        private readonly RtspSource _source;
        private ArraySegment<byte> _now = ArraySegment<byte>.Empty;
        public Mpa(RtspSource source) => _source = source;

        public override int Read(byte[] buffer, int offset, int count)
        {
            while (_now.Count == 0)
            {
                if (_source.Payload(out _) is not { } data) return 0;
                if (data.Count > 4) _now = data[4..];               // четыре байта — место куска внутри кадра
            }
            int n = Math.Min(count, _now.Count);
            _now[..n].CopyTo(buffer, offset);
            _now = _now[n..];
            return n;
        }

        protected override void Dispose(bool disposing) { if (disposing) _source.Dispose(); base.Dispose(disposing); }
    }
}
