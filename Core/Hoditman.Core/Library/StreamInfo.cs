using System;
using System.IO;

namespace Hoditman.Core.Library;

/// <summary>
/// Быстрое чтение параметров потока из заголовка файла — без декодирования и без внешних утилит.
/// Нужно, чтобы кассета на экране выбиралась по реальным параметрам (hi-res или нет), как в прошивке,
/// где это делала медиатека.
/// </summary>
public static class StreamInfo
{
    /// <summary>Сколько байт заголовка читаем. Этого хватает всем поддерживаемым контейнерам.</summary>
    private const int HeaderSize = 16 * 1024;

    /// <summary>Возвращает false, если формат не распознан (тогда параметры остаются нулевыми).</summary>
    public static bool TryRead(string path, out int sampleRate, out int bitDepth, out int bitRate)
    {
        sampleRate = 0;
        bitDepth = 0;
        bitRate = 0;

        byte[] head;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int want = (int)Math.Min(HeaderSize, stream.Length);
            if (want < 16) return false;
            head = new byte[want];
            int read = 0;
            while (read < want)
            {
                int n = stream.Read(head, read, want - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < 16) return false;
            if (read < head.Length) Array.Resize(ref head, read);
        }
        catch (Exception)
        {
            return false;
        }

        return TryReadHeader(head, out sampleRate, out bitDepth, out bitRate);
    }

    /// <summary>
    /// Разбор уже прочитанного заголовка: на Android файл бывает content:// и открыть его
    /// по пути нельзя, поэтому поток читается вызывающей стороной.
    /// </summary>
    public static bool TryReadHeader(byte[] head, out int sampleRate, out int bitDepth, out int bitRate)
    {
        sampleRate = 0;
        bitDepth = 0;
        bitRate = 0;

        try
        {
            if (IsFlac(head)) return ReadFlac(head, out sampleRate, out bitDepth, out bitRate);
            if (IsWave(head)) return ReadWave(head, out sampleRate, out bitDepth, out bitRate);
            if (IsAiff(head)) return ReadAiff(head, out sampleRate, out bitDepth, out bitRate);
            if (IsDsf(head)) return ReadDsf(head, out sampleRate, out bitDepth, out bitRate);
            int skip = Id3Size(head);
            if (LooksLikeMpegFrame(head, skip)) return ReadMpegFrame(head, skip, out sampleRate, out bitDepth, out bitRate);
        }
        catch (Exception)
        {
            // битый заголовок — считаем, что параметры неизвестны
        }

        sampleRate = bitDepth = bitRate = 0;
        return false;
    }

    // ─── FLAC ──────────────────────────────────────────────────────────────
    private static bool IsFlac(byte[] h) => h.Length >= 42 && h[0] == 'f' && h[1] == 'L' && h[2] == 'a' && h[3] == 'C';

    private static bool ReadFlac(byte[] h, out int sampleRate, out int bitDepth, out int bitRate)
    {
        sampleRate = bitDepth = bitRate = 0;

        // после магического слова идёт цепочка блоков метаданных: 1 байт тип/флаг + 3 байта длина
        int offset = 4;
        while (offset + 4 <= h.Length)
        {
            byte header = h[offset];
            bool last = (header & 0x80) != 0;
            int type = header & 0x7F;
            int length = (h[offset + 1] << 16) | (h[offset + 2] << 8) | h[offset + 3];
            int body = offset + 4;

            if (type == 0 && length >= 18 && body + 18 <= h.Length) // STREAMINFO
            {
                // 16 бит мин. блок, 16 бит макс. блок, 24+24 бита размеры кадров, дальше 8 байт упакованных полей
                int p = body + 10;
                ulong packed = 0;
                for (int i = 0; i < 8; i++) packed = (packed << 8) | h[p + i];

                sampleRate = (int)((packed >> 44) & 0xFFFFF);
                bitDepth = (int)((packed >> 36) & 0x1F) + 1;
                return sampleRate > 0;
            }

            if (last) break;
            offset = body + length;
        }
        return false;
    }

    // ─── WAV ───────────────────────────────────────────────────────────────
    private static bool IsWave(byte[] h)
        => h.Length >= 12 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F'
           && h[8] == 'W' && h[9] == 'A' && h[10] == 'V' && h[11] == 'E';

    private static bool ReadWave(byte[] h, out int sampleRate, out int bitDepth, out int bitRate)
    {
        sampleRate = bitDepth = bitRate = 0;
        int offset = 12;
        while (offset + 8 <= h.Length)
        {
            int size = BitConverter.ToInt32(h, offset + 4);
            if (h[offset] == 'f' && h[offset + 1] == 'm' && h[offset + 2] == 't' && h[offset + 3] == ' ')
            {
                int body = offset + 8;
                if (body + 16 > h.Length) return false;
                sampleRate = BitConverter.ToInt32(h, body + 4);
                bitRate = BitConverter.ToInt32(h, body + 8) * 8;
                bitDepth = BitConverter.ToInt16(h, body + 14);
                if (bitDepth <= 0) bitDepth = 16;
                return sampleRate > 0;
            }
            offset += 8 + (size < 0 ? 0 : size + (size & 1));
        }
        return false;
    }

    // ─── AIFF ──────────────────────────────────────────────────────────────
    private static bool IsAiff(byte[] h)
        => h.Length >= 12 && h[0] == 'F' && h[1] == 'O' && h[2] == 'R' && h[3] == 'M'
           && ((h[8] == 'A' && h[9] == 'I' && h[10] == 'F' && h[11] == 'F')
               || (h[8] == 'A' && h[9] == 'I' && h[10] == 'F' && h[11] == 'C'));

    private static bool ReadAiff(byte[] h, out int sampleRate, out int bitDepth, out int bitRate)
    {
        sampleRate = bitDepth = bitRate = 0;
        int offset = 12;
        while (offset + 8 <= h.Length)
        {
            int size = (h[offset + 4] << 24) | (h[offset + 5] << 16) | (h[offset + 6] << 8) | h[offset + 7];
            if (h[offset] == 'C' && h[offset + 1] == 'O' && h[offset + 2] == 'M' && h[offset + 3] == 'M')
            {
                int body = offset + 8;
                if (body + 18 > h.Length) return false;
                bitDepth = (h[body + 6] << 8) | h[body + 7];
                sampleRate = (int)Math.Round(Extended80(h, body + 8));
                return sampleRate > 0;
            }
            offset += 8 + size + (size & 1);
        }
        return false;
    }

    /// <summary>80-битное число с плавающей точкой по IEEE 754 (формат AIFF).</summary>
    private static double Extended80(byte[] b, int offset)
    {
        int exponent = ((b[offset] & 0x7F) << 8) | b[offset + 1];
        ulong mantissa = 0;
        for (int i = 0; i < 8; i++) mantissa = (mantissa << 8) | b[offset + 2 + i];
        if (exponent == 0 && mantissa == 0) return 0;
        double sign = (b[offset] & 0x80) != 0 ? -1 : 1;
        return sign * Math.ScaleB((double)mantissa, exponent - 16383 - 63);
    }

    // ─── DSD (DSF) ─────────────────────────────────────────────────────────
    private static bool IsDsf(byte[] h) => h.Length >= 64 && h[0] == 'D' && h[1] == 'S' && h[2] == 'D' && h[3] == ' ';

    private static bool ReadDsf(byte[] h, out int sampleRate, out int bitDepth, out int bitRate)
    {
        // "fmt " идёт сразу после 28-байтного заголовка DSD-контейнера
        sampleRate = 0;
        bitDepth = 1;
        bitRate = 0;
        if (h.Length < 64) return false;
        if (!(h[28] == 'f' && h[29] == 'm' && h[30] == 't' && h[31] == ' ')) return false;
        sampleRate = BitConverter.ToInt32(h, 56);
        int bits = BitConverter.ToInt32(h, 60);
        if (bits > 0) bitDepth = bits;
        return sampleRate > 0;
    }

    // ─── MPEG (MP3) ────────────────────────────────────────────────────────
    private static int Id3Size(byte[] h)
    {
        if (h.Length < 10 || h[0] != 'I' || h[1] != 'D' || h[2] != '3') return 0;
        int size = ((h[6] & 0x7F) << 21) | ((h[7] & 0x7F) << 14) | ((h[8] & 0x7F) << 7) | (h[9] & 0x7F);
        return 10 + size;
    }

    private static bool LooksLikeMpegFrame(byte[] h, int offset)
        => offset + 4 <= h.Length && h[offset] == 0xFF && (h[offset + 1] & 0xE0) == 0xE0;

    private static readonly int[][] Mpeg1Layer3Bitrates =
    {
        new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 }
    };

    private static bool ReadMpegFrame(byte[] h, int offset, out int sampleRate, out int bitDepth, out int bitRate)
    {
        sampleRate = 0;
        bitDepth = 0;
        bitRate = 0;

        // ищем синхрослово: перед кадром может быть мусор/обложка
        for (int i = offset; i + 4 <= Math.Min(h.Length, offset + HeaderSize); i++)
        {
            if (h[i] != 0xFF || (h[i + 1] & 0xE0) != 0xE0) continue;

            int version = (h[i + 1] >> 3) & 0x03;   // 3 = MPEG1, 2 = MPEG2, 0 = MPEG2.5
            int layer = (h[i + 1] >> 1) & 0x03;     // 1 = Layer III
            int bitrateIndex = (h[i + 2] >> 4) & 0x0F;
            int rateIndex = (h[i + 2] >> 2) & 0x03;
            if (version == 1 || layer == 0 || bitrateIndex == 0 || bitrateIndex == 15 || rateIndex == 3) continue;

            int[] rates = version == 3
                ? new[] { 44100, 48000, 32000 }
                : version == 2 ? new[] { 22050, 24000, 16000 } : new[] { 11025, 12000, 8000 };

            sampleRate = rates[rateIndex];
            int[] table = version == 3 || layer != 1
                ? Mpeg1Layer3Bitrates[0]
                : new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 };
            bitRate = table[bitrateIndex] * 1000;
            bitDepth = 16;
            return bitRate > 0;
        }
        return false;
    }
}
