using System;
using System.IO;
using Walkman.Core.Audio;

namespace Walkman.Player.Droid.Audio;

/// <summary>
/// DSD (DSF и DSDIFF/DFF) своими руками: 1-битный поток → PCM.
/// Android такие файлы не открывает вообще, а Windows-плеер играл их через ffmpeg — значит,
/// без своего декодера тут была бы потеря функции. Схема: биты (±1) → FIR-децимация
/// (полифазный фильтр низких частот, срез ≈ 40 кГц) → выравнивание АЧХ → коррекция наклона.
/// DSD64 → 88,2 кГц, DSD128/256 → 176,4 кГц. Чистый System.IO: проверяется автотестом на ПК.
/// </summary>
public sealed class DsdDecoder : IAudioDecoder
{
    private readonly Stream _stream;
    private readonly bool _lsbFirst;
    private readonly int _channels;
    private readonly int _blockBytes;      // байт на канал в блоке (DSF: из заголовка, DFF: 4096)
    private readonly int _outRate;
    private readonly int _dsdRate;
    private readonly int _decimation;      // сколько бит на один отсчёт PCM
    private readonly long _totalSamplesPerChannel;   // в битах
    private readonly long _dataStart;
    private readonly long _dataLength;

    private readonly float[] _fir;         // коэффициенты полифазного фильтра
    private readonly double[] _history;    // история входных ±1 (на канал)
    private int _historyPos;
    private long _bitsDone;                // бит, уже прочитанных с начала данных (в канал)
    private bool _eof;

    private readonly Biquad _compensate;   // выравнивание завала FIR в верхней части диапазона
    private readonly Biquad _lowpass;      // добить остатки шума формирования над слышимым
    private double _lc1, _lc2, _rc1, _rc2;

    public int SampleRate => _outRate;
    public int Channels => _channels;
    public int BitDepth => 1;
    public double DurationSeconds => _dsdRate > 0 ? _totalSamplesPerChannel / (double)_dsdRate : 0;
    public bool Seekable => _stream.CanSeek;
    public string CodecName => _lsbFirst ? "dsd_lsbf" : "dsd_msbf";

    private DsdDecoder(Stream stream, bool lsbFirst, int channels, int dsdRate, long totalBits, int blockBytes,
        long dataStart, long dataLength)
    {
        _stream = stream;
        _lsbFirst = lsbFirst;
        _channels = Math.Max(1, channels);
        _dsdRate = dsdRate;
        _totalSamplesPerChannel = totalBits;
        _blockBytes = blockBytes > 0 ? blockBytes : 4096;
        _dataStart = dataStart;
        _dataLength = dataLength;

        // децимация: DSD64 → 88,2 кГц (32), DSD128 → 176,4 (32), DSD256 → 176,4 (64)
        _decimation = dsdRate >= 11_000_000 ? 64 : 32;
        _outRate = dsdRate / _decimation;

        // FIR: длина 4·R (минимум 64), срез чуть выше 20 кГц с запасом до 0,45 выхода
        int taps = Math.Max(64, _decimation * 4);
        double cutoff = 40_000.0 / _dsdRate;      // нормированная частота среза (цикл/отсчёт DSD)
        _fir = DesignLowPass(taps, cutoff);

        _history = new double[taps * _channels];
        _historyPos = 0;

        _compensate = FilterDesign.HighShelf(_outRate, 16_000, 0.7, 3.5);
        _lowpass = FilterDesign.LowPass(_outRate, Math.Min(30_000, _outRate * 0.42), 0.707);

        try { _stream.Position = _dataStart; }
        catch (Exception) { }
    }

    /// <summary>Окно Блэкмана × sinc — простой и предсказуемый фильтр без внешних библиотек.</summary>
    private static float[] DesignLowPass(int taps, double cutoff)
    {
        var h = new float[taps];
        double sum = 0;
        double mid = (taps - 1) / 2.0;
        for (int i = 0; i < taps; i++)
        {
            double n = i - mid;
            double sinc = n == 0 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * n) / (Math.PI * n);
            double window = 0.42 - 0.5 * Math.Cos(2 * Math.PI * i / (taps - 1)) + 0.08 * Math.Cos(4 * Math.PI * i / (taps - 1));
            h[i] = (float)(sinc * window);
            sum += h[i];
        }
        if (Math.Abs(sum) > 1e-12)
            for (int i = 0; i < taps; i++) h[i] = (float)(h[i] / sum);
        return h;
    }

    public static bool Supports(byte[] head)
    {
        if (head.Length >= 4 && head[0] == 'D' && head[1] == 'S' && head[2] == 'D' && head[3] == ' ') return true;
        return head.Length >= 4 && head[0] == 'F' && head[1] == 'R' && head[2] == 'M' && head[3] == '8';
    }

    public static DsdDecoder Open(Stream stream)
    {
        var head = new byte[4];
        int got = 0;
        while (got < 4)
        {
            int n = stream.Read(head, got, 4 - got);
            if (n <= 0) throw new EndOfStreamException();
            got += n;
        }
        if (head[0] == 'D' && head[1] == 'S' && head[2] == 'D' && head[3] == ' ') return ParseDsf(stream);
        if (head[0] == 'F' && head[1] == 'R' && head[2] == 'M' && head[3] == '8') return ParseDff(stream);
        throw new InvalidOperationException("не DSF и не DFF");
    }

    // ─── DSF ────────────────────────────────────────────────────────────────
    private static DsdDecoder ParseDsf(Stream s)
    {
        var header = new byte[92];
        header[0] = (byte)'D'; header[1] = (byte)'S'; header[2] = (byte)'D'; header[3] = (byte)' ';
        ReadFully(s, header, 4, 88);

        long totalSize = ReadUInt64Le(header, 12);
        int channels = (int)ReadUInt32Le(header, 52);
        int rate = (int)ReadUInt32Le(header, 56);
        long sampleCount = ReadUInt64Le(header, 64);
        int blockSize = (int)ReadUInt32Le(header, 72);

        long dataStart = 92;
        long dataLength = ReadUInt64Le(header, 84);
        if (dataLength <= 0 || dataLength > totalSize - 92) dataLength = totalSize > 92 ? totalSize - 92 : 0;
        if (sampleCount <= 0 && rate > 0 && dataLength > 0)
            sampleCount = dataLength * 8 / Math.Max(1, channels);

        return new DsdDecoder(s, lsbFirst: true, channels, rate, sampleCount, blockSize > 0 ? blockSize : 4096,
            dataStart, dataLength);
    }

    // ─── DSDIFF (DFF) ───────────────────────────────────────────────────────
    private static DsdDecoder ParseDff(Stream s)
    {
        var buf = new byte[12];
        ReadFully(s, buf, 0, 12);        // FRM8 + size + 'DSD '
        int channels = 2;
        int rate = 2_822_400;
        long dataStart = -1, dataLength = 0;

        var chunk = new byte[12];
        while (ReadFully(s, chunk, 0, 12))
        {
            string id = System.Text.Encoding.ASCII.GetString(chunk, 0, 4);
            long size = ReadUInt64Be(chunk, 4);
            if (id == "PROP")
            {
                long propEnd = s.Position + size;
                var sub = new byte[12];
                while (s.Position + 12 <= propEnd && ReadFully(s, sub, 0, 12))
                {
                    string sid = System.Text.Encoding.ASCII.GetString(sub, 0, 4);
                    long ssize = ReadUInt64Be(sub, 4);
                    if (sid == "SND ")
                    {
                        // внутри — свои под-блоки (FS, CHNL, CMPR)
                        continue;
                    }
                    if (sid == "FS  ")
                    {
                        var val = new byte[4];
                        ReadFully(s, val, 0, 4);
                        rate = (int)ReadUInt32Be(val, 0);
                        if (ssize > 4) s.Position += ssize - 4 + (ssize % 2);
                    }
                    else if (sid == "CHNL")
                    {
                        var val = new byte[Math.Min(ssize, 64)];
                        ReadFully(s, val, 0, val.Length);
                        channels = (val[0] << 8) | val[1];
                        if (ssize > val.Length) s.Position += ssize - val.Length + (ssize % 2);
                    }
                    else
                    {
                        s.Position += ssize + (ssize % 2);
                    }
                }
                s.Position = Math.Min(s.Length, propEnd);
            }
            else if (id == "DSD ")
            {
                dataStart = s.Position;
                dataLength = size;
                break;
            }
            else
            {
                s.Position += size + (size % 2);
            }
            if (s.Position >= s.Length) break;
        }

        if (dataStart < 0) throw new InvalidOperationException("DFF: нет блока DSD");
        long bits = dataLength * 8 / Math.Max(1, channels);
        return new DsdDecoder(s, lsbFirst: false, channels, rate, bits, 4096, dataStart, dataLength);
    }

    // ─── чтение и децимация ─────────────────────────────────────────────────
    public int Read(float[] buffer, int frames)
    {
        if (_eof || _bitsDone >= _totalSamplesPerChannel) return 0;

        int taps = _fir.Length;
        int produced = 0;
        int blockBytes = Math.Max(1, _blockBytes);
        var channelData = new byte[blockBytes * _channels];
        var pooled = new float[frames * 2];

        while (produced < frames && !_eof)
        {
            int got = ReadUpTo(_stream, channelData, channelData.Length);
            if (got <= 0) { _eof = true; break; }
            int perChannel = got / _channels;
            if (perChannel <= 0) { _eof = true; break; }

            for (int i = 0; i < perChannel && produced < frames; i++)
            {
                for (int ch = 0; ch < _channels; ch++)
                {
                    byte b = channelData[ch * perChannel + i];
                    for (int bit = 0; bit < 8; bit++)
                    {
                        int index = _lsbFirst ? bit : 7 - bit;
                        double sample = ((b >> index) & 1) != 0 ? 1.0 : -1.0;
                        PushHistory(ch, sample);
                        _bitsDone++;
                        if (_bitsDone % _decimation != 0) continue;
                        if (produced >= frames) break;

                        double value = Convolve(ch);
                        float filtered = (float)value;
                        if (_channels == 1)
                        {
                            filtered = PostFilterMono(filtered, ref _lc1, ref _lc2);
                            pooled[produced * 2] = filtered;
                            pooled[produced * 2 + 1] = filtered;
                            if (ch == _channels - 1) produced++;
                        }
                        else if (ch == 0)
                        {
                            pooled[produced * 2] = PostFilterMono(filtered, ref _lc1, ref _lc2);
                        }
                        else
                        {
                            pooled[produced * 2 + 1] = PostFilterMono(filtered, ref _rc1, ref _rc2);
                            if (ch == _channels - 1) produced++;
                        }
                    }
                }
                if (_bitsDone >= _totalSamplesPerChannel && _totalSamplesPerChannel > 0) _eof = true;
                if (produced >= frames) break;
            }
        }

        if (produced > 0) Array.Copy(pooled, buffer, produced * 2);
        return produced;
    }

    private void PushHistory(int channel, double sample)
    {
        _history[_historyPos * _channels + channel] = sample;
        // позиция сдвигается, когда записан последний канал
        if (channel == _channels - 1) _historyPos = (_historyPos + 1) % _fir.Length;
    }

    /// <summary>Свёртка с историей: полифазный фильтр, шаг децимации уже учтён сдвигом истории.</summary>
    private double Convolve(int channel)
    {
        int taps = _fir.Length;
        double sum = 0;
        int pos = _historyPos;                 // самая старая позиция кольца
        for (int k = 0; k < taps; k++)
        {
            double x = _history[pos * _channels + channel];
            sum += x * _fir[k];
            pos++;
            if (pos == taps) pos = 0;
        }
        return sum;
    }

    /// <summary>Выравнивание АЧХ после FIR + чистка остатков шума формирования.</summary>
    private float PostFilterMono(float value, ref double c1, ref double c2)
    {
        double v = value;
        v = _compensate.Process((float)v);
        v = _lowpass.Process((float)v);
        c1 = c2;
        c2 = v;
        return (float)v;
    }

    public bool Seek(double seconds)
    {
        if (!_stream.CanSeek) return false;
        try
        {
            long bits = (long)Math.Clamp(seconds * _dsdRate, 0, Math.Max(0, _totalSamplesPerChannel - 1));
            long bytesPerChannel = bits / 8 / _blockBytes * _blockBytes;
            long offset = bytesPerChannel * _channels;
            if (offset > _dataLength) offset = 0;
            _stream.Position = _dataStart + offset;
            Array.Clear(_history, 0, _history.Length);
            _historyPos = 0;
            _compensate.Reset();
            _lowpass.Reset();
            _bitsDone = bytesPerChannel * 8;
            _eof = false;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose() => _stream.Dispose();

    // ─── байтовые помощники ─────────────────────────────────────────────────
    private static bool ReadFully(Stream s, byte[] buffer, int offset, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buffer, offset + read, count - read);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    private static int ReadUpTo(Stream s, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buffer, read, count - read);
            if (n <= 0) break;
            read += n;
        }
        return read;
    }

    private static uint ReadUInt32Le(byte[] b, int o) => (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));

    private static long ReadUInt64Le(byte[] b, int o) => (long)ReadUInt32Le(b, o) | ((long)ReadUInt32Le(b, o + 4) << 32);

    private static uint ReadUInt32Be(byte[] b, int o) => (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);

    private static long ReadUInt64Be(byte[] b, int o) => ((long)ReadUInt32Be(b, o) << 32) | ReadUInt32Be(b, o + 4);
}
