using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Hoditman.Core.Sound;

public enum HeadphoneBandType { Peak, LowShelf, HighShelf, LowPass }

/// <summary>Одна полоса профиля. У ФНЧ усиления нет, добротность — Баттерворта.</summary>
public sealed record HeadphoneBand(HeadphoneBandType Type, double Frequency, double GainDb, double Q);

/// <summary>
/// Профиль под конкретные наушники. Выбранный хранится в настройках целиком, поэтому звук
/// при запуске не ждёт базу, а обновление базы ничего не меняет за спиной у слушателя.
/// </summary>
public sealed record HeadphoneProfile(string Id, string Headphones, string Author, string Details,
                                      double GainDb, HeadphoneBand[] Bands)
{
    /// <summary>«oratory1990 · Harman Target».</summary>
    public string Source => Details.Length == 0 ? Author : Author + " · " + Details;
}

public sealed class HeadphoneModel
{
    private readonly List<string> _lines = new();
    private HeadphoneProfile[]? _profiles;

    internal HeadphoneModel(string vendor, string product)
    {
        Vendor = vendor;
        Product = product;
        // у части моделей марка уже есть в названии
        Name = product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? product : vendor + " " + product;
        Key = HeadphoneDatabase.Fold(Name);
    }

    public string Vendor { get; }
    public string Product { get; }
    public string Name { get; }
    internal string Key { get; }
    public int ProfileCount => _lines.Count;

    internal void Add(string line) => _lines.Add(line);

    /// <summary>Профили модели: сначала настроенные вручную (oratory1990), потом автоматические.</summary>
    public IReadOnlyList<HeadphoneProfile> Profiles => _profiles ??= _lines.Select(l => HeadphoneDatabase.ParseProfile(Name, l)).ToArray();
}

/// <summary>
/// Каталог наушников OPRA (https://github.com/opra-project/OPRA, CC BY-SA 4.0), упакованный
/// скриптом tools/opra/pack.py. Полосы разбираются, только когда модель выбрали.
/// </summary>
public sealed class HeadphoneDatabase
{
    public const string ProjectUrl = "https://github.com/opra-project/OPRA";

    public IReadOnlyList<HeadphoneModel> Models { get; private init; } = Array.Empty<HeadphoneModel>();
    public string Date { get; private init; } = "";

    public static HeadphoneDatabase Load(Stream packed)
    {
        using var gzip = new GZipStream(packed, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        var head = (reader.ReadLine() ?? "").Split('\t');
        if (head.Length < 4 || head[0] != "OPRA" || head[1] != "1") throw new FormatException("не headphones.bin");
        var models = new List<HeadphoneModel>(7000);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("P\t", StringComparison.Ordinal))
            {
                var p = line.Split('\t');
                models.Add(new HeadphoneModel(p[1], p[2]));
            }
            else if (line.StartsWith("E\t", StringComparison.Ordinal)) models[^1].Add(line);
        }
        return new HeadphoneDatabase { Models = models, Date = head[3] };
    }

    internal static HeadphoneProfile ParseProfile(string headphones, string line)
    {
        var f = line.Split('\t');
        var bands = f[5].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(b =>
        {
            var n = b[1..].Split(':');
            var type = b[0] switch
            {
                'p' => HeadphoneBandType.Peak, 'l' => HeadphoneBandType.LowShelf, 'h' => HeadphoneBandType.HighShelf,
                'c' => HeadphoneBandType.LowPass, _ => throw new FormatException("тип полосы " + b[0])
            };
            return new HeadphoneBand(type, Number(n[0]), Number(n[1]), type == HeadphoneBandType.LowPass ? Math.Sqrt(0.5) : Number(n[2]));
        }).ToArray();
        return new HeadphoneProfile(f[1], headphones, f[2], f[3], Number(f[4]), bands);
    }

    private static double Number(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Только буквы и цифры в нижнем регистре: «WH-1000XM4», «wh1000 xm4» — одно и то же.</summary>
    internal static string Fold(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (char c in s.Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c)) b.Append(char.ToLowerInvariant(c));
        return b.ToString();
    }

    /// <summary>Поиск по словам в любом порядке; сначала те, чьё название начинается с запроса.</summary>
    public IReadOnlyList<HeadphoneModel> Search(string? query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Fold).Where(w => w.Length > 0).ToArray();
        if (words.Length == 0) return Models;
        string whole = string.Concat(words);
        return Models.Where(m => words.All(w => m.Key.Contains(w, StringComparison.Ordinal)))
            .OrderBy(m => m.Key == whole || Fold(m.Product) == whole ? 0
                        : m.Key.StartsWith(whole, StringComparison.Ordinal) || Fold(m.Product).StartsWith(whole, StringComparison.Ordinal) ? 1 : 2)
            .ToList();
    }

    public HeadphoneModel? Find(string name) => Models.FirstOrDefault(m => m.Name == name);
}
