using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AVFoundation;
using Foundation;
using Hoditman.Core.Library;
using Hoditman.Droid.Audio;

namespace Hoditman.Touch;

/// <summary>Название, исполнитель, альбом, номер и обложка: ID3v2 (MP3, AIFF, WAV) и FLAC читаем сами, остальное — система.</summary>
public static class TagReader
{
    public static (TrackTags Tags, byte[]? Cover) Read(string path)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        byte[]? cover = null;
        try
        {
            using var file = File.OpenRead(path);
            var head = new byte[10];
            if (file.ReadAtLeast(head, 10, false) == 10)
            {
                if (head[0] == 'I' && head[1] == 'D' && head[2] == '3')
                {
                    int size = Synchsafe(head, 6);
                    if (size is > 0 and < 64_000_000) Id3(ReadBytes(file, size), head[3], (head[5] & 0x80) != 0, tags, ref cover);
                    file.Position = size + 10;
                    var next = new byte[4];
                    if (file.ReadAtLeast(next, 4, false) == 4 && next.AsSpan().SequenceEqual("fLaC"u8)) Flac(file, tags, ref cover);
                }
                else if (head.AsSpan(0, 4).SequenceEqual("fLaC"u8)) { file.Position = 4; Flac(file, tags, ref cover); }
            }
            if (tags.Count == 0) System(path, tags, ref cover);
        }
        catch (Exception ex) { Droid.Files.Log("tags: " + ex.Message); }
        string Get(params string[] keys) => keys.Select(k => tags.GetValueOrDefault(k, "")).FirstOrDefault(v => v.Length > 0) ?? "";
        return (new TrackTags(Get("TITLE"), Get("ARTIST"), Get("ALBUM"), AlbumOrder.Number(Get("TRACKNUMBER"), Get("DISCNUMBER")), Get("ALBUMARTIST", "ALBUM ARTIST")), cover);
    }

    private static byte[] ReadBytes(Stream s, int n) { var b = new byte[n]; int got = s.ReadAtLeast(b, n, false); return got == n ? b : b[..got]; }
    private static int Synchsafe(byte[] b, int i) => b[i] << 21 | b[i + 1] << 14 | b[i + 2] << 7 | b[i + 3];
    private static int Big(byte[] b, int i, int n) { int v = 0; for (int k = 0; k < n; k++) v = v << 8 | b[i + k]; return v; }

    private static void Id3(byte[] b, int version, bool unsync, Dictionary<string, string> tags, ref byte[]? cover)
    {
        if (unsync && version < 4) b = Resync(b);
        int id = version == 2 ? 3 : 4, header = version == 2 ? 6 : 10, at = 0;
        while (at + header < b.Length && b[at] != 0)
        {
            string name = Encoding.ASCII.GetString(b, at, id);
            int size = version == 2 ? Big(b, at + 3, 3) : version == 4 ? Synchsafe(b, at + 4) : Big(b, at + 4, 4);
            at += header;
            if (size <= 0 || at + size > b.Length) break;
            string? key = name switch
            {
                "TIT2" or "TT2" => "TITLE", "TPE1" or "TP1" => "ARTIST", "TALB" or "TAL" => "ALBUM", "TPE2" or "TP2" => "ALBUMARTIST",
                "TRCK" or "TRK" => "TRACKNUMBER", "TPOS" or "TPA" => "DISCNUMBER", _ => null
            };
            if (key is not null) tags[key] = Text(b.AsSpan(at, size)).Split('\0')[0].Trim();
            else if (name is "APIC" or "PIC" && cover is null) cover = Picture(b.AsSpan(at, size), version == 2);
            at += size;
        }
    }

    private static byte[] Resync(byte[] b)
    {
        var r = new List<byte>(b.Length);
        for (int i = 0; i < b.Length; i++) { r.Add(b[i]); if (b[i] == 0xFF && i + 1 < b.Length && b[i + 1] == 0) i++; }
        return r.ToArray();
    }

    private static string Text(ReadOnlySpan<byte> b)
    {
        if (b.Length < 2) return "";
        var s = b[1..];
        if (b[0] == 3) return Encoding.UTF8.GetString(s);
        if (b[0] == 2) return Encoding.BigEndianUnicode.GetString(s);
        if (b[0] == 1) return s.Length >= 2 && s[0] == 0xFE ? Encoding.BigEndianUnicode.GetString(s[2..]) : Encoding.Unicode.GetString(s.Length >= 2 && s[0] == 0xFF ? s[2..] : s);
        return LyricsReader.Decode(s);              // «latin-1», за которым часто прячется кириллица
    }

    private static byte[]? Picture(ReadOnlySpan<byte> b, bool old)
    {
        int encoding = b[0], at = 1;
        if (old) at += 3;
        else { int zero = b[at..].IndexOf((byte)0); if (zero < 0) return null; at += zero + 1; }
        at++;                                       // вид картинки
        if (encoding is 1 or 2) { while (at + 1 < b.Length && (b[at] != 0 || b[at + 1] != 0)) at += 2; at += 2; }
        else { while (at < b.Length && b[at] != 0) at++; at++; }
        return at < b.Length ? b[at..].ToArray() : null;
    }

    private static void Flac(Stream s, Dictionary<string, string> tags, ref byte[]? cover)
    {
        for (bool last = false; !last;)
        {
            var h = ReadBytes(s, 4);
            if (h.Length < 4) return;
            last = (h[0] & 0x80) != 0;
            int type = h[0] & 0x7F, size = Big(h, 1, 3);
            if (type == 4)
            {
                var b = ReadBytes(s, size);
                int at = 4 + BitConverter.ToInt32(b, 0), n = BitConverter.ToInt32(b, at);
                at += 4;
                for (int i = 0; i < n && at + 4 <= b.Length; i++)
                {
                    int length = BitConverter.ToInt32(b, at);
                    at += 4;
                    if (length < 0 || at + length > b.Length) break;
                    string pair = Encoding.UTF8.GetString(b, at, length);
                    at += length;
                    int eq = pair.IndexOf('=');
                    if (eq > 0) tags.TryAdd(pair[..eq], pair[(eq + 1)..].Trim());
                }
            }
            else if (type == 6 && cover is null)
            {
                var b = ReadBytes(s, size);
                int at = 8 + Big(b, 4, 4);
                at += 4 + Big(b, at, 4) + 16;
                int length = Big(b, at, 4);
                if (length > 0 && at + 4 + length <= b.Length) cover = b.AsSpan(at + 4, length).ToArray();
            }
            else s.Position += size;
        }
    }

    private static void System(string path, Dictionary<string, string> tags, ref byte[]? cover)
    {
        using var asset = AVAsset.FromUrl(NSUrl.FromFilename(path));
        foreach (var item in asset.CommonMetadata)
        {
            string key = item.CommonKey ?? "";
            if (key == "artwork") { cover ??= item.DataValue?.ToArray(); continue; }
            string? name = key switch { "title" => "TITLE", "artist" => "ARTIST", "albumName" => "ALBUM", _ => null };
            if (name is not null && item.StringValue is { Length: > 0 } text) tags[name] = text;
        }
    }
}
