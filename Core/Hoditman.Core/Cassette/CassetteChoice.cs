using System;

namespace Hoditman.Core.Cassette;

/// <summary>Девять кассет плеера Hoditman (NW-A100 / NW-A300) и серии BASF, ECP, Samsung, Pioneer, Kenwood.</summary>
public enum CassetteKind
{
    Ahf, Bhf, Chf, Duad, Jhf, MetalMaster, Metal, Ucx, UcxS,
    BasfSuper, BasfChrome, BasfReference, BasfMetal,
    EcpExtra, EcpUf, EcpGreen, EcpUltra,
    BasfFutura, BasfN4, BasfMaster,
    SamsungSuper, SamsungMd, SamsungXm5, SamsungSqx,
    PioneerN1a, PioneerN2a, PioneerN3a, PioneerM1a,
    KenwoodNd, KenwoodN, KenwoodCd, KenwoodC50
}

/// <summary>Чьи кассеты показывать. Какую именно из серии — решает качество файла.</summary>
public enum CassetteMaker { Sony, Basf, Ecp, Samsung, Pioneer, Kenwood }

/// <summary>Кодек из медиатеки Sony (порядок как в com.sony.songpal.localplayer.mediadb.provider.MediaFile$Codec).</summary>
public enum Codec
{
    Flac, MqaFlac, Alac, Pcm, Ape, Dsd, Unknown, Mp3, AacLc, HeAac, Wma
}

public enum Container { Other, Aiff }

public readonly record struct CassetteDecision(CassetteKind Kind, string Reason, string? Log = null);

/// <summary>
/// Порт CassetteTapeParts.calculateCassetteTapeImage(): какая кассета показывается
/// в зависимости от качества файла. Правила сняты с байткода плеера, см. _out/CASSETTE.md.
/// </summary>
public static class CassetteChoice
{
    /// <summary>Выбранная серия кассет (настройка, одна на весь плеер).</summary>
    public static CassetteMaker Maker { get; set; } = CassetteMaker.Sony;

    /// <summary>Одна кассета для всех файлов (null — по качеству файла).</summary>
    public static CassetteKind? Pinned { get; set; }

    /// <summary>Какую кассету показать для ступени качества <paramref name="kind"/>: закреплённую или из выбранной серии.</summary>
    public static CassetteKind Dress(CassetteKind kind) => Pinned ?? Dress(kind, Maker);

    /// <summary>Все кассеты серии, от простой к лучшей.</summary>
    public static CassetteKind[] Series(CassetteMaker maker) => maker switch
    {
        CassetteMaker.Basf => new[] { CassetteKind.BasfSuper, CassetteKind.BasfFutura, CassetteKind.BasfN4, CassetteKind.BasfChrome, CassetteKind.BasfReference, CassetteKind.BasfMaster, CassetteKind.BasfMetal },
        CassetteMaker.Ecp => new[] { CassetteKind.EcpExtra, CassetteKind.EcpUf, CassetteKind.EcpGreen, CassetteKind.EcpUltra },
        CassetteMaker.Samsung => new[] { CassetteKind.SamsungSuper, CassetteKind.SamsungMd, CassetteKind.SamsungXm5, CassetteKind.SamsungSqx },
        CassetteMaker.Pioneer => new[] { CassetteKind.PioneerN1a, CassetteKind.PioneerN2a, CassetteKind.PioneerN3a, CassetteKind.PioneerM1a },
        CassetteMaker.Kenwood => new[] { CassetteKind.KenwoodNd, CassetteKind.KenwoodN, CassetteKind.KenwoodCd, CassetteKind.KenwoodC50 },
        _ => Steps
    };

    public static string Name(CassetteMaker maker) => maker switch { CassetteMaker.Samsung => "Samsung", CassetteMaker.Pioneer => "Pioneer", CassetteMaker.Kenwood => "Kenwood", _ => maker.ToString().ToUpperInvariant() };

    /// <summary>Имя кассеты в серии, как на наклейке.</summary>
    public static string Title(CassetteKind kind) => kind switch
    {
        CassetteKind.Chf => "CHF 46",
        CassetteKind.Bhf => "BHF 46",
        CassetteKind.Ahf => "AHF 46",
        CassetteKind.Jhf => "JHF 46",
        CassetteKind.Duad => "DUAD 46",
        CassetteKind.Ucx => "UCX 46",
        CassetteKind.UcxS => "UCX-S 46",
        CassetteKind.Metal => "METALLIC 46",
        CassetteKind.MetalMaster => "Metal Master",
        CassetteKind.BasfSuper => "Chrome Super II",
        CassetteKind.BasfFutura => "Maxima Edition N°3 Futura",
        CassetteKind.BasfN4 => "Maxima Edition N°4",
        CassetteKind.BasfChrome => "Chrome Maxima II",
        CassetteKind.BasfReference => "Reference Maxima",
        CassetteKind.BasfMaster => "Master Chrome Super II",
        CassetteKind.BasfMetal => "Metal Maxima",
        CassetteKind.EcpExtra => "Extra Ferro 60",
        CassetteKind.EcpUf => "UF 90",
        CassetteKind.EcpGreen => "Green Mount 90",
        CassetteKind.EcpUltra => "Ultra Ferro 46",
        CassetteKind.SamsungSuper => "New Super 90",
        CassetteKind.SamsungMd => "Md 90",
        CassetteKind.SamsungXm5 => "XM-5 60",
        CassetteKind.SamsungSqx => "SQX 90",
        CassetteKind.PioneerN1a => "N1a-60",
        CassetteKind.PioneerN2a => "N2a-90",
        CassetteKind.PioneerN3a => "N3a-46",
        CassetteKind.PioneerM1a => "M1a-60",
        CassetteKind.KenwoodNd => "ND60",
        CassetteKind.KenwoodN => "N60",
        CassetteKind.KenwoodCd => "CD90",
        CassetteKind.KenwoodC50 => "C50",
        _ => ""
    };

    // ступени качества прошивки, от простой к лучшей: сжатое ≤128, ≤160, ≤256, выше; WAV, FLAC, AIFF; hi-res; DSD
    private static readonly CassetteKind[] Steps =
        { CassetteKind.Chf, CassetteKind.Bhf, CassetteKind.Ahf, CassetteKind.Jhf, CassetteKind.Duad, CassetteKind.Ucx, CassetteKind.UcxS, CassetteKind.Metal, CassetteKind.MetalMaster };

    public static CassetteKind Dress(CassetteKind kind, CassetteMaker maker)
    {
        int step = Array.IndexOf(Steps, kind);
        if (step < 0 || maker == CassetteMaker.Sony) return kind;
        var series = Series(maker);
        if (maker == CassetteMaker.Basf) return series[step switch { <= 3 => step, 5 => 4, 4 or 6 => 5, _ => 6 }];      // Master Chrome — WAV и AIFF
        return series[step switch { <= 1 => 0, <= 3 => 1, <= 6 => 2, _ => 3 }];
    }

    /// <summary>Закреплённая кассета хранится именем картинки: номера в перечислении могут сдвинуться.</summary>
    public static CassetteKind? ByName(string? name)
    {
        foreach (var kind in Enum.GetValues<CassetteKind>()) if (FileName(kind) == name) return kind;
        return null;
    }

    public static CassetteDecision Choose(bool isHires, Codec codec, Container container = Container.Other, int bitrate = 0)
    {
        bool compressed = codec is Codec.Mp3 or Codec.AacLc or Codec.HeAac or Codec.Wma;

        if (isHires)
        {
            switch (codec)
            {
                case Codec.Flac or Codec.MqaFlac or Codec.Alac or Codec.Pcm or Codec.Ape:
                    return new(CassetteKind.Metal, "hi-res + " + codec);
                case Codec.Dsd:
                    return new(CassetteKind.MetalMaster, "hi-res + DSD");
                case Codec.Unknown:
                    return new(CassetteKind.Chf, "hi-res + неизвестный кодек");
                default:
                    return new(CassetteKind.Chf, "hi-res, но кодек " + codec,
                        "Error: music is high res, but illegal codec in cassette tape");
            }
        }

        if (container == Container.Aiff)
            return new(CassetteKind.UcxS, "не hi-res + контейнер AIFF");

        switch (codec)
        {
            case Codec.Flac or Codec.MqaFlac or Codec.Alac or Codec.Ape:
                return new(CassetteKind.Ucx, "не hi-res + " + codec);
            case Codec.Pcm:
                return new(CassetteKind.Duad, "не hi-res + PCM");
            case Codec.Dsd:
                return new(CassetteKind.Chf, "не hi-res + DSD",
                    "Error: music is low res, but illegal codec in cassette tape");
            case Codec.Unknown:
                return new(CassetteKind.Chf, "неизвестный кодек");
        }

        if (!compressed) return new(CassetteKind.Chf, "неизвестный кодек");
        if (bitrate <= 128_000) return new(CassetteKind.Chf, codec + " ≤ 128 кбит/с");
        if (bitrate <= 160_000) return new(CassetteKind.Bhf, codec + " 128–160 кбит/с");
        if (bitrate <= 256_000) return new(CassetteKind.Ahf, codec + " 160–256 кбит/с");
        return new(CassetteKind.Jhf, codec + " > 256 кбит/с");
    }

    /// <summary>
    /// В прошивке «hi-res» — флаг из медиатеки (TrackInfo.mIsHires). В порте его нет,
    /// поэтому считаем по параметрам потока так, как это понимает Sony.
    /// </summary>
    public static bool IsHiresByStream(Codec codec, int bitDepth, int sampleRate)
        => codec == Codec.Dsd || bitDepth > 16 || sampleRate > 48_000;

    /// <summary>Набор кадров катушек: metal_master → свой, chf → свой, всё остальное → other.</summary>
    public static string ReelStyle(CassetteKind kind) => kind switch
    {
        CassetteKind.MetalMaster => "metal_master",
        CassetteKind.Chf => "chf",
        _ => "other"
    };

    public static string TextStyle(CassetteKind kind) => kind switch
    {
        CassetteKind.MetalMaster => "metal_master",
        CassetteKind.Metal => "metal",
        CassetteKind.Ucx or CassetteKind.UcxS => "ucx",
        CassetteKind.BasfSuper or CassetteKind.BasfChrome or CassetteKind.BasfReference or CassetteKind.BasfMetal => "basf",
        CassetteKind.EcpExtra or CassetteKind.EcpUf or CassetteKind.EcpGreen or CassetteKind.EcpUltra => "ecp",
        CassetteKind.BasfFutura => "futura",
        CassetteKind.BasfN4 => "n4",
        CassetteKind.BasfMaster => "master",
        CassetteKind.SamsungSuper or CassetteKind.SamsungMd or CassetteKind.SamsungSqx => "samsung",
        CassetteKind.SamsungXm5 => "xm5",
        CassetteKind.PioneerN1a or CassetteKind.PioneerM1a or CassetteKind.KenwoodNd or CassetteKind.KenwoodN or CassetteKind.KenwoodCd => "paper",
        CassetteKind.PioneerN2a or CassetteKind.PioneerN3a => "dark",
        CassetteKind.KenwoodC50 => "c50",
        _ => "other"
    };

    public static string FileName(CassetteKind kind) => kind switch
    {
        CassetteKind.Ahf => "ahf",
        CassetteKind.Bhf => "bhf",
        CassetteKind.Chf => "chf",
        CassetteKind.Duad => "duad",
        CassetteKind.Jhf => "jhf",
        CassetteKind.MetalMaster => "metal_master",
        CassetteKind.Metal => "metal",
        CassetteKind.Ucx => "ucx",
        CassetteKind.UcxS => "ucx_s",
        CassetteKind.BasfSuper => "basf_super",
        CassetteKind.BasfChrome => "basf_chrome",
        CassetteKind.BasfReference => "basf_reference",
        CassetteKind.BasfMetal => "basf_metal",
        CassetteKind.EcpExtra => "ecp_extra",
        CassetteKind.EcpUf => "ecp_uf",
        CassetteKind.EcpGreen => "ecp_green",
        CassetteKind.EcpUltra => "ecp_ultra",
        CassetteKind.BasfFutura => "basf_futura",
        CassetteKind.BasfN4 => "basf_n4",
        CassetteKind.BasfMaster => "basf_master",
        CassetteKind.SamsungSuper => "samsung_super",
        CassetteKind.SamsungMd => "samsung_md",
        CassetteKind.SamsungXm5 => "samsung_xm5",
        CassetteKind.SamsungSqx => "samsung_sqx",
        CassetteKind.PioneerN1a => "pioneer_n1a",
        CassetteKind.PioneerN2a => "pioneer_n2a",
        CassetteKind.PioneerN3a => "pioneer_n3a",
        CassetteKind.PioneerM1a => "pioneer_m1a",
        CassetteKind.KenwoodNd => "kenwood_nd",
        CassetteKind.KenwoodN => "kenwood_n",
        CassetteKind.KenwoodCd => "kenwood_cd",
        CassetteKind.KenwoodC50 => "kenwood_c50",
        _ => "chf"
    };
}
