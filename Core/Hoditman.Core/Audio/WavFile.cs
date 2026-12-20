using System;
using System.Buffers.Binary;
using System.IO;

namespace Hoditman.Core.Audio;

/// <summary>Чтение и запись WAV (PCM 16/24/32 бит и float32). Платформенно-нейтрально.</summary>
public static class WavFile
{
    public sealed class Audio
    {
        public int SampleRate { get; init; } = 48_000;
        public int Channels { get; init; } = 2;
        /// <summary>Интерливед float в диапазоне −1…+1.</summary>
        public float[] Samples { get; set; } = Array.Empty<float>();
        public int Frames => Channels == 0 ? 0 : Samples.Length / Channels;
        public double Seconds => SampleRate == 0 ? 0 : Frames / (double)SampleRate;
    }

    public static Audio Read(string path)
    {
        using var fs = File.OpenRead(path);
        using var reader = new BinaryReader(fs);

        if (new string(reader.ReadChars(4)) != "RIFF") throw new InvalidDataException("не RIFF");
        reader.ReadUInt32();
        if (new string(reader.ReadChars(4)) != "WAVE") throw new InvalidDataException("не WAVE");

        int channels = 2, sampleRate = 48_000, bits = 16, format = 1;
        byte[]? data = null;

        while (fs.Position + 8 <= fs.Length)
        {
            string id = new(reader.ReadChars(4));
            uint size = reader.ReadUInt32();
            long next = fs.Position + size + (size % 2);
            if (id == "fmt ")
            {
                format = reader.ReadUInt16();
                channels = reader.ReadUInt16();
                sampleRate = (int)reader.ReadUInt32();
                reader.ReadUInt32();
                reader.ReadUInt16();
                bits = reader.ReadUInt16();
                if (size > 16) fs.Position += (long)size - 16;
            }
            else if (id == "data")
            {
                data = reader.ReadBytes((int)Math.Min(size, (uint)(fs.Length - fs.Position)));
            }
            if (fs.Position < next) fs.Position = next;
        }

        if (data is null) throw new InvalidDataException("нет чанка data");

        float[] samples;
        if (format == 3 && bits == 32)
        {
            int n = data.Length / 4;
            samples = new float[n];
            for (int i = 0; i < n; i++) samples[i] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(4 * i));
        }
        else if (bits == 16)
        {
            int n = data.Length / 2;
            samples = new float[n];
            for (int i = 0; i < n; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(2 * i)) / 32768f;
        }
        else if (bits == 24)
        {
            int n = data.Length / 3;
            samples = new float[n];
            for (int i = 0; i < n; i++)
            {
                int b0 = data[3 * i], b1 = data[3 * i + 1], b2 = data[3 * i + 2];
                int v = (b2 << 16) | (b1 << 8) | b0;
                if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                samples[i] = v / 8388608f;
            }
        }
        else if (bits == 32)
        {
            int n = data.Length / 4;
            samples = new float[n];
            for (int i = 0; i < n; i++) samples[i] = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4 * i)) / 2147483648f;
        }
        else throw new InvalidDataException($"неизвестный формат WAV: format={format} bits={bits}");

        return new Audio { SampleRate = sampleRate, Channels = channels, Samples = samples };
    }

    public static void Write(string path, Audio audio, int bits = 16)
    {
        using var fs = File.Create(path);
        using var writer = new BinaryWriter(fs);

        int bytesPerSample = bits / 8;
        int dataBytes = audio.Samples.Length * bytesPerSample;

        writer.Write("RIFF"u8.ToArray());
        writer.Write((uint)(36 + dataBytes));
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16u);
        writer.Write((ushort)1);
        writer.Write((ushort)audio.Channels);
        writer.Write((uint)audio.SampleRate);
        writer.Write((uint)(audio.SampleRate * audio.Channels * bytesPerSample));
        writer.Write((ushort)(audio.Channels * bytesPerSample));
        writer.Write((ushort)bits);
        writer.Write("data"u8.ToArray());
        writer.Write((uint)dataBytes);

        var buf = new byte[dataBytes];
        for (int i = 0; i < audio.Samples.Length; i++)
        {
            float v = Math.Clamp(audio.Samples[i], -1f, 1f);
            if (bits == 16) BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(2 * i), (short)MathF.Round(v * 32767f));
            else BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4 * i), (int)MathF.Round(v * 2147483647f));
        }
        writer.Write(buf);
    }
}
