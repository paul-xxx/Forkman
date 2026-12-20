using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Hoditman.Core.Library;

/// <summary>Тексты песен: разбор LRC и чтение тегов из файлов, собранных здесь же байт в байт по форматам.</summary>
internal static class LyricsChecks
{
    private const string Lrc = "[ar:Кто-то]\n[ti:Песня]\n[offset:+500]\n[00:10.50]Первая строка\n[00:20.00][01:00.00]Припев\n[00:30.5]\n[00:35.00]Last line\n[00:35.00]Последняя строка\n";

    private static byte[] U8(string s) => Encoding.UTF8.GetBytes(s);
    private static byte[] Asc(string s) => Encoding.Latin1.GetBytes(s);
    private static byte[] Cat(params byte[][] p) => p.SelectMany(x => x).ToArray();
    private static byte[] Le(int v) => BitConverter.GetBytes(v);
    private static byte[] Be(int v) => BitConverter.GetBytes(v).Reverse().ToArray();
    private static byte[] Syncsafe(int v) => new[] { (byte)(v >> 21 & 127), (byte)(v >> 14 & 127), (byte)(v >> 7 & 127), (byte)(v & 127) };

    private static byte[] Id3(int version, params (string Id, byte[] Body)[] frames)
    {
        var body = Cat(frames.Select(f => Cat(Asc(f.Id), version == 4 ? Syncsafe(f.Body.Length) : Be(f.Body.Length), new byte[2], f.Body))
            .Append(new byte[32]).ToArray());
        return Cat(Asc("ID3"), new byte[] { (byte)version, 0, 0 }, Syncsafe(body.Length), body);
    }

    private static byte[] Vorbis(params string[] tags)
        => Cat(new[] { Le(3), U8("enc"), Le(tags.Length) }.Concat(tags.Select(x => Cat(Le(U8(x).Length), U8(x)))).ToArray());

    private static byte[] FlacBlock(int type, bool last, byte[] b)
        => Cat(new[] { (byte)(type | (last ? 128 : 0)), (byte)(b.Length >> 16), (byte)(b.Length >> 8), (byte)b.Length }, b);

    private static byte[] Atom(string name, params byte[][] body)
    {
        var b = Cat(body);
        return Cat(Be(b.Length + 8), Asc(name), b);
    }

    private static byte[] M4a(byte[] picture, byte[] item) => Cat(Atom("ftyp", Asc("M4A "), new byte[4]), Atom("mdat", picture),
        Atom("moov", Atom("mvhd", new byte[100]), Atom("udta", Atom("meta", new byte[4], Atom("hdlr", new byte[25]), Atom("ilst", item)))));

    private static byte[] Page(byte[] segments, byte[] data) => Cat(Asc("OggS"), new byte[22], new[] { (byte)segments.Length }, segments, data);

    private static Lyrics? From(byte[] file) => LyricsReader.Read(new MemoryStream(file));

    private static bool Song(Lyrics? l, bool synced)
        => l is not null && l.Synced == synced && l.Lines[0].Text == (synced ? "Первая строка" : "Куплет");

    public static void Run(Action<string, bool, string?> check)
    {
        void Check(string what, bool ok, string? info = null) => check("текст: " + what, ok, info);

        var k = Lyrics.Parse(Lrc)!;
        Check("караоке: строки по времени, сдвиг, повтор припева, перевод", k.Synced && k.Lines.Count == 5
            && k.Lines[0] is { Start: 10, Text: "Первая строка" } && k.Lines[1].Text == "Припев" && k.Lines[4] is { Start: 59.5, Text: "Припев" }
            && k.Lines[2].Text == "" && k.Lines[3].Text == "Last line\nПоследняя строка",
            string.Join(" | ", k.Lines.Select(l => l.Start + ":" + l.Text.Replace('\n', '/'))));
        Check("текущая строка по времени", k.LineAt(0) == -1 && k.LineAt(9.99) == -1 && k.LineAt(10) == 0 && k.LineAt(19.6) == 1 && k.LineAt(500) == 4);
        var w = Lyrics.Parse("[00:01.00]<00:01.00>Раз <00:01.50>два <00:02.00>три\n[00:03.00]четыре")!;
        Check("пословное караоке", w.Lines[0].Text == "Раз два три" && Lyrics.Sung(w.Lines[0], 1.2) == 4 && Lyrics.Sung(w.Lines[0], 1.6) == 8
            && Lyrics.Sung(w.Lines[0], 2.1) == 11 && Lyrics.Sung(w.Lines[1], 3) == 6);
        var duet = Lyrics.Parse("[00:01.00]v1:Первый\n[00:02.00]v2: <00:02.00>Второй <00:02.50>голос\n[bg:<00:02.60>у-у-у]\n[00:03.00]<00:03.00>v1:Снова\n[00:04.00]F: Она\n[00:05.00]Время: ночь\n[00:06.00]Dv1: как есть")!;
        Check("метки голосов убраны, голос запомнен, подпевка на месте",
            string.Join("|", duet.Lines.Select(l => l.Voice + l.Text)) == "1Первый|2Второй голос\nу-у-у|1Снова|1Она|1Время: ночь|1Dv1: как есть" && duet.Lines[1].Words.Count == 2 && duet.Lines[1].Words[1].Offset == 7,
            string.Join("|", duet.Lines.Select(l => l.Voice + l.Text.Replace('\n', '/'))));
        var plain = Lyrics.Parse("\r\nКуплет\r\n\r\n\r\n[Chorus]\r\nПрипев [x2]\r\n[Verse: Автор]\r\n\r\n")!;
        Check("обычный: без времени, скобки на месте", !plain.Synced && plain.LineAt(10) == -1
            && string.Join("|", plain.Lines.Select(l => l.Text)) == "Куплет||[Chorus]|Припев [x2]|[Verse: Автор]");
        Check("пустого нет, нулевые метки — обычный текст", Lyrics.Parse(" \n ") is null && Lyrics.Parse("[00:00.00]а\n[00:00.00]б") is { Synced: false, Lines.Count: 2 });

        var picture = Enumerable.Range(0, 70_000).Select(i => (byte)(i * 7)).ToArray();
        var uslt = Cat(new byte[] { 1 }, Asc("rus"), new byte[] { 0xFF, 0xFE, 0, 0, 0xFF, 0xFE }, Encoding.Unicode.GetBytes("Куплет\nещё строка"));
        Check("MP3, ID3v2.3 USLT (UTF-16), после обложки", Song(From(Cat(Id3(3, ("APIC", picture), ("USLT", uslt)), new byte[500])), false));
        Check("MP3, ID3v2.4 USLT с LRC внутри", Song(From(Id3(4, ("APIC", picture), ("USLT", Cat(new byte[] { 3 }, Asc("rus"), new byte[1], U8(Lrc))))), true));
        Check("MP3 от ffmpeg: TXXX:USLT", Song(From(Id3(4, ("TXXX", Cat(new byte[] { 3 }, U8("USLT"), new byte[1], U8("Куплет\nстрока"))))), false));
        var cp1251 = new byte[] { 0xCA, 0xF3, 0xEF, 0xEB, 0xE5, 0xF2 };
        Check("кириллица Windows-1251 в теге «Latin-1»", Song(From(Id3(3, ("USLT", Cat(new byte[] { 0 }, Asc("rus"), new byte[1], cp1251)))), false)
            && LyricsReader.Decode(Asc("Déjà vu, être là")) == "Déjà vu, être là");
        var sylt = Cat(new byte[] { 3 }, Asc("rus"), new byte[] { 2, 1, 0 }, U8("Первая "), new byte[1], Be(10_000), U8("строка"), new byte[1], Be(10_500),
                       U8("\nвторая"), new byte[1], Be(12_000));
        var sung = From(Id3(3, ("USLT", uslt), ("SYLT", sylt)));
        Check("SYLT по слогам важнее обычного", Song(sung, true) && sung!.Lines.Count == 2 && sung.Lines[0].Words.Count == 2 && sung.Lines[1] is { Start: 12, Text: "вторая" });

        var vc = Vorbis("TITLE=x", "LYRICIST=не текст", "lyrics=Куплет\nстрока");
        Check("FLAC", Song(From(Cat(Asc("fLaC"), FlacBlock(0, false, new byte[34]), FlacBlock(6, false, picture), FlacBlock(4, true, vc))), false));
        Check("FLAC, караоке важнее обычного", Song(From(Cat(Asc("fLaC"), FlacBlock(4, true, Vorbis("LYRICS=Куплет", "SYNCEDLYRICS=" + Lrc)))), true));
        Check("поле LYRICIST — не текст", From(Cat(Asc("fLaC"), FlacBlock(4, true, Vorbis("LYRICIST=Автор")))) is null);

        var opus = Cat(Asc("OpusTags"), Vorbis("X=" + new string('a', 70_000), "LYRICS=" + Lrc));
        var pages = new List<byte[]> { Page(new byte[] { 19 }, new byte[19]) };
        for (int i = 0; i < opus.Length; i += 255 * 255)
        {
            var part = opus.Skip(i).Take(255 * 255).ToArray();
            var sizes = Enumerable.Repeat((byte)255, part.Length / 255).ToList();
            if (part.Length < 255 * 255) sizes.Add((byte)(part.Length % 255));
            pages.Add(Page(sizes.ToArray(), part));
        }
        Check("Opus, тег на нескольких страницах", pages.Count > 2 && Song(From(Cat(pages.ToArray())), true));

        Check("M4A: ©lyr и SYNCEDLYRICS", Song(From(M4a(picture, Atom("\u00A9lyr", Atom("data", Be(1), new byte[4], U8("Куплет\rстрока"))))), false)
            && Song(From(M4a(picture, Atom("----", Atom("mean", new byte[4], Asc("com.apple.iTunes")), Atom("name", new byte[4], Asc("SYNCEDLYRICS")),
                                           Atom("data", Be(1), new byte[4], U8(Lrc))))), true));
        var id3 = Id3(3, ("USLT", uslt));
        Check("WAV, AIFF, DSF",
            Song(From(Cat(Asc("RIFF"), Le(0), Asc("WAVE"), Asc("data"), Le(5), new byte[6], Asc("id3 "), Le(id3.Length), id3)), false)
            && Song(From(Cat(Asc("FORM"), Be(0), Asc("AIFF"), Asc("SSND"), Be(4), new byte[4], Asc("ID3 "), Be(id3.Length), id3)), false)
            && Song(From(Cat(Asc("DSD "), BitConverter.GetBytes(28L), BitConverter.GetBytes(0L), BitConverter.GetBytes(40L), new byte[12], id3)), false));
        var item = Cat(Le(U8("Куплет").Length), Le(0), Asc("Lyrics"), new byte[1], U8("Куплет"));
        Check("APE", Song(From(Cat(Asc("MAC "), new byte[200], item, Asc("APETAGEX"), Le(2000), Le(item.Length + 32), Le(1), Le(0), new byte[8])), false));

        // испорченные файлы: не падать и не зависать
        var rnd = new Random(5);
        var samples = new[]
        {
            Id3(3, ("USLT", uslt), ("SYLT", sylt)), Id3(4, ("USLT", uslt)), Cat(Asc("fLaC"), FlacBlock(4, true, vc)), Cat(pages.ToArray()),
            M4a(new byte[10], Atom("----", Atom("mean", new byte[12]), Atom("name", new byte[4], Asc("LYRICS")), Atom("data", Be(1), new byte[4], U8("а"))))
        };
        string crash = "";
        for (int i = 0; i < 3000 && crash.Length == 0; i++)
        {
            var copy = (byte[])samples[i % samples.Length].Clone();
            for (int n = 0; n < 6; n++) copy[rnd.Next(Math.Min(copy.Length, 400))] = (byte)rnd.Next(256);
            if (i % 3 == 0) Array.Resize(ref copy, rnd.Next(1, copy.Length));
            try { From(copy); }
            catch (Exception ex) { crash = ex.GetType().Name + ": " + ex.Message; }
        }
        Check("испорченный файл не роняет плеер", crash.Length == 0, crash);
    }
}
