using System;
using Hoditman.Core.Cassette;

namespace Hoditman.Core.Library;

/// <summary>Кодек/контейнер трека — как их видит медиатека Hoditman.</summary>
public sealed class TrackInfo
{
    private int _bitDepth = -1;
    private int _sampleRate = -1;
    private int _bitRate = -1;
    private bool _probed;

    public required string Path { get; init; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public TimeSpan Duration { get; set; }

    /// <summary>Глубина отсчёта. Если не задана — читается из заголовка файла.</summary>
    public int BitDepth
    {
        get { EnsureProbed(); return _bitDepth < 0 ? 0 : _bitDepth; }
        set => _bitDepth = value;
    }

    /// <summary>Частота дискретизации. Если не задана — читается из заголовка файла.</summary>
    public int SampleRate
    {
        get { EnsureProbed(); return _sampleRate < 0 ? 0 : _sampleRate; }
        set => _sampleRate = value;
    }

    /// <summary>Битрейт в бит/с (для сжатых кодеков — из первого кадра).</summary>
    public int Bitrate
    {
        get { EnsureProbed(); return _bitRate < 0 ? 0 : _bitRate; }
        set => _bitRate = value;
    }

    private void EnsureProbed()
    {
        if (_probed) return;
        _probed = true;
        if (_bitDepth >= 0 && _sampleRate >= 0 && _bitRate >= 0) return;
        try
        {
            if (!StreamInfo.TryRead(Path, out int rate, out int depth, out int bitRate)) return;
            if (_sampleRate < 0) _sampleRate = rate;
            if (_bitDepth < 0) _bitDepth = depth;
            if (_bitRate < 0) _bitRate = bitRate;
        }
        catch (Exception)
        {
            // нет доступа к файлу — параметры останутся нулевыми
        }
    }

    public Codec Codec => DetectCodec(Path);
    public Container Container => DetectContainer(Path);

    /// <summary>
    /// Флага медиатеки (TrackInfo.mIsHires) в порте нет, поэтому решаем по потоку:
    /// DSD, >16 бит или >48 кГц — hi-res. Если параметры неизвестны — по расширению.
    /// </summary>
    public bool IsHires
    {
        get
        {
            if (Codec == Codec.Dsd) return true;
            if (BitDepth > 16) return true;
            if (SampleRate > 48_000) return true;
            if (BitDepth == 0 && SampleRate == 0)
            {
                return Path.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase)
                    || Path.EndsWith(".dff", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }
    }

    /// <summary>Какая кассета покажется для этого файла.</summary>
    public CassetteDecision Decision => CassetteChoice.Choose(IsHires, Codec, Container, Bitrate);

    public static Codec DetectCodec(string path)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".flac" => Codec.Flac,
            ".mqa" => Codec.MqaFlac,
            ".alac" or ".m4a" => Codec.Alac,
            ".wav" or ".pcm" => Codec.Pcm,
            ".ape" => Codec.Ape,
            ".dsf" or ".dff" or ".dsd" => Codec.Dsd,
            ".mp3" => Codec.Mp3,
            ".aac" => Codec.AacLc,
            ".wma" => Codec.Wma,
            ".aiff" or ".aif" or ".aifc" => Codec.Pcm,
            _ => Codec.Unknown
        };
    }

    public static Container DetectContainer(string path)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext is ".aiff" or ".aif" or ".aifc" ? Container.Aiff : Container.Other;
    }

    /// <summary>Расширения, которые умеет декодировать сам Android (APE и DSD — нет).</summary>
    public static bool IsPlayableByPlatform(string path)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext is ".mp3" or ".flac" or ".wav" or ".m4a" or ".aac" or ".ogg" or ".opus"
            or ".aif" or ".aiff" or ".mid" or ".xmf" or ".wma";
    }
}
