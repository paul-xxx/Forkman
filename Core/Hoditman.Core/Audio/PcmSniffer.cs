using System;
using System.Buffers.Binary;

namespace Hoditman.Core.Audio;

/// <summary>
/// Что на самом деле лежит в буфере декодера — float или 16-битный PCM. Некоторые кодеки
/// (Samsung c2.sec.flac.decoder) объявляют float, а отдают 16 бит. У float-звука почти каждое
/// 32-битное слово — конечное число с модулем от 1e-10 до 2; пара 16-битных отсчётов так
/// выглядит редко (тихие отсчёты вроде −1 дают NaN или почти ноль).
/// </summary>
public static class PcmSniffer
{
    public enum Guess { Unknown, Pcm16, Float }

    /// <summary>Значимых слов, после которых решение можно считать окончательным.</summary>
    public const int EnoughWords = 512;

    public static Guess Inspect(ReadOnlySpan<byte> bytes, out int nonZero, out int floatLike)
    {
        nonZero = floatLike = 0;
        for (int i = 0; i + 4 <= bytes.Length; i += 4)
        {
            int bits = BinaryPrimitives.ReadInt32LittleEndian(bytes[i..]);
            if (bits == 0) continue;
            nonZero++;
            float a = Math.Abs(BitConverter.Int32BitsToSingle(bits));
            if (float.IsFinite(a) && a <= 2f && a >= 1e-10f) floatLike++;
        }
        if (nonZero == 0) return Guess.Unknown;
        if (floatLike * 2 < nonZero) return Guess.Pcm16;                          // мусор как float — хватает и тихого буфера
        if (nonZero >= 64 && floatLike >= nonZero * 0.98) return Guess.Float;
        return Guess.Unknown;
    }
}
