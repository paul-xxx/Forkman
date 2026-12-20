using System;
using System.Collections.Generic;
using System.Linq;

namespace Hoditman.Core.Library;

/// <summary>Порядок треков: номер из тегов, а если треки переставили руками — сохранённый порядок.</summary>
public static class AlbumOrder
{
    /// <summary>
    /// Теги «номер трека» и «номер диска» → одно число: диск × 1000 + трек; 0 — номера нет.
    /// Понимает «3», «03/12» и «2-05» (диск-трек).
    /// </summary>
    public static int Number(string? track, string? disc = null)
    {
        string t = (track ?? "").Trim();
        int dash = t.IndexOf('-');
        if (dash > 0 && Leading(t[..dash]) is > 0 and < 100 and var d && Leading(t[(dash + 1)..]) is > 0 and var n) return Number(n, d);
        return Number(Leading(t), Leading((disc ?? "").Trim()));
    }

    /// <summary>Android отдаёт и «3», и «1003» (диск 1, трек 3) — приводим к одному виду.</summary>
    public static int Number(int track, int disc = 0)
    {
        if (track <= 0) return 0;
        if (track >= 1000) { disc = track / 1000; track %= 1000; }
        return track == 0 ? 0 : Math.Max(1, disc) * 1000 + track;
    }

    private static int Leading(string s)
    {
        int n = 0, i = 0;
        for (; i < s.Length && char.IsAsciiDigit(s[i]) && n < 100_000; i++) n = n * 10 + (s[i] - '0');
        return i == 0 ? 0 : n;
    }

    /// <summary>Как показать номер: «3», а если дисков несколько — «2-03».</summary>
    public static string Label(int number, bool manyDiscs)
        => number <= 0 ? "" : manyDiscs ? $"{number / 1000}-{number % 1000:00}" : (number % 1000).ToString();

    /// <summary>
    /// По номерам; без номера — в конце, по имени файла. Если есть сохранённый порядок, он главнее,
    /// а треки, которых в нём нет (появились позже), встают после него по номерам.
    /// </summary>
    public static List<T> Sort<T>(IEnumerable<T> tracks, Func<T, int> number, Func<T, string> name, Func<T, string> key, IReadOnlyList<string>? own)
    {
        var natural = tracks.OrderBy(t => number(t) <= 0 ? int.MaxValue : number(t)).ThenBy(name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (own is null || own.Count == 0) return natural;
        var place = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < own.Count; i++) place.TryAdd(own[i], i);
        return natural.OrderBy(t => place.TryGetValue(key(t), out int at) ? at : int.MaxValue).ToList();       // OrderBy устойчив
    }

    /// <summary>Переставить строку; <paramref name="current"/> — номер играющей, он едет вместе со своей строкой.</summary>
    public static void Move<T>(IList<T> list, int from, int to, ref int current)
    {
        if (from < 0 || from >= list.Count || to < 0 || to >= list.Count || from == to) return;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        if (current == from) current = to;
        else if (from < current && to >= current) current--;
        else if (from > current && to <= current && current >= 0) current++;
    }
}
