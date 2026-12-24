using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Hoditman.Core.Streams;

/// <summary>Что в пакетах: тип для MediaCodec, частота, каналы и служебные блоки кодека.</summary>
public sealed record PacketFormat(string Mime, string Codec, int Rate, int Channels, byte[][] Setup, int Kbps = 0);

/// <summary>Сжатый звук по одному пакету.</summary>
public interface IPacketSource : IDisposable
{
    /// <summary>Формат последнего пакета. Сменился объект — кодек нужно открыть заново.</summary>
    PacketFormat? Format { get; }
    /// <summary>Следующий пакет; null — поток кончился. Массив действителен до следующего вызова.</summary>
    ArraySegment<byte>? Next();
}

public static class PacketSource
{
    /// <summary>Узнать формат по самим данным: тип в ответе сервера часто врёт.</summary>
    public static IPacketSource Detect(Stream stream, Action<string> title)
    {
        var body = stream as PeekStream ?? new PeekStream(stream);
        HlsStream.SkipTag(body);
        var head = body.Peek(189);
        if (head.Length < 4) throw new IOException("поток пуст");
        if (head[..4].SequenceEqual("OggS"u8)) return new OggPackets(body, title);
        if (head[0] == 0x47 && head.Length >= 189 && head[188] == 0x47) return new FramePackets(new PeekStream(new TsBody(body)));
        return new FramePackets(body);
    }
}

/// <summary>MP3 (все слои MPEG) и AAC с заголовками ADTS: звук нарезан на кадры, у каждого своя метка.</summary>
internal sealed class FramePackets : IPacketSource
{
    private readonly PeekStream _in;
    private byte[] _frame = new byte[8192];
    private bool _locked;
    private int _key;

    public FramePackets(PeekStream stream) => _in = stream;
    public PacketFormat? Format { get; private set; }

    public readonly record struct Head(int Size, int Skip, int Key, int Rate, int Channels, int Kbps, bool Aac, byte B2, byte B3);

    private static readonly int[] L1 = { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 };
    private static readonly int[] L2 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 };
    private static readonly int[] L3 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
    private static readonly int[] M1 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 };
    private static readonly int[] M2 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };
    private static readonly int[] Aac = { 96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350 };

    public static Head? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < 7 || b[0] != 0xFF || (b[1] & 0xE0) != 0xE0) return null;
        int layer = (b[1] >> 1) & 3;
        if (layer == 0)
        {
            if ((b[1] & 0xF0) != 0xF0) return null;
            int index = (b[2] >> 2) & 15, size = (b[3] & 3) << 11 | b[4] << 3 | b[5] >> 5, skip = (b[1] & 1) == 1 ? 7 : 9;
            if (index >= Aac.Length || size <= skip) return null;
            int channels = (b[2] & 1) << 2 | b[3] >> 6;
            return new Head(size, skip, 1 << 16 | (b[2] & 0xFD) << 4 | channels, Aac[index], channels == 0 ? 2 : channels, 0, true, b[2], b[3]);
        }
        int version = (b[1] >> 3) & 3, bits = b[2] >> 4, rate = (b[2] >> 2) & 3, pad = (b[2] >> 1) & 1;
        if (version == 1 || bits is 0 or 15 || rate == 3) return null;
        bool first = version == 3;
        int hz = new[] { 44100, 48000, 32000 }[rate] >> (first ? 0 : version == 2 ? 1 : 2);
        int kbps = (layer == 3 ? first ? L1 : M1 : layer == 2 ? first ? L2 : M2 : first ? L3 : M2)[bits];
        int length = layer == 3 ? (12 * kbps * 1000 / hz + pad) * 4 : (layer == 1 && !first ? 72 : 144) * kbps * 1000 / hz + pad;
        return new Head(length, 0, version << 8 | layer << 4 | rate, hz, b[3] >> 6 == 3 ? 1 : 2, kbps, false, b[2], b[3]);
    }

    public ArraySegment<byte>? Next()
    {
        for (int lost = 0; lost < 512 * 1024; lost++)
        {
            var ahead = _in.Peek(7);
            if (ahead.Length < 7) return null;
            if (Parse(ahead) is { } head && (!_locked || head.Key == _key || Confirmed(head)))
            {
                if (!_locked && !Confirmed(head)) { Skip(); continue; }
                _locked = true;
                if (_frame.Length < head.Size) _frame = new byte[head.Size];
                if (!_in.Fill(_frame, head.Size)) return null;
                if (Format is null || head.Key != _key) Format = Describe(head);
                _key = head.Key;
                return new ArraySegment<byte>(_frame, head.Skip, head.Size - head.Skip);
            }
            _locked = false;
            Skip();
        }
        throw new NotSupportedException("формат потока не распознан");
    }

    private readonly byte[] _one = new byte[1];
    private void Skip() => _in.Read(_one, 0, 1);

    /// <summary>Случайные байты тоже бывают похожи на метку: верим, если за кадром стоит вторая такая же.</summary>
    private bool Confirmed(Head head)
    {
        var both = _in.Peek(head.Size + 7);
        return both.Length < head.Size + 7 || Parse(both[head.Size..]) is { } next && next.Key == head.Key;
    }

    private static PacketFormat Describe(Head h)
    {
        if (!h.Aac) return new PacketFormat(((h.Key >> 4) & 3) switch { 3 => "audio/mpeg-L1", 2 => "audio/mpeg-L2", _ => "audio/mpeg" }, "MP3", h.Rate, h.Channels, Array.Empty<byte[]>(), h.Kbps);
        int profile = (h.B2 >> 6) + 1, index = (h.B2 >> 2) & 15;
        return new PacketFormat("audio/mp4a-latm", "AAC", h.Rate, h.Channels, new[] { new[] { (byte)(profile << 3 | index >> 1), (byte)((index & 1) << 7 | h.Channels << 3) } });
    }

    public void Dispose() => _in.Dispose();
}

/// <summary>Ogg: Vorbis, Opus и FLAC. На каждой новой песне сервер может начать поток заново, со своими заголовками.</summary>
internal sealed class OggPackets : IPacketSource
{
    private readonly PeekStream _in;
    private readonly Action<string> _title;
    private readonly Queue<byte[]> _ready = new();
    private readonly List<byte[]> _heads = new();
    private readonly MemoryStream _open = new();
    private readonly byte[] _page = new byte[27 + 255];
    private byte[] _body = new byte[255 * 255];
    private uint _serial;
    private int _need = -1;                         // сколько пакетов-заголовков ещё ждём; −1 — поток не выбран
    private string _codec = "";

    public OggPackets(PeekStream stream, Action<string> title) => (_in, _title) = (stream, title);
    public PacketFormat? Format { get; private set; }

    public ArraySegment<byte>? Next()
    {
        while (true)
        {
            while (_ready.TryDequeue(out var packet))
            {
                if (_need > 0) { Header(packet); continue; }
                if (_codec == "FLAC" && (packet.Length < 2 || packet[0] != 0xFF)) { continue; }
                if (_codec != "OGG") return packet;
                // декодер Vorbis в Android ждёт в хвосте пакета число отсчётов; −1 — неизвестно
                var tail = new byte[packet.Length + 4];
                packet.CopyTo(tail, 0);
                tail.AsSpan(packet.Length).Fill(0xFF);
                return tail;
            }
            if (!Page()) return null;
        }
    }

    private bool Page()
    {
        for (int lost = 0; !_in.Peek(4).SequenceEqual("OggS"u8); lost++)
            if (lost > 1 << 20 || _in.Read(_page, 0, 1) <= 0) return false;
        if (!_in.Fill(_page, 27)) return false;
        int segments = _page[26], size = 0;
        var sizes = new byte[segments];
        if (!_in.Fill(sizes, segments)) return false;
        foreach (byte s in sizes) size += s;
        if (!_in.Fill(_body, size)) return false;
        uint serial = BitConverter.ToUInt32(_page, 14);
        if ((_page[5] & 2) != 0 && Begin(_body.AsSpan(0, size)))
        {
            _serial = serial;
            _heads.Clear();
            _open.SetLength(0);
        }
        if (serial != _serial || _need < 0) return true;
        if ((_page[5] & 1) == 0) _open.SetLength(0);
        int at = 0;
        foreach (byte s in sizes)
        {
            _open.Write(_body, at, s);
            at += s;
            if (s == 255) continue;
            if (_open.Length > 0) _ready.Enqueue(_open.ToArray());
            _open.SetLength(0);
        }
        return true;
    }

    private bool Begin(ReadOnlySpan<byte> first)
    {
        (string codec, int need) = first.StartsWith("\u0001vorbis"u8) ? ("OGG", 3)
            : first.StartsWith("OpusHead"u8) ? ("OPUS", 2)
            : first.Length > 9 && first[0] == 0x7F && first[1..].StartsWith("FLAC"u8) ? ("FLAC", 1 + Math.Max(1, first[7] << 8 | first[8])) : ("", 0);
        if (codec.Length == 0) return false;
        (_codec, _need) = (codec, need);
        return true;
    }

    private void Header(byte[] packet)
    {
        _heads.Add(packet);
        int comments = _codec switch { "OGG" => 7, "OPUS" => 8, _ => 4 };
        if (_heads.Count == 2 && packet.Length > comments && Title(packet.AsSpan(comments)) is { } title) _title(title);
        if (--_need > 0) return;
        var h = _heads[0];
        Format = _codec switch
        {
            "OGG" => new PacketFormat("audio/vorbis", "OGG", BitConverter.ToInt32(h, 12), h[11], new[] { h, _heads[2] }, Math.Max(0, BitConverter.ToInt32(h, 20) / 1000)),
            "OPUS" => new PacketFormat("audio/opus", "OPUS", 48_000, h[9], new[] { h, BitConverter.GetBytes((h[10] | h[11] << 8) * 1_000_000_000L / 48_000), BitConverter.GetBytes(80_000_000L) }),
            _ => Flac(h)
        };
    }

    private static PacketFormat Flac(byte[] h)
    {
        var setup = h[9..];                          // «fLaC» и STREAMINFO
        if (setup.Length < 42) throw new IOException("испорченный заголовок FLAC");
        setup[4] |= 0x80;                            // других блоков кодеку не дадим
        int rate = setup[18] << 12 | setup[19] << 4 | setup[20] >> 4, channels = ((setup[20] >> 1) & 7) + 1;
        return new PacketFormat("audio/flac", "FLAC", rate, channels, new[] { setup });
    }

    /// <summary>Комментарии Vorbis: «ARTIST=…», «TITLE=…».</summary>
    internal static string? Title(ReadOnlySpan<byte> b)
    {
        string artist = "", title = "";
        static int Size(ReadOnlySpan<byte> x) => x.Length < 4 ? -1 : BitConverter.ToInt32(x);
        int vendor = Size(b);
        if (vendor < 0 || vendor > b.Length - 8) return null;
        b = b[(4 + vendor)..];
        int count = Size(b);
        b = b[4..];
        for (int i = 0; i < count; i++)
        {
            int n = Size(b);
            if (n < 0 || n > b.Length - 4) break;
            string line = Encoding.UTF8.GetString(b.Slice(4, n));
            if (line.StartsWith("ARTIST=", StringComparison.OrdinalIgnoreCase)) artist = line[7..];
            if (line.StartsWith("TITLE=", StringComparison.OrdinalIgnoreCase)) title = line[6..];
            b = b[(4 + n)..];
        }
        return title.Length == 0 ? null : artist.Length == 0 ? title : artist + " - " + title;
    }

    public void Dispose() => _in.Dispose();
}

/// <summary>MPEG-TS (куски HLS): из пакетов по 188 байт достаётся одна звуковая дорожка.</summary>
internal sealed class TsBody : ReadOnlyStream
{
    private readonly PeekStream _in;
    private readonly byte[] _packet = new byte[188];
    private int _map = -1, _audio = -1, _at, _end;

    public TsBody(PeekStream stream) => _in = stream;

    public override int Read(byte[] buffer, int offset, int count)
    {
        while (_at >= _end) if (!Packet()) return 0;
        int n = Math.Min(count, _end - _at);
        Buffer.BlockCopy(_packet, _at, buffer, offset, n);
        _at += n;
        return n;
    }

    private bool Packet()
    {
        _at = _end = 0;
        while (true)
        {
            var sync = _in.Peek(1);
            if (sync.Length == 0) return false;
            if (sync[0] == 0x47) break;
            _in.Read(_packet, 0, 1);
        }
        if (!_in.Fill(_packet, 188)) return false;
        bool start = (_packet[1] & 0x40) != 0;
        int pid = (_packet[1] & 0x1F) << 8 | _packet[2], at = 4;
        if ((_packet[3] & 0x20) != 0) at += 1 + _packet[4];
        if ((_packet[3] & 0x10) == 0 || at >= 188) return true;
        if (pid == 0 && start) Table(at, false);
        else if (pid == _map && start && _audio < 0) Table(at, true);
        else if (pid == _audio && _audio >= 0)
        {
            if (start)
            {
                if (at + 9 > 188 || _packet[at] != 0 || _packet[at + 1] != 0 || _packet[at + 2] != 1) return true;
                at += 9 + _packet[at + 8];
            }
            if (at < 188) (_at, _end) = (at, 188);
        }
        return true;
    }

    private void Table(int at, bool map)
    {
        at += 1 + _packet[at];
        if (at + 12 > 188) return;
        int end = Math.Min(188, at + 3 + ((_packet[at + 1] & 15) << 8 | _packet[at + 2]) - 4);
        if (!map)
        {
            for (int i = at + 8; i + 4 <= end; i += 4)
                if ((_packet[i] << 8 | _packet[i + 1]) != 0) { _map = (_packet[i + 2] & 0x1F) << 8 | _packet[i + 3]; return; }
            return;
        }
        for (int i = at + 12 + ((_packet[at + 10] & 15) << 8 | _packet[at + 11]); i + 5 <= end; i += 5 + ((_packet[i + 3] & 15) << 8 | _packet[i + 4]))
            if (_packet[i] is 0x0F or 0x03 or 0x04) { _audio = (_packet[i + 1] & 0x1F) << 8 | _packet[i + 2]; return; }
        throw new NotSupportedException("в потоке нет звука MP3 или AAC");
    }

    protected override void Dispose(bool disposing) { if (disposing) _in.Dispose(); base.Dispose(disposing); }
}
