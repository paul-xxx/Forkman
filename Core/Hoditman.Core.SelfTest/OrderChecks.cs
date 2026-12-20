using System;
using System.Collections.Generic;
using System.Linq;
using Hoditman.Core.Library;

/// <summary>Номера треков, порядок в альбоме и перестановка строк.</summary>
internal static class OrderChecks
{
    public static void Run(Action<string, bool> check)
    {
        check("номер трека: «3», «03/12», «2-05», диск отдельно, Android 1003",
            AlbumOrder.Number("3") == 1003 && AlbumOrder.Number("03/12", "2/2") == 2003 && AlbumOrder.Number("2-05") == 2005
            && AlbumOrder.Number(1003) == 1003 && AlbumOrder.Number(7, 2) == 2007 && AlbumOrder.Number("") == 0 && AlbumOrder.Number("A1") == 0
            && AlbumOrder.Label(1003, false) == "3" && AlbumOrder.Label(2003, true) == "2-03" && AlbumOrder.Label(0, true) == "");

        var tracks = new (string Key, int Number)[] { ("american", 1006), ("bonus", 0), ("rise", 1001), ("second", 2001), ("sick", 1002), ("aside", 0) };
        string Order(IReadOnlyList<string>? own) => string.Join(" ", AlbumOrder.Sort(tracks, t => t.Number, t => t.Key, t => t.Key, own).Select(t => t.Key));
        check("альбом: по номерам и дискам, без номера — в конце", Order(null) == "rise sick american second aside bonus");
        check("альбом: свой порядок главнее, новые треки — после него", Order(new[] { "sick", "gone", "rise" }) == "sick rise american second aside bonus");

        bool ok = true;
        for (int n = 1; n <= 6; n++)
            for (int from = 0; from < n; from++)
                for (int to = 0; to < n; to++)
                    for (int playing = -1; playing < n; playing++)
                    {
                        var list = Enumerable.Range(0, n).ToList();
                        int at = playing;
                        AlbumOrder.Move(list, from, to, ref at);
                        ok &= list[to] == from && list.OrderBy(x => x).SequenceEqual(Enumerable.Range(0, n)) && (playing < 0 ? at == -1 : list[at] == playing);
                    }
        check("перестановка: играющий трек не теряется", ok);
    }
}
