using System;

namespace Hoditman.Droid.Audio;

/// <summary>
/// Декодер отдаёт стерео-float (L,R,L,R…) на частоте файла. Ровно то, что ждёт DspChain:
/// платформенный MediaCodec для всего, что Android умеет сам, и свои читалки
/// для WAV/AIFF/DSD (их MediaExtractor не открывает или теряет разрядность).
/// </summary>
public interface IAudioDecoder : IDisposable
{
    int SampleRate { get; }
    /// <summary>Каналов в файле (для строки формата); на выходе всегда стерео.</summary>
    int Channels { get; }
    /// <summary>Разрядность источника (0 — сжатие с потерями).</summary>
    int BitDepth { get; }
    double DurationSeconds { get; }
    bool Seekable { get; }
    /// <summary>Имя кодека для строки формата: FLAC, MP3, WAV…</summary>
    string CodecName { get; }
    /// <summary>Эфир, если играет поток; у файлов — ничего.</summary>
    Hoditman.Core.Streams.LiveRadio? Radio => null;

    /// <summary>Читает до <paramref name="frames"/> кадров. 0 — конец файла.</summary>
    int Read(float[] buffer, int frames);

    /// <summary>Переход на позицию, сек. false — не получилось.</summary>
    bool Seek(double seconds);
}

/// <summary>Общие мелочи декодеров: upmix моно→стерео, подъём 24-битных отсчётов.</summary>
internal static class Pcm
{
    /// <summary>Моно → стерео на месте (нужен буфер на весь блок).</summary>
    public static void Upmix(float[] mono, int frames, float[] target)
    {
        for (int i = 0; i < frames; i++)
        {
            float v = mono[i];
            target[i * 2] = v;
            target[i * 2 + 1] = v;
        }
    }
}
