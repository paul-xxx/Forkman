using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Hoditman.Core.Library;

/// <summary>
/// Достаёт текст песни, записанный в самом файле: ID3v2 (MP3, WAV, AIFF, DSF, DFF), Vorbis Comment
/// (FLAC, OGG, Opus), атомы MP4, APEv2 и WMA. Нужен поток с перемоткой; звук не читается.
/// </summary>
public static class LyricsReader
{
    private const int MaxText = 4 << 20, MaxTag = 48 << 20;

    /// <summary>Караоке важнее обычного текста; null — текста нет или файл не разобрать.</summary>
    public static Lyrics? Read(Stream file)
    {
        var texts = new List<string>();
        try { Scan(file, texts); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or OverflowException
                                      or IndexOutOfRangeException or NotSupportedException) { }
        return Best(texts);
    }

    public static Lyrics? Best(IEnumerable<string> texts)
    {
        Lyrics? plain = null;
        foreach (var text in texts)
        {
            var lyrics = Lyrics.Parse(text);
            if (lyrics is { Synced: true }) return lyrics;
            plain ??= lyrics;
        }
        return plain;
    }

    private static void Scan(Stream s, List<string> texts)
    {
        long at = 0;
        var head = Bytes(s, 0, 16);
        if (Is(head, 0, "ID3"))
        {
            at = Id3(s, 0, texts);
            head = Bytes(s, at, 16);
        }
        if (Is(head, 0, "fLaC")) Flac(s, at + 4, texts);
        else if (Is(head, 0, "OggS")) Ogg(s, at, texts);
        else if (Is(head, 0, "RIFF") || Is(head, 0, "RF64")) Chunks(s, 12, 4, big: false, texts);
        else if (Is(head, 0, "FORM")) Chunks(s, 12, 4, big: true, texts);
        else if (Is(head, 0, "FRM8")) Chunks(s, 16, 8, big: true, texts);
        else if (Is(head, 0, "DSD "))
        {
            long tag = BitConverter.ToInt64(Bytes(s, 20, 8));
            if (tag > 0 && tag < s.Length) Id3(s, tag, texts);
        }
        else if (Is(head, 4, "ftyp")) Mp4(s, 0, s.Length, "", texts);
        else if (head[0] == 0x30 && head[1] == 0x26 && head[2] == 0xB2 && head[3] == 0x75) Asf(s, texts);
        else Ape(s, texts);
    }

    private static bool IsLyricsKey(string key)
    {
        string k = new string(key.Where(char.IsLetter).ToArray()).ToUpperInvariant();
        return k is "LYRICS" or "LYRIC" or "SYNCEDLYRICS" or "UNSYNCEDLYRICS" or "SYNCLYRICS" or "UNSYNCLYRICS"
                 or "WMLYRICS" or "WMLYRICSSYNCHRONISED"
                 or "USLT"                          // ffmpeg пишет в MP3 «TXXX:USLT»
            || key.Length == 10 && key.StartsWith("lyrics-", StringComparison.OrdinalIgnoreCase);       // lyrics-eng
    }

    private static void Add(List<string> texts, string text)
    {
        if (text.Length <= MaxText && !string.IsNullOrWhiteSpace(text)) texts.Add(text);
    }

    // ─── чтение ────────────────────────────────────────────────────────────
    private static byte[] Bytes(Stream s, long at, int count)
    {
        s.Position = at;
        var b = new byte[count];
        int n = 0;
        while (n < count)
        {
            int got = s.Read(b, n, count - n);
            if (got <= 0) break;
            n += got;
        }
        return b;
    }

    private static byte[] Exactly(Stream s, long at, long count)
    {
        if (count < 0 || count > MaxTag || at < 0 || at + count > s.Length) throw new InvalidDataException("размер тега");
        return Bytes(s, at, (int)count);
    }

    private static bool Is(byte[] b, int at, string magic)
    {
        if (at < 0 || b.Length < at + magic.Length) return false;
        for (int i = 0; i < magic.Length; i++) if (b[at + i] != magic[i]) return false;
        return true;
    }

    private static uint Big(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);
    private static int Safe(byte[] b, int at) => (b[at] & 127) << 21 | (b[at + 1] & 127) << 14 | (b[at + 2] & 127) << 7 | b[at + 3] & 127;

    // ─── текст ─────────────────────────────────────────────────────────────
    /// <summary>
    /// Байты без указанной кодировки. Теги «Latin-1» со старых русских дисков на деле Windows-1251:
    /// если почти все буквы вне ASCII, это кириллица, а не французский с парой «é».
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b[3..]);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b[2..]);
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b[2..]);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(b); }
        catch (DecoderFallbackException) { }
        int ascii = 0, high = 0;
        foreach (byte c in b)
        {
            if (c is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z') ascii++;
            else if (c >= 0xC0 || c is 0xA8 or 0xB8) high++;
        }
        bool cyrillic = high > ascii;
        var text = new StringBuilder(b.Length);
        foreach (byte c in b) text.Append(cyrillic ? Cp1251(c) : (char)c);
        return text.ToString();
    }

    private static char Cp1251(byte c) => c switch
    {
        < 0x80 => (char)c,
        >= 0xC0 => (char)(0x410 + c - 0xC0),
        0xA8 => 'Ё', 0xB8 => 'ё', 0xB2 => 'І', 0xB3 => 'і', 0xAF => 'Ї', 0xBF => 'ї', 0xAA => 'Є', 0xBA => 'є',
        0xA5 => 'Ґ', 0xB4 => 'ґ', 0xA1 => 'Ў', 0xA2 => 'ў', 0x85 => '…', 0x91 => '‘', 0x92 => '’', 0x93 => '“',
        0x94 => '”', 0x96 => '–', 0x97 => '—', 0xB9 => '№',
        _ => (char)c
    };

    // ─── ID3v2 ─────────────────────────────────────────────────────────────
    /// <summary>Возвращает место сразу после тега.</summary>
    private static long Id3(Stream s, long at, List<string> texts)
    {
        var h = Bytes(s, at, 10);
        if (!Is(h, 0, "ID3")) return at;
        int version = h[3], flags = h[5];
        long size = Safe(h, 6), end = at + 10 + size;
        if (version is < 2 or > 4 || end > s.Length) return end;
        var tag = Exactly(s, at + 10, size);
        if ((flags & 0x80) != 0 && version < 4) tag = Join(tag);
        int pos = 0;
        if ((flags & 0x40) != 0 && version >= 3) pos = version == 4 ? Safe(tag, 0) : (int)Big(tag, 0) + 4;
        int idLength = version == 2 ? 3 : 4, header = version == 2 ? 6 : 10;
        while (pos >= 0 && pos + header <= tag.Length && tag[pos] != 0)
        {
            string id = Encoding.ASCII.GetString(tag, pos, idLength);
            long length = version switch
            {
                2 => tag[pos + 3] << 16 | tag[pos + 4] << 8 | tag[pos + 5],
                3 => Big(tag, pos + 4),
                _ => Size4(tag, pos)
            };
            int format = version == 2 ? 0 : tag[pos + 9];
            pos += header;
            if (length <= 0 || pos + length > tag.Length) break;
            if (id is "USLT" or "ULT" or "SYLT" or "SLT" or "TXXX" or "TXX")
            {
                var body = tag.AsSpan(pos, (int)length).ToArray();
                bool closed = version == 4 ? (format & 0x0C) != 0 : (format & 0xC0) != 0;       // сжат или зашифрован
                int skip = version == 4 ? ((format & 0x40) != 0 ? 1 : 0) + ((format & 1) != 0 ? 4 : 0) : (format & 0x20) != 0 ? 1 : 0;
                if (!closed && skip < body.Length)
                {
                    body = body[skip..];
                    if (version == 4 && ((format & 2) != 0 || (flags & 0x80) != 0)) body = Join(body);
                    Frame(id, body, texts);
                }
            }
            pos += (int)length;
        }
        return end;
    }

    /// <summary>Размер кадра v2.4 — по 7 бит в байте, но старый iTunes писал обычное число.</summary>
    private static long Size4(byte[] tag, int pos)
    {
        long safe = Safe(tag, pos + 4), plain = Big(tag, pos + 4);
        return safe == plain || Lands(safe) || !Lands(plain) ? safe : plain;

        bool Lands(long length)
        {
            long next = pos + 10 + length;
            if (next == tag.Length) return true;
            if (next + 4 > tag.Length) return false;
            if (tag[next] == 0) return true;
            for (int i = 0; i < 4; i++)
                if (tag[next + i] is not (>= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9')) return false;
            return true;
        }
    }

    /// <summary>Убрать вставные нули после 0xFF (unsynchronisation).</summary>
    private static byte[] Join(byte[] b)
    {
        var o = new List<byte>(b.Length);
        for (int i = 0; i < b.Length; i++)
        {
            o.Add(b[i]);
            if (b[i] == 0xFF && i + 1 < b.Length && b[i + 1] == 0) i++;
        }
        return o.ToArray();
    }

    private static void Frame(string id, byte[] b, List<string> texts)
    {
        int encoding = b[0];
        if (id is "TXXX" or "TXX")
        {
            int at = 1;
            string key = Text(b, ref at, encoding);
            if (IsLyricsKey(key)) Add(texts, Text(b, ref at, encoding));
        }
        else if (id is "USLT" or "ULT")
        {
            int at = 4;
            Text(b, ref at, encoding);                    // описание
            Add(texts, Text(b, ref at, encoding));
        }
        else
        {
            if (b.Length < 7 || b[4] != 2) return;        // 1 — время в кадрах MPEG, такое почти не пишут
            int at = 6;
            Text(b, ref at, encoding);
            Add(texts, FromSylt(b, at, encoding));
        }
    }

    /// <summary>SYLT → LRC. Слоги одной строки идут подряд, новая строка начинается с «\n».</summary>
    private static string FromSylt(byte[] b, int at, int encoding)
    {
        var parts = new List<(string Text, double Time)>();
        while (at < b.Length)
        {
            string text = Text(b, ref at, encoding);
            if (at + 4 > b.Length) break;
            parts.Add((text.Replace("\r", ""), Big(b, at) / 1000.0));
            at += 4;
        }
        int breaks = parts.Skip(1).Count(p => p.Text.Contains('\n'));
        bool syllables = breaks > 0 && breaks < parts.Count - 1;
        var lrc = new StringBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            var (text, time) = parts[i];
            int minutes = (int)(time / 60);
            string stamp = FormattableString.Invariant($"{minutes:00}:{time - minutes * 60:00.000}");
            if (i == 0 || !syllables || text.StartsWith('\n') || parts[i - 1].Text.EndsWith('\n')) lrc.Append("\n[").Append(stamp).Append(']');
            if (syllables) lrc.Append('<').Append(stamp).Append('>');
            lrc.Append(text.Trim('\n').Replace('\n', ' '));
        }
        return lrc.ToString();
    }

    private static string Text(byte[] b, ref int at, int encoding)
    {
        int from = Math.Min(at, b.Length), end = from;
        bool wide = encoding is 1 or 2;
        if (wide) while (end + 1 < b.Length && (b[end] != 0 || b[end + 1] != 0)) end += 2;
        else while (end < b.Length && b[end] != 0) end++;
        if (wide && end + 1 >= b.Length) end = b.Length;
        at = Math.Min(b.Length, end + (wide ? 2 : 1));
        var span = b.AsSpan(from, end - from);
        if (!wide) return Decode(span);
        if (span.Length >= 2 && span[0] == 0xFE && span[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(span[2..]);
        if (span.Length >= 2 && span[0] == 0xFF && span[1] == 0xFE) return Encoding.Unicode.GetString(span[2..]);
        return (encoding == 2 ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(span);
    }

    // ─── FLAC, OGG, Opus ───────────────────────────────────────────────────
    private static void Flac(Stream s, long at, List<string> texts)
    {
        while (at + 4 <= s.Length)
        {
            var h = Bytes(s, at, 4);
            int length = h[1] << 16 | h[2] << 8 | h[3];
            if ((h[0] & 127) == 4) Comments(Exactly(s, at + 4, length), 0, texts);
            if ((h[0] & 128) != 0) return;
            at += 4 + length;
        }
    }

    private static void Ogg(Stream s, long at, List<string> texts)
    {
        // теги — второй пакет первого потока; большая обложка растягивает его на много страниц
        var packet = new MemoryStream();
        int serial = 0, done = 0;
        bool first = true;
        while (at + 27 <= s.Length && packet.Length < MaxTag)
        {
            var h = Bytes(s, at, 27);
            if (!Is(h, 0, "OggS")) return;
            var sizes = Bytes(s, at + 27, h[26]);
            int id = BitConverter.ToInt32(h, 14), total = sizes.Sum(x => x);
            if (first) { serial = id; first = false; }
            if (id == serial)
            {
                var data = Exactly(s, at + 27 + sizes.Length, total);
                int p = 0;
                foreach (byte size in sizes)
                {
                    if (done == 1) packet.Write(data, p, size);
                    p += size;
                    if (size == 255) continue;
                    if (++done < 2) continue;
                    var b = packet.ToArray();
                    if (Is(b, 0, "OpusTags")) Comments(b, 8, texts);
                    else if (Is(b, 1, "vorbis")) Comments(b, 7, texts);
                    else if (b.Length > 4 && (b[0] & 127) == 4) Comments(b, 4, texts);      // FLAC внутри OGG
                    return;
                }
            }
            at += 27 + sizes.Length + total;
        }
    }

    private static void Comments(byte[] b, int at, List<string> texts)
    {
        at += 4 + BitConverter.ToInt32(b, at);
        int count = BitConverter.ToInt32(b, at);
        at += 4;
        for (int i = 0; i < count && at + 4 <= b.Length; i++)
        {
            int length = BitConverter.ToInt32(b, at);
            at += 4;
            if (length < 0 || length > b.Length - at) return;
            int eq = Array.IndexOf(b, (byte)'=', at, length);
            if (eq > 0 && eq - at < 64 && IsLyricsKey(Encoding.ASCII.GetString(b, at, eq - at)))
                Add(texts, Decode(b.AsSpan(eq + 1, at + length - eq - 1)));
            at += length;
        }
    }

    // ─── WAV, AIFF, DFF: тег ID3 лежит отдельным куском ────────────────────
    private static void Chunks(Stream s, long at, int sizeBytes, bool big, List<string> texts)
    {
        while (at + 4 + sizeBytes <= s.Length)
        {
            var h = Bytes(s, at, 4 + sizeBytes);
            long size = sizeBytes == 8 ? (long)Big(h, 4) << 32 | Big(h, 8) : big ? Big(h, 4) : BitConverter.ToUInt32(h, 4);
            at += 4 + sizeBytes;
            if (size < 0 || size > s.Length) return;
            if (Is(h, 0, "ID3 ") || Is(h, 0, "id3 ")) Id3(s, at, texts);
            at += size + (size & 1);
        }
    }

    // ─── MP4 / M4A ─────────────────────────────────────────────────────────
    private static void Mp4(Stream s, long at, long end, string path, List<string> texts)
    {
        while (at + 8 <= end)
        {
            var h = Bytes(s, at, 16);
            long size = Big(h, 0);
            int header = 8;
            if (size == 1) { size = (long)Big(h, 8) << 32 | Big(h, 12); header = 16; }
            else if (size == 0) size = end - at;
            if (size < header || size > end - at) return;
            string name = path + "/" + Encoding.Latin1.GetString(h, 4, 4);
            long from = at + header, to = at + size;
            switch (name)
            {
                case "/moov" or "/moov/udta" or "/moov/udta/meta/ilst":
                    Mp4(s, from, to, name, texts);
                    break;
                case "/moov/udta/meta":
                    Mp4(s, Is(Bytes(s, from + 4, 4), 0, "hdlr") ? from : from + 4, to, name, texts);
                    break;
                case "/moov/udta/meta/ilst/\u00A9lyr":
                    Data(Exactly(s, from, to - from), 0, texts);
                    break;
                case "/moov/udta/meta/ilst/----":
                    var b = Exactly(s, from, Math.Min(to - from, MaxText));
                    int mean = (int)Big(b, 0), label = checked(mean + (int)Big(b, mean));
                    if (Is(b, mean + 4, "name") && IsLyricsKey(Encoding.UTF8.GetString(b, mean + 12, label - mean - 12))) Data(b, label, texts);
                    break;
            }
            at += size;
        }
    }

    private static void Data(byte[] b, int at, List<string> texts)
    {
        long length = Big(b, at);
        if (Is(b, at + 4, "data") && length > 16 && at + length <= b.Length) Add(texts, Decode(b.AsSpan(at + 16, (int)length - 16)));
    }

    // ─── APEv2: в конце файла, перед возможным ID3v1 ───────────────────────
    private static void Ape(Stream s, List<string> texts)
    {
        long end = s.Length;
        if (end >= 128 && Is(Bytes(s, end - 128, 3), 0, "TAG")) end -= 128;
        if (end < 32) return;
        var f = Bytes(s, end - 32, 32);
        if (!Is(f, 0, "APETAGEX")) return;
        int size = BitConverter.ToInt32(f, 12), count = BitConverter.ToInt32(f, 16);
        var b = Exactly(s, end - size, size);
        int at = 0;
        for (int i = 0; i < count && at + 9 < b.Length; i++)
        {
            int length = BitConverter.ToInt32(b, at), key = at + 8, zero = Array.IndexOf(b, (byte)0, key);
            if (zero < 0 || length < 0 || length > b.Length - zero - 1) return;
            if (IsLyricsKey(Encoding.ASCII.GetString(b, key, zero - key))) Add(texts, Decode(b.AsSpan(zero + 1, length)));
            at = zero + 1 + length;
        }
    }

    // ─── WMA ───────────────────────────────────────────────────────────────
    private static readonly Guid AsfExtended = new("D2D0A440-E307-11D2-97F0-00A0C95EA850");

    private static void Asf(Stream s, List<string> texts)
    {
        int objects = BitConverter.ToInt32(Bytes(s, 24, 4));
        long at = 30;
        for (int i = 0; i < objects && at + 24 <= s.Length; i++)
        {
            var h = Bytes(s, at, 24);
            long size = BitConverter.ToInt64(h, 16);
            if (size < 24 || size > s.Length) return;
            if (new Guid(h.AsSpan(0, 16)) == AsfExtended)
            {
                var b = Exactly(s, at + 24, size - 24);
                int count = BitConverter.ToUInt16(b, 0), p = 2;
                for (int k = 0; k < count; k++)
                {
                    int n = BitConverter.ToUInt16(b, p);
                    string key = Encoding.Unicode.GetString(b, p + 2, n).TrimEnd('\0');
                    p += 2 + n;
                    int type = BitConverter.ToUInt16(b, p), length = BitConverter.ToUInt16(b, p + 2);
                    if (type == 0 && IsLyricsKey(key)) Add(texts, Encoding.Unicode.GetString(b, p + 4, length).TrimEnd('\0'));
                    p += 4 + length;
                }
            }
            at += size;
        }
    }
}
