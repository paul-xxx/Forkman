using System;

namespace Hoditman.Droid.Audio;

/// <summary>Параметры потока — то, что показывает строка формата под обложкой.</summary>
public sealed class TrackFormat
{
    public string CodecName { get; init; } = "";
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public int BitDepth { get; init; }
    public int BitRate { get; init; }
    public double Duration { get; init; }

    public bool IsHiRes => BitDepth > 16 || SampleRate > 48_000
                           || CodecName.Contains("dsd", StringComparison.OrdinalIgnoreCase);

    /// <summary>Строка как на экране Hoditman: «WAV 192 кГц / 24 бит», «MP3 320 кбит/с».</summary>
    public string Label
    {
        get
        {
            string codec = CodecName.ToUpperInvariant() switch
            {
                "FLAC" => "FLAC",
                "ALAC" => "ALAC",
                "MP3" => "MP3",
                "AAC" => "AAC",
                "PCM_S16LE" or "PCM_S24LE" or "PCM_F32LE" or "PCM_U8" or "PCM_S32LE" or "PCM" => "WAV",
                "PCM_S16BE" or "PCM_S24BE" or "PCM_F32BE" or "PCM_S32BE" => "AIFF",
                "DSD_LSBF" or "DSD_MSBF" or "DSD" => "DSD",
                "VORBIS" => "OGG",
                "OPUS" => "OPUS",
                "AAC_LC" => "AAC",
                var other => other
            };

            if (SampleRate > 0 && BitDepth > 0)
                return $"{codec} {FormatRate(SampleRate)} / {Tr.F(Resource.String.unit_bit, BitDepth)}";
            if (SampleRate > 0 && BitRate > 0)
                return $"{codec} {FormatRate(SampleRate)} / {Tr.F(Resource.String.unit_kbps, BitRate / 1000)}";
            if (BitRate > 0)
                return $"{codec} {Tr.F(Resource.String.unit_kbps, BitRate / 1000)}";
            return codec;
        }
    }

    private static string FormatRate(int sampleRate)
    {
        double khz = sampleRate / 1000.0;
        return khz >= 100 || Math.Abs(khz - Math.Round(khz)) < 0.05
            ? Tr.F(Resource.String.unit_khz, Math.Round(khz).ToString("0"))
            : Tr.F(Resource.String.unit_khz, khz.ToString("0.#"));
    }
}

public sealed record TrackTags(string Title, string Artist, string Album, int Number = 0, string AlbumArtist = "");
