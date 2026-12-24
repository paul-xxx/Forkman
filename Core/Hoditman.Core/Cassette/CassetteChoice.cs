using System;

namespace Hoditman.Core.Cassette;

/// <summary>Девять кассет плеера Hoditman (NW-A100 / NW-A300) и четыре кассеты BASF.</summary>
public enum CassetteKind
{
    Ahf, Bhf, Chf, Duad, Jhf, MetalMaster, Metal, Ucx, UcxS,
    BasfSuper, BasfChrome, BasfReference, BasfMetal
}

/// <summary>Чьи кассеты показывать. Какую именно из серии — решает качество файла.</summary>
public enum CassetteMaker { Sony, Basf }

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

    /// <summary>Та же ступень качества, но в выбранной серии.</summary>
    public static CassetteKind Dress(CassetteKind kind) => Dress(kind, Maker);

    public static CassetteKind Dress(CassetteKind kind, CassetteMaker maker)
    {
        if (maker != CassetteMaker.Basf) return kind;
        return kind switch
        {
            CassetteKind.Chf or CassetteKind.Bhf => CassetteKind.BasfSuper,          // сжатое до 160 кбит/с
            CassetteKind.Ahf or CassetteKind.Jhf => CassetteKind.BasfChrome,         // сжатое получше
            CassetteKind.Duad or CassetteKind.Ucx or CassetteKind.UcxS => CassetteKind.BasfReference,   // без потерь
            CassetteKind.Metal or CassetteKind.MetalMaster => CassetteKind.BasfMetal,                   // hi-res
            _ => kind
        };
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
        _ => "chf"
    };
}
