using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Hoditman.Core.Library;

/// <summary>Слово караоке: когда его поют и с какой буквы строки оно начинается.</summary>
public readonly record struct LyricWord(double Start, int Offset);

/// <summary>Строка текста. Start — секунда трека; у обычного текста без времени он равен −1.</summary>
/// <remarks>Voice — кто поёт: 1 — основной голос, 2 и дальше — остальные (метки «v2:» у дуэтов).</remarks>
public sealed record LyricLine(double Start, string Text, IReadOnlyList<LyricWord> Words, int Voice = 1);

/// <summary>
/// Текст песни двух видов: караоке (у каждой строки есть время, у некоторых — у каждого слова)
/// и обычный. Понимает LRC: несколько меток на строку, [offset:], пословные &lt;мм:сс.xx&gt;.
/// </summary>
public sealed class Lyrics
{
    private static readonly Regex Stamp = new(@"[\[<](\d{1,3}):(\d{1,2})(?:[.:,](\d{1,3}))?[\]>]", RegexOptions.CultureInvariant);
    private static readonly Regex Header = new(@"^\[[a-zA-Z#][a-zA-Z_]*:[^\]]*\]$", RegexOptions.CultureInvariant);
    // «v1:», «v2:» — номер певца (так переводят тексты Apple Music), «F:», «M:», «D:» — женский, мужской, вместе (Walaoke)
    private static readonly Regex Singer = new(@"^((?:\s*[\[<][\d:.,]+[\]>])*)\s*(?:v(\d{1,4})|bg|F|M|D)\s*:\s*", RegexOptions.CultureInvariant);
    // [bg: …] — подпевка к предыдущей строке
    private static readonly Regex Backing = new(@"^\[bg:\s*(.*?)\]?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Offset = new(@"\[offset:\s*([+-]?\d{1,7})\s*\]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public bool Synced { get; private init; }
    public IReadOnlyList<LyricLine> Lines { get; private init; } = Array.Empty<LyricLine>();

    /// <summary>null — текста нет.</summary>
    public static Lyrics? Parse(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        var rows = source.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", "").Replace("\uFEFF", "").Split('\n');
        return ParseSynced(source, rows) ?? ParsePlain(rows);
    }

    private static Lyrics? ParsePlain(string[] rows)
    {
        var lines = new List<LyricLine>();
        foreach (var row in rows)
        {
            string text = Stamp.Replace(Singer.Replace(Backing.Replace(row.Trim(), "$1"), "$1"), "").Trim();
            // [ar:Имя] — служебная строка LRC, а [Chorus: Имя] — часть текста
            if (Header.IsMatch(text) && !text.Contains(": ", StringComparison.Ordinal)) continue;
            if (text.Length == 0 && (lines.Count == 0 || lines[^1].Text.Length == 0)) continue;
            lines.Add(new LyricLine(-1, text, Array.Empty<LyricWord>()));
        }
        while (lines.Count > 0 && lines[^1].Text.Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.Count == 0 ? null : new Lyrics { Lines = lines };
    }

    private static Lyrics? ParseSynced(string source, string[] rows)
    {
        // [offset:+500] — текст показывать на полсекунды раньше
        double shift = Offset.Match(source) is { Success: true } o
            ? int.Parse(o.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) / 1000.0 : 0;
        var found = new List<LyricLine>();
        int lastRow = 0;                                   // сколько строк дала предыдущая запись
        foreach (var raw in rows)
        {
            string row = raw.Trim();
            if (Backing.Match(row) is { Success: true } bg) row = Stamp.Replace(bg.Groups[1].Value, "").Trim();
            var starts = new List<double>();
            int pos = 0;
            for (var m = Stamp.Match(row); m.Success && m.Index == pos && row[pos] == '['; m = m.NextMatch())
            {
                starts.Add(Seconds(m));
                pos = m.Index + m.Length;
                while (pos + 1 < row.Length && row[pos] == ' ' && row[pos + 1] == '[') pos++;
            }
            if (starts.Count == 0)
            {
                // строка без времени после строки с временем — её продолжение или перевод
                if (row.Length > 0 && lastRow > 0 && !Header.IsMatch(row))
                    for (int i = found.Count - lastRow; i < found.Count; i++) found[i] = found[i] with { Text = found[i].Text + "\n" + row };
                continue;
            }
            string rest = row[pos..];
            int voice = 1;
            if (Singer.Match(rest) is { Success: true } singer)
            {
                if (singer.Groups[2].Success) voice = Math.Max(1, int.Parse(singer.Groups[2].Value, CultureInfo.InvariantCulture));
                rest = singer.Groups[1].Value + rest[singer.Length..];
            }
            var (text, words) = Words(rest);
            foreach (double start in starts)
            {
                // пословные метки относятся к первому исполнению; при повторе строки сдвигаются вместе с ней
                double move = start - starts[0] - shift;
                found.Add(new LyricLine(Math.Max(0, start - shift), text, words.Select(w => w with { Start = Math.Max(0, w.Start + move) }).ToArray(), voice));
            }
            lastRow = starts.Count;
        }
        if (found.Count == 0 || found.All(l => l.Start <= 0) || found.All(l => l.Text.Length == 0)) return null;

        var lines = new List<LyricLine>();
        foreach (var line in found.OrderBy(l => l.Start))        // OrderBy устойчив: порядок перевода сохраняется
        {
            if (lines.Count > 0 && line.Start - lines[^1].Start < 0.005)
            {
                if (line.Text.Length == 0) continue;
                lines[^1] = lines[^1].Text.Length == 0 ? line : lines[^1] with { Text = lines[^1].Text + "\n" + line.Text };
                continue;
            }
            if (line.Text.Length == 0 && lines.Count > 0 && lines[^1].Text.Length == 0) continue;
            lines.Add(line);
        }
        while (lines.Count > 0 && lines[^1].Text.Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.Count == 0 ? null : new Lyrics { Synced = true, Lines = lines };
    }

    private static (string Text, LyricWord[] Words) Words(string row)
    {
        var text = new StringBuilder();
        var words = new List<LyricWord>();
        int pos = 0;
        foreach (Match m in Stamp.Matches(row))
        {
            text.Append(row, pos, m.Index - pos);
            pos = m.Index + m.Length;
            words.Add(new LyricWord(Seconds(m), text.Length));
        }
        text.Append(row, pos, row.Length - pos);
        string full = text.ToString(), left = full.TrimStart();
        int cut = full.Length - left.Length;
        string clean = left.TrimEnd();
        return (clean, words.Select(w => w with { Offset = Math.Clamp(w.Offset - cut, 0, clean.Length) }).ToArray());
    }

    private static double Seconds(Match m)
    {
        string f = m.Groups[3].Value;
        double part = f.Length == 0 ? 0 : int.Parse(f, CultureInfo.InvariantCulture) / Math.Pow(10, f.Length);
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) + part;
    }

    /// <summary>Номер строки, которую поют на этой секунде (−1 — ещё не начали или текст без времени).</summary>
    public int LineAt(double seconds)
    {
        if (!Synced) return -1;
        int lo = 0, hi = Lines.Count - 1, at = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (Lines[mid].Start <= seconds + 0.001) { at = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return at;
    }

    /// <summary>Сколько букв строки уже спето. Без пословных меток строка считается спетой целиком.</summary>
    public static int Sung(LyricLine line, double seconds)
    {
        foreach (var word in line.Words)
            if (word.Start > seconds + 0.001) return word.Offset;
        return line.Text.Length;          // вместе с последним словом загорается и перевод под строкой
    }
}
