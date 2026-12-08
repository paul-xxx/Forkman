using System;
using System.IO;

namespace Walkman.Player.Droid.Audio;

/// <summary>
/// WAV (RIFF) и AIFF/AIFC своими руками: MediaExtractor открывает WAV, но хуже сохраняет
/// разрядность и не открывает AIFF; к тому же здесь важна точность — плеер показывает
/// «WAV 192 кГц / 24 бит» и выбирает по этим данным кассету.
/// Поддержано: PCM 8/16/24/32 бита, float 32/64, WAVE_FORMAT_EXTENSIBLE,
/// AIFF ('NONE'/'twos' — big-endian, 'sowt' — little-endian, 'fl32'/'FL32' — float).
/// Чистый System.IO — без Android, поэтому проверяется автотестом на ПК.
/// </summary>
public sealed class PcmFileDecoder : IAudioDecoder
{
    private readonly Stream _stream;
    private long _dataStart;
    private long _dataLength;
    private readonly int _bytesPerSample;
    private readonly int _channels;
    private readonly int _frameBytes;
    private bool _isFloat;
    private bool _bigEndian;
    private bool _unsigned8;
    private readonly string _codecName;
    private readonly string _kind;

    private long _framePos;
    private byte[] _buffer = new byte[64 * 1024];

    public int SampleRate { get; }
    public int Channels => _channels;
    public int BitDepth { get; }
    public double DurationSeconds => SampleRate > 0 ? _framesTotal / (double)SampleRate : 0;
    public bool Seekable => _stream.CanSeek;
    public string CodecName => _codecName;
    public long FramesTotal { get; private set; }
    private long _framesTotal => FramesTotal;
    public string Container => _kind;

    public static bool Supports(byte[] head) => IsWav(head) || IsAiff(head);

    private static bool IsWav(byte[] h) => h.Length >= 12 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F'
                                           && h[8] == 'W' && h[9] == 'A' && h[10] == 'V' && h[11] == 'E';

    private static bool IsAiff(byte[] h)
        => h.Length >= 12 && h[0] == 'F' && h[1] == 'O' && h[2] == 'R' && h[3] == 'M'
           && ((h[8] == 'A' && h[9] == 'I' && h[10] == 'F' && h[11] == 'F')
               || (h[8] == 'A' && h[9] == 'I' && h[10] == 'F' && h[11] == 'C'));

    public PcmFileDecoder(Stream stream)
    {
        _stream = stream;
        var head = new byte[12];
        ReadExactly(_stream, head, 12);
        if (IsWav(head)) { _kind = "WAV"; ParseWav(); }
        else if (IsAiff(head)) { _kind = "AIFF"; ParseAiff(head[11] == 'C'); }
        else throw new InvalidOperationException("это не WAV и не AIFF");

        SampleRate = _sampleRate;
        BitDepth = _bitDepth;
        _bytesPerSample = _bitDepth / 8;
        _channels = _channelCount;
        _frameBytes = _bytesPerSample * _channels;
        _codecName = _codec;
        FramesTotal = _frames;
    }

    private int _sampleRate;
    private int _channelCount;
    private int _bitDepth;
    private long _frames;
    private string _codec = "";

    // ─── WAV ─────────────────────────────────────────────────────────────────
    private void ParseWav()
    {
        int format = 0, bits = 0, channels = 0, rate = 0;
        long dataStart = -1, dataLength = 0;
        var chunk = new byte[8];
        while (true)
        {
            if (!TryReadExactly(_stream, chunk, 8)) break;
            string id = System.Text.Encoding.ASCII.GetString(chunk, 0, 4);
            long size = BitConverter.ToUInt32(chunk, 4);
            long next = _stream.Position + size + (size % 2);
            if (id == "fmt ")
            {
                var fmt = new byte[Math.Min(size, 64)];
                ReadExactly(_stream, fmt, fmt.Length);
                format = BitConverter.ToUInt16(fmt, 0);
                channels = BitConverter.ToUInt16(fmt, 2);
                rate = (int)BitConverter.ToUInt32(fmt, 4);
                bits = BitConverter.ToUInt16(fmt, 14);
                if (format == 0xFFFE && fmt.Length >= 26)
                    format = BitConverter.ToUInt16(fmt, 24);      // subformat GUID
            }
            else if (id == "data")
            {
                dataStart = _stream.Position;
                dataLength = size;
            }
            if (dataStart >= 0 && format != 0) break;
            if (next <= _stream.Position) break;
            _stream.Position = next;
        }

        if (dataStart < 0 || format == 0)
            throw new InvalidOperationException("WAV: нет блоков fmt/data");

        _isFloat = format == 3;
        _bigEndian = false;
        _unsigned8 = !_isFloat && bits == 8;
        _sampleRate = rate > 0 ? rate : 44_100;
        _channelCount = Math.Max(1, channels);
        _bitDepth = bits > 0 ? bits : 16;
        _codec = _isFloat
            ? (_bitDepth == 64 ? "pcm_f64le" : "pcm_f32le")
            : _bitDepth switch { 8 => "pcm_u8", 24 => "pcm_s24le", 32 => "pcm_s32le", _ => "pcm_s16le" };

        long total = dataLength > 0 ? dataLength : _stream.Length - dataStart;
        if ((_stream.Length > dataStart) && (dataLength <= 0 || dataLength > _stream.Length - dataStart))
            total = _stream.Length - dataStart;
        _frames = (_bytesPerSampleOf(_bitDepth) * _channelCount) > 0
            ? total / (_bytesPerSampleOf(_bitDepth) * _channelCount)
            : 0;
        _dataStart = dataStart;
        _dataLength = total;
    }

    private static int _bytesPerSampleOf(int bits) => Math.Max(1, bits / 8);

    // ─── AIFF ────────────────────────────────────────────────────────────────
    private void ParseAiff(bool aifc)
    {
        int channels = 0, bits = 0, rate = 0;
        long frames = 0;
        string compression = "NONE";
        long dataStart = -1, dataLength = 0;

        var chunk = new byte[8];
        while (true)
        {
            if (!TryReadExactly(_stream, chunk, 8)) break;
            string id = System.Text.Encoding.ASCII.GetString(chunk, 0, 4);
            long size = (chunk[4] << 24) | (chunk[5] << 16) | (chunk[6] << 8) | chunk[7];
            long next = _stream.Position + size + (size % 2);
            if (id == "COMM")
            {
                var comm = new byte[Math.Min(size, 64)];
                ReadExactly(_stream, comm, comm.Length);
                channels = (comm[0] << 8) | comm[1];
                frames = ((long)comm[2] << 24) | ((long)comm[3] << 16) | ((long)comm[4] << 8) | comm[5];
                bits = (comm[6] << 8) | comm[7];
                rate = (int)Math.Round(ReadExtended80(comm, 8));
                if (aifc && comm.Length >= 22)
                    compression = System.Text.Encoding.ASCII.GetString(comm, 18, 4);
            }
            else if (id == "SSND")
            {
                var ssnd = new byte[8];
                ReadExactly(_stream, ssnd, 8);
                long offset = ((long)ssnd[0] << 24) | ((long)ssnd[1] << 16) | ((long)ssnd[2] << 8) | ssnd[3];
                dataStart = _stream.Position + offset;
                dataLength = size - 8 - offset;
            }
            if (dataStart >= 0 && channels > 0) break;
            if (next <= _stream.Position) break;
            _stream.Position = next;
        }

        if (dataStart < 0 || channels == 0)
            throw new InvalidOperationException("AIFF: нет блоков COMM/SSND");

        _sampleRate = rate > 0 ? rate : 44_100;
        _channelCount = channels;
        _bitDepth = bits > 0 ? bits : 16;
        switch (compression)
        {
            case "fl32":
            case "FL32":
                _isFloat = true; _bigEndian = true; _bitDepth = 32;
                break;
            case "fl64":
            case "FL64":
                _isFloat = true; _bigEndian = true; _bitDepth = 64;
                break;
            case "sowt":
                _isFloat = false; _bigEndian = false; _unsigned8 = false;
                break;
            default:                    // 'NONE', 'twos', 'raw ' — big-endian PCM
                _isFloat = false; _bigEndian = true; _unsigned8 = compression == "raw " && _bitDepth == 8;
                break;
        }
        _codec = _isFloat
            ? (_bigEndian ? "pcm_f32be" : "pcm_f32le")
            : (_bigEndian ? $"pcm_s{_bitDepth}be" : $"pcm_s{_bitDepth}le");

        long declared = frames;
        long bytesPerFrame = _bytesPerSampleOf(_bitDepth) * _channelCount;
        long fromBytes = bytesPerFrame > 0 ? dataLength / bytesPerFrame : 0;
        _frames = declared > 0 && fromBytes > 0 ? Math.Min(declared, fromBytes) : Math.Max(declared, fromBytes);
        _dataStart = dataStart;
        _dataLength = dataLength;
    }

    /// <summary>80-битное extended-число IEEE — им в AIFF записана частота дискретизации.</summary>
    private static double ReadExtended80(byte[] b, int offset)
    {
        int exponent = ((b[offset] & 0x7F) << 8) | b[offset + 1];
        long mantissa = 0;
        for (int i = 0; i < 8; i++) mantissa = (mantissa << 8) | b[offset + 2 + i];
        if (exponent == 0 && mantissa == 0) return 0;
        bool negative = (b[offset] & 0x80) != 0;
        double value = mantissa * Math.Pow(2, exponent - 16383 - 63);
        return negative ? -value : value;
    }

    // ─── чтение ──────────────────────────────────────────────────────────────
    public int Read(float[] buffer, int frames)
    {
        if (_framePos * _frameBytes >= _dataLength) return 0;
        int want = frames;
        long maxFrames = (_dataLength - _framePos * _frameBytes) / _frameBytes;
        if (want > maxFrames) want = (int)maxFrames;
        if (want <= 0) return 0;

        int need = want * _frameBytes;
        if (_buffer.Length < need) _buffer = new byte[need];
        SeekTo(_framePos);
        int got = ReadUpTo(_stream, _buffer, need);
        int readFrames = got / _frameBytes;
        if (readFrames <= 0) return 0;

        for (int f = 0; f < readFrames; f++)
        {
            long baseIndex = (long)f * _frameBytes;
            float l = ReadSample(baseIndex, 0);
            float r = _channelCount >= 2 ? ReadSample(baseIndex, 1) : l;
            buffer[f * 2] = l;
            buffer[f * 2 + 1] = r;
        }
        _framePos += readFrames;
        return readFrames;
    }

    private float ReadSample(long baseIndex, int channel)
    {
        int at = (int)(baseIndex + (long)channel * _bytesPerSample);
        if (_isFloat)
        {
            if (_bitDepth == 32)
            {
                var span = new ReadOnlySpan<byte>(_buffer, at, 4);
                return _bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(span)
                                  : System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(span);
            }
            var span64 = new ReadOnlySpan<byte>(_buffer, at, 8);
            return (float)(_bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadDoubleBigEndian(span64)
                                      : System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(span64));
        }
        switch (_bitDepth)
        {
            case 8:
                return _unsigned8 ? (_buffer[at] - 128) / 128f : (sbyte)_buffer[at] / 128f;
            case 16:
            {
                var span = new ReadOnlySpan<byte>(_buffer, at, 2);
                short v = _bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(span)
                                     : System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(span);
                return v / 32768f;
            }
            case 24:
            {
                int b0 = _buffer[at], b1 = _buffer[at + 1], b2 = _buffer[at + 2];
                int v = _bigEndian ? (b0 << 16) | (b1 << 8) | b2 : (b2 << 16) | (b1 << 8) | b0;
                if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                return v / 8388608f;
            }
            case 32:
            {
                var span = new ReadOnlySpan<byte>(_buffer, at, 4);
                int v = _bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(span)
                                   : System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(span);
                return (float)(v / 2147483648.0);
            }
            default:
                return 0f;
        }
    }

    private void SeekTo(long frame)
    {
        long pos = _dataStart + frame * _frameBytes;
        if (_stream.Position != pos) _stream.Position = pos;
    }

    public bool Seek(double seconds)
    {
        long frame = (long)Math.Clamp(seconds * SampleRate, 0, Math.Max(0, _framesTotal - 1));
        _framePos = frame;
        try { SeekTo(frame); return true; }
        catch (Exception) { return false; }
    }

    public double PositionSeconds => SampleRate > 0 ? _framePos / (double)SampleRate : 0;

    public void Dispose() => _stream.Dispose();

    // ─── мелкие помощники ────────────────────────────────────────────────────
    private static void ReadExactly(Stream s, byte[] buffer, int count)
    {
        if (!TryReadExactly(s, buffer, count)) throw new EndOfStreamException();
    }

    private static bool TryReadExactly(Stream s, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buffer, read, count - read);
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
}
