using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Walkman.Core.Sound.Dsee;

/// <summary>Один слой сети (типы из таблицы §4.3 отчёта `_out/dsee/DSEE_AI.md`).</summary>
public enum LayerType : byte
{
    End = 0, Convolution = 1, Celu = 2, Pooling = 3, UpSampling = 4,
    StandardizingBias1 = 5, StandardizingBias0 = 6, SetId = 7, Sync = 8,
    Delta = 9, Clip = 10, CReLU = 11, Fft = 12, LinearRegression = 13, ResDelay = 14
}

public sealed class ConvLayer
{
    public int OutChannels, Kernel, InChannels, Stride, QuantExp, WeightBits;
    public float DequantScale;              // 2^QuantExp
    public float[] Bias = Array.Empty<float>();
    public sbyte[] Weights = Array.Empty<sbyte>();   // [out][k][in]

    public float this[int o, int k, int c] => Weights[(o * Kernel + k) * InChannels + c];
}

public sealed class StandardizingLayer
{
    public float[] Mean = Array.Empty<float>();
    public float[] Scale = Array.Empty<float>();
}

public sealed class LinearRegressionLayer
{
    public int Inputs, Outputs, Elems;
    public float[] Bias = Array.Empty<float>();
    public float[] Weights = Array.Empty<float>();   // [in][elem][out] в порядке файла
}

/// <summary>Разобранная сеть: последовательность слоёв плюс служебные записи (SetId/Sync/ResDelay).</summary>
public sealed class DseeNetwork
{
    public List<object> Layers { get; } = new();
    public List<int> ConvolutionIndices { get; } = new();
    public DeltaLayerRecord? Delta { get; set; }
    public StandardizingLayer? Standardizing { get; set; }
    public LinearRegressionLayer? Regression { get; set; }
    public int ConvolutionCount => ConvolutionIndices.Count;
    public int PredictedBands => Regression?.Inputs ?? 0;
    public int BandCount => Standardizing?.Mean.Length ?? 0;
    public int ByteLength { get; init; }

    /// <summary>Прямой проход по кадрам: вход — <see cref="BandCount"/> полос одного кадра.</summary>
    public float[] Forward(ReadOnlySpan<float> bands)
    {
        int n = BandCount;
        var current = new float[n];
        for (int i = 0; i < n; i++)
            current[i] = Standardizing is null
                ? bands[i]
                : (bands[i] - Standardizing.Mean[i]) / (Standardizing.Scale[i] == 0 ? 1f : Standardizing.Scale[i]);   // Scale — это σ (10…17 дБ у уровней), делим

        int channels = n;
        float[] buffer = current;

        foreach (var layer in Layers)
        {
            switch (layer)
            {
                case ConvLayer conv:
                    buffer = ApplyConvolution(conv, buffer, channels);
                    channels = conv.OutChannels;
                    break;
                case CReLuRecord:
                    buffer = ApplyCReLu(buffer, channels);
                    channels *= 2;
                    break;
                case LinearRegressionLayer lr:
                    buffer = ApplyRegression(lr, buffer, channels);
                    channels = lr.Outputs;
                    break;
                // SetId / Sync / ResDelay / Delta / Clip в прямом проходе одного кадра участия не требуют:
                // ResDelay — обратная связь между кадрами, реализуется снаружи (см. DseeBandExtender).
            }
        }
        return buffer;
    }

    private static float[] ApplyConvolution(ConvLayer conv, float[] input, int inChannels)
    {
        int len = input.Length / inChannels;
        var output = new float[conv.OutChannels * len];
        int pad = conv.Kernel - conv.Stride;

        for (int o = 0; o < conv.OutChannels; o++)
        {
            float bias = o < conv.Bias.Length ? conv.Bias[o] : 0f;
            for (int t = 0; t < len; t++)
            {
                float acc = bias;
                for (int k = 0; k < conv.Kernel; k++)
                {
                    int src = t + k - pad / 2;
                    if (src < 0 || src >= len) continue;
                    for (int c = 0; c < inChannels; c++)
                        acc += conv.DequantScale * conv[o, k, c] * input[c * len + src];
                }
                output[o * len + t] = acc;
            }
        }
        return output;
    }

    private static float[] ApplyCReLu(float[] input, int channels)
    {
        int len = input.Length / channels;
        var output = new float[channels * 2 * len];
        for (int c = 0; c < channels; c++)
        {
            for (int t = 0; t < len; t++)
            {
                float v = input[c * len + t];
                output[c * len + t] = v > 0 ? v : 0f;
                output[(channels + c) * len + t] = v < 0 ? -v : 0f;
            }
        }
        return output;
    }

    private static float[] ApplyRegression(LinearRegressionLayer lr, float[] input, int inChannels)
    {
        // y[o] = bias[o % Inputs] + Σ_c w[c][0][o] * x[c]
        int len = input.Length / inChannels;
        float x0 = 0;
        for (int c = 0; c < inChannels; c++) x0 += input[c * len];
        var output = new float[lr.Outputs];
        for (int o = 0; o < lr.Outputs; o++) output[o] = lr.Bias.Length > 0 ? lr.Bias[o % lr.Bias.Length] : 0f;
        for (int c = 0; c < Math.Min(inChannels, lr.Inputs); c++)
        {
            float x = input[c * len];
            int wBase = c * lr.Elems;
            for (int o = 0; o < lr.Outputs; o++)
            {
                int idx = wBase + o;
                if (idx < lr.Weights.Length) output[o] += lr.Weights[idx] * x;
            }
        }
        return output;
    }
}

public sealed record CReLuRecord;
public sealed record DeltaLayerRecord(float Offset);
public sealed record SetIdRecord(int Id);
public sealed record SyncRecord(int Reference);
public sealed record ResDelayRecord(int Reference, int Frames);
public sealed record ClipRecord(float Low, float High);

/// <summary>
/// Разбор `DseeAi_ICX1293.bin` — ровно как в прошивке (dsx_init @0x113be8, get_ai_cfg @0x117334,
/// SequentialModel::init @0x11d9e8). Формат восстановлен дизассемблированием, см. `_out/dsee/DSEE_AI.md`.
/// </summary>
public sealed class DseeAiContainer
{
    public const int HeaderSize = 512;
    public const int ModelSectionOffset = 0x200;

    public IReadOnlyList<DseeNetwork> StandardModels { get; private set; } = Array.Empty<DseeNetwork>();
    public DseeNetwork? HighResModel { get; private set; }
    public int Mode { get; private set; }
    public int ChunkCount { get; private set; }
    public uint[] Dcfg { get; private set; } = Array.Empty<uint>();
    public byte[] PlainHeader { get; private set; } = Array.Empty<byte>();

    /// <summary>Деобфускация 512-байтового заголовка: XOR гаммой 64-битного LCG.</summary>
    public static byte[] Dewhiten(ReadOnlySpan<byte> data)
    {
        var result = data.ToArray();
        ulong state = 0x000163FB;
        int words = Math.Min(result.Length, HeaderSize) / 4;
        for (int k = 0; k < words; k++)
        {
            state = state * 0x41C64E6DUL + 12345UL;
            uint v = (uint)((state >> 23) & 0xFF);
            uint keystream = v * 0x01010101u;
            uint w = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(4 * k)) ^ keystream;
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4 * k), w);
        }
        return result;
    }

    public static DseeAiContainer Parse(ReadOnlySpan<byte> bin, ReadOnlySpan<byte> dcfg)
    {
        var plain = Dewhiten(bin);
        var container = new DseeAiContainer
        {
            PlainHeader = plain[..HeaderSize],
            Mode = plain[ModelSectionOffset],
            ChunkCount = plain[ModelSectionOffset + 1] != 0 ? 8 : 1,
            Dcfg = ReadDcfg(dcfg),
        };

        var models = new List<DseeNetwork>();
        int p = ModelSectionOffset + 2;
        for (int i = 0; i < container.ChunkCount; i++)
        {
            if (p + 4 > plain.Length) break;
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(p));
            p += 4;
            if (len <= 0 || p + len > plain.Length) break;
            models.Add(ParseNetwork(plain.AsSpan(p, len), len));
            p += len;
        }
        container.StandardModels = models;

        p += 16;
        if (container.Mode is 2 or 3 && p + 4 <= plain.Length)
        {
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(p));
            p += 4;
            if (len > 0 && p + len <= plain.Length)
                container.HighResModel = ParseNetwork(plain.AsSpan(p, len), len);
        }
        return container;
    }

    private static uint[] ReadDcfg(ReadOnlySpan<byte> dcfg)
    {
        int n = dcfg.Length / 4;
        var values = new uint[n];
        for (int i = 0; i < n; i++) values[i] = BinaryPrimitives.ReadUInt32LittleEndian(dcfg[(4 * i)..]);
        return values;
    }

    /// <summary>Разбор одной сети формата libnn/SequentialModel.</summary>
    public static DseeNetwork ParseNetwork(ReadOnlySpan<byte> data, int byteLength)
    {
        var net = new DseeNetwork { ByteLength = byteLength };
        int p = 0;
        if (data.Length < 6 || data[0] != 0x76 || data[1] != 0x02)
            throw new InvalidOperationException("не SequentialModel (нет магии 76 02)");
        p = 2;
        _ = BinaryPrimitives.ReadUInt32LittleEndian(data[p..]);
        p += 4;

        while (p < data.Length)
        {
            var type = (LayerType)data[p++];
            if (type == LayerType.End) break;
            switch (type)
            {
                case LayerType.Convolution:
                {
                    var conv = new ConvLayer
                    {
                        OutChannels = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]),
                        Kernel = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 2)..]),
                        InChannels = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 4)..]),
                    };
                    int flags = data[p + 6];
                    conv.Stride = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 7)..]);
                    uint f = BinaryPrimitives.ReadUInt32LittleEndian(data[(p + 9)..]);
                    conv.QuantExp = (sbyte)data[p + 13];
                    uint h = BinaryPrimitives.ReadUInt32LittleEndian(data[(p + 14)..]);
                    conv.WeightBits = data[p + 18];
                    conv.DequantScale = MathF.Pow(2f, conv.QuantExp);
                    p += 19;

                    conv.Bias = new float[conv.OutChannels];
                    for (int i = 0; i < conv.Bias.Length; i++)
                    {
                        conv.Bias[i] = BinaryPrimitives.ReadSingleLittleEndian(data[p..]);
                        p += 4;
                    }
                    p += 1; // J

                    int expected = conv.OutChannels * conv.Kernel * conv.InChannels;
                    int available = Math.Max(0, (int)h - conv.OutChannels * 4 - 2);
                    int count = expected > 0 && Math.Abs(available - expected) <= 4 ? expected : available;
                    if (p + count > data.Length) count = data.Length - p;
                    conv.Weights = new sbyte[count];
                    for (int i = 0; i < count; i++) conv.Weights[i] = unchecked((sbyte)data[p + i]);
                    p += count;

                    _ = flags;
                    _ = f;
                    net.Layers.Add(conv);
                    net.ConvolutionIndices.Add(net.Layers.Count - 1);
                    break;
                }
                case LayerType.StandardizingBias1:
                case LayerType.StandardizingBias0:
                {
                    int n = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
                    p += 2;
                    var st = new StandardizingLayer { Mean = new float[n], Scale = new float[n] };
                    for (int i = 0; i < n; i++) { st.Mean[i] = BinaryPrimitives.ReadSingleLittleEndian(data[p..]); p += 4; }
                    for (int i = 0; i < n; i++) { st.Scale[i] = BinaryPrimitives.ReadSingleLittleEndian(data[p..]); p += 4; }
                    net.Layers.Add(st);
                    net.Standardizing ??= st;
                    break;
                }
                case LayerType.LinearRegression:
                {
                    _ = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);          // idA
                    _ = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 2)..]);    // idB
                    uint h = BinaryPrimitives.ReadUInt32LittleEndian(data[(p + 4)..]);
                    var lr = new LinearRegressionLayer
                    {
                        Inputs = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 8)..]),
                        Elems = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 10)..]),
                        Outputs = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 12)..]),
                    };
                    p += 14;
                    lr.Bias = new float[lr.Inputs];
                    for (int i = 0; i < lr.Bias.Length; i++) { lr.Bias[i] = BinaryPrimitives.ReadSingleLittleEndian(data[p..]); p += 4; }
                    int weightCount = lr.Inputs * Math.Max(1, lr.Elems) * lr.Outputs;
                    lr.Weights = new float[Math.Min(weightCount, (data.Length - p) / 4)];
                    for (int i = 0; i < lr.Weights.Length; i++) { lr.Weights[i] = BinaryPrimitives.ReadSingleLittleEndian(data[p..]); p += 4; }
                    _ = h;
                    net.Layers.Add(lr);
                    net.Regression = lr;
                    break;
                }
                case LayerType.SetId:
                    net.Layers.Add(new SetIdRecord(BinaryPrimitives.ReadUInt16LittleEndian(data[p..])));
                    p += 2;
                    break;
                case LayerType.Sync:
                    net.Layers.Add(new SyncRecord(BinaryPrimitives.ReadUInt16LittleEndian(data[p..])));
                    p += 2;
                    break;
                case LayerType.ResDelay:
                {
                    int reference = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
                    int frames = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(p + 2)..]);
                    net.Layers.Add(new ResDelayRecord(reference, frames));
                    p += 6;
                    break;
                }
                case LayerType.Delta:
                    net.Layers.Add(new DeltaLayerRecord(BinaryPrimitives.ReadSingleLittleEndian(data[p..])));
                    net.Delta ??= new DeltaLayerRecord(BinaryPrimitives.ReadSingleLittleEndian(data[p..]));
                    p += 4;
                    break;
                case LayerType.Clip:
                {
                    float lo = BinaryPrimitives.ReadSingleLittleEndian(data[p..]);
                    float hi = BinaryPrimitives.ReadSingleLittleEndian(data[(p + 4)..]);
                    net.Layers.Add(new ClipRecord(lo, hi));
                    p += 8;
                    break;
                }
                case LayerType.CReLU:
                    net.Layers.Add(new CReLuRecord());
                    break;
                case LayerType.Celu:
                    net.Layers.Add(new CReLuRecord());
                    break;
                case LayerType.Pooling:
                    p += 2 + 4 + 1;
                    break;
                case LayerType.UpSampling:
                    p += 2;
                    break;
                case LayerType.Fft:
                    p += 12;
                    break;
                default:
                    // неизвестный тип — дальше разбирать нельзя, но то, что уже прочитано, валидно
                    return net;
            }
        }
        return net;
    }
}
