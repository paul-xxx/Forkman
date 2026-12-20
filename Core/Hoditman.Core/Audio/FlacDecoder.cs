using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;

namespace Hoditman.Core.Audio;

/// <summary>
/// Свой декодер FLAC. Системные на Android получают файл кусками и теряют конец трека (Samsung — до
/// десятых долей секунды), поэтому альбомы без пауз с ними не сшить. Этот отдаёт все отсчёты до
/// последнего и перематывает точно. Формат — RFC 9639; до 24 бит (32-битные файлы редки, их отклоняем).
/// </summary>
public sealed class FlacDecoder : IDisposable
{
    private readonly Stream _stream;
    private byte[] _buffer = new byte[128 * 1024];
    private int _keep = -1;                        // с этого байта буфер нужен целиком: идёт кадр, в конце его сумма
    private int _pos, _len;                        // место в буфере
    private ulong _cache;                          // биты наперёд, старшие — первые
    private int _bits, _past;                      // сколько их; сколько нулей дописано за концом файла
    private readonly long _firstFrame;
    private readonly int _minBlock, _maxBlock;

    private readonly int[][] _channels;
    private readonly int[] _coefficients = new int[32];
    private int _blockSize, _blockAt;              // раскодированный блок и сколько из него отдано
    private long _blockStart;                      // номер первого отсчёта блока
    private long _position;                        // номер следующего отсчёта на выдачу

    public int SampleRate { get; }
    public int Channels { get; }
    public int BitDepth { get; }
    /// <summary>Отсчётов в файле (0 — в заголовке не указано).</summary>
    public long TotalFrames { get; }
    /// <summary>Контрольная сумма исходного звука из заголовка (нули — не записана).</summary>
    public byte[] Md5 { get; }

    /// <summary>Отсчёты последнего блока — для сверки с <see cref="Md5"/>.</summary>
    internal int[][] Samples => _channels;

    public FlacDecoder(Stream stream)
    {
        _stream = stream;
        stream.Position = 0;
        // перед fLaC некоторые программы пишут тег ID3
        var head = new byte[10];
        stream.ReadExactly(head, 0, 10);
        long start = 0;
        if (head[0] == 'I' && head[1] == 'D' && head[2] == '3')
            start = 10 + ((head[6] & 127) << 21 | (head[7] & 127) << 14 | (head[8] & 127) << 7 | head[9] & 127);
        Jump(start);
        if (Bits(32) != 0x664C6143) throw new InvalidDataException("не FLAC");

        byte[]? md5 = null;
        for (bool last = false; !last;)
        {
            last = Bits(1) == 1;
            int type = (int)Bits(7), length = (int)Bits(24);
            long next = BytePosition + length;
            if (type == 0)
            {
                _minBlock = (int)Bits(16);
                _maxBlock = (int)Bits(16);
                Bits(24); Bits(24);
                SampleRate = (int)Bits(20);
                Channels = (int)Bits(3) + 1;
                BitDepth = (int)Bits(5) + 1;
                TotalFrames = (long)Bits(4) << 32 | Bits(32);
                md5 = new byte[16];
                for (int i = 0; i < 16; i++) md5[i] = (byte)Bits(8);
            }
            if (next > stream.Length) throw new InvalidDataException("FLAC: заголовок обрывается");
            Jump(next);
        }
        Md5 = md5 ?? throw new InvalidDataException("FLAC: нет STREAMINFO");
        if (SampleRate <= 0 || BitDepth is < 4 or > 24 || _maxBlock < 16) throw new NotSupportedException($"FLAC {BitDepth} бит, {SampleRate} Гц");
        _firstFrame = BytePosition;
        _channels = new int[Channels][];
        for (int i = 0; i < Channels; i++) _channels[i] = new int[_maxBlock];
    }

    // ─── биты ──────────────────────────────────────────────────────────────
    /// <summary>Сколько настоящих байтов взято из буфера наперёд (без нулей, дописанных за концом файла).</summary>
    private int Ahead => Math.Max(0, _bits / 8 - _past);
    private long BytePosition => _stream.Position - (_len - _pos) - Ahead;

    private void Jump(long to)
    {
        _stream.Position = to;
        _pos = _len = _bits = _past = 0;
        _keep = -1;
        _cache = 0;
    }

    private void Fill()
    {
        if (_len - _pos >= 8)
        {
            _cache |= BinaryPrimitives.ReadUInt64BigEndian(_buffer.AsSpan(_pos)) >> _bits;
            int take = (63 - _bits) >> 3;
            _pos += take;
            _bits += take * 8;
            return;
        }
        // остаток буфера — по байту; биты правее _bits могли прийти из быстрой ветки, их надо стереть
        _cache = _bits == 0 ? 0 : _cache & (ulong.MaxValue << (64 - _bits));
        while (_bits <= 56)
        {
            if (_pos == _len)
            {
                if (!More())
                {
                    if (++_past > 16) throw new EndOfStreamException();
                    _bits += 8;
                    continue;
                }
            }
            _cache |= (ulong)_buffer[_pos++] << (56 - _bits);
            _bits += 8;
        }
    }

    /// <summary>Дочитать файл; начало текущего кадра остаётся в буфере.</summary>
    private bool More()
    {
        int saved = _keep < 0 ? 0 : _len - _keep;
        if (saved > 0)
        {
            if (saved > _buffer.Length / 2) Array.Resize(ref _buffer, _buffer.Length * 2);
            if (_keep > 0) Buffer.BlockCopy(_buffer, _keep, _buffer, 0, saved);
        }
        if (_keep >= 0) _keep = 0;
        _pos = saved;
        int read = Math.Max(0, _stream.Read(_buffer, saved, _buffer.Length - saved));
        _len = saved + read;
        return read > 0;
    }

    private uint Bits(int count)
    {
        if (count == 0) return 0;
        if (_bits < count) Fill();
        uint value = (uint)(_cache >> (64 - count));
        _cache <<= count;
        _bits -= count;
        return value;
    }

    private int Signed(int count) => count == 0 ? 0 : (int)(Bits(count) << (32 - count)) >> (32 - count);

    private int Zeros()
    {
        int count = 0;
        while (true)
        {
            if (_bits == 0) Fill();
            int zeros = BitOperations.LeadingZeroCount(_cache);
            if (zeros < _bits)
            {
                _cache <<= zeros;
                _cache <<= 1;
                _bits -= zeros + 1;
                return count + zeros;
            }
            count += _bits;
            _cache = _bits >= 64 ? 0 : _cache << _bits;
            _bits = 0;
        }
    }

    private void Align()
    {
        int extra = _bits & 7;
        _cache <<= extra;
        _bits -= extra;
    }

    // ─── кадр ──────────────────────────────────────────────────────────────
    private struct Header
    {
        public int Block, Assignment, Depth;
        public long Start;
    }

    /// <summary>Заголовок кадра с этого места; false — здесь не кадр.</summary>
    private bool ReadHeader(out Header h)
    {
        h = default;
        byte crc = 0;
        uint Byte()
        {
            uint b = Bits(8);
            crc = Crc8[crc ^ b];
            return b;
        }

        if (Byte() != 0xFF) return false;
        uint second = Byte();
        if ((second & 0xFE) != 0xF8) return false;
        bool variable = (second & 1) == 1;
        uint sizes = Byte(), layout = Byte();
        int block = (int)sizes >> 4, rate = (int)sizes & 15;
        if (block == 0 || rate == 15 || (layout & 1) != 0) return false;
        h.Assignment = (int)layout >> 4;
        h.Depth = (int)(layout >> 1 & 7) switch { 0 => BitDepth, 1 => 8, 2 => 12, 4 => 16, 5 => 20, 6 => 24, _ => -1 };

        // номер кадра или отсчёта — в записи, похожей на UTF-8
        uint lead = Byte();
        int more = lead < 0x80 ? 0 : BitOperations.LeadingZeroCount(~(lead << 24)) - 1;
        if (lead >= 0x80 && more is < 1 or > 6) return false;
        long number = more == 0 ? lead : lead & (0x3Fu >> more);
        for (int i = 0; i < more; i++)
        {
            uint b = Byte();
            if ((b & 0xC0) != 0x80) return false;
            number = number << 6 | b & 0x3F;
        }
        h.Block = block switch
        {
            1 => 192, >= 2 and <= 5 => 576 << (block - 2), 6 => (int)Byte() + 1, 7 => (int)(Byte() << 8 | Byte()) + 1, _ => 256 << (block - 8)
        };
        if (rate == 12) Byte();
        else if (rate is 13 or 14) { Byte(); Byte(); }
        byte sum = crc;
        if (Bits(8) != sum) return false;
        h.Start = variable ? number : number * _minBlock;
        int channels = h.Assignment < 8 ? h.Assignment + 1 : h.Assignment <= 10 ? 2 : -1;
        return channels == Channels && h.Depth == BitDepth && h.Block <= _maxBlock;
    }

    /// <summary>Следующий кадр; повреждённые пропускает. false — конец файла.</summary>
    private bool NextBlock()
    {
        while (true)
        {
            long at = BytePosition;
            _keep = _pos - Ahead;
            try
            {
                if (!ReadHeader(out var h))
                {
                    if (!Sync(at + 1)) return false;
                    continue;
                }
                for (int c = 0; c < Channels; c++)
                {
                    bool side = c == 1 && h.Assignment is 8 or 10 || c == 0 && h.Assignment == 9;
                    Subframe(_channels[c].AsSpan(0, h.Block), BitDepth + (side ? 1 : 0));
                }
                Align();
                int length = _pos - Ahead - _keep;      // до чтения суммы: оно может сдвинуть буфер
                uint sum = Bits(16);
                if (_past > 8) throw new EndOfStreamException();
                // испорченный кадр — это громкий мусор в уши; лучше тишина на его месте
                if (_keep < 0 || Crc(_buffer.AsSpan(_keep, length)) != sum) throw new InvalidDataException();
                _keep = -1;
                Restore(h);
                _blockStart = h.Start;
                _blockSize = h.Block;
                _blockAt = 0;
                return true;
            }
            catch (EndOfStreamException) { return false; }
            catch (InvalidDataException)
            {
                if (!Sync(at + 1)) return false;
            }
        }
    }

    /// <summary>Найти начало следующего кадра, начиная с этого байта.</summary>
    private bool Sync(long from)
    {
        Jump(from);
        try
        {
            while (true)
            {
                if (Bits(8) != 0xFF) continue;
                long at = BytePosition - 1;
                if (_past > 0) return false;
                if ((_cache >> 57) << 1 != 0xF8) continue;
                Jump(at);
                bool ok = ReadHeader(out _);
                Jump(ok ? at : at + 1);
                if (ok) return true;
            }
        }
        catch (EndOfStreamException) { return false; }
    }

    private void Restore(in Header h)
    {
        if (h.Assignment < 8) return;
        var a = _channels[0];
        var b = _channels[1];
        for (int i = 0; i < h.Block; i++)
        {
            switch (h.Assignment)
            {
                case 8: b[i] = a[i] - b[i]; break;           // левый, разность
                case 9: a[i] += b[i]; break;                 // разность, правый
                default:                                     // середина, разность
                    int side = b[i], mid = a[i] << 1 | side & 1;
                    a[i] = (mid + side) >> 1;
                    b[i] = (mid - side) >> 1;
                    break;
            }
        }
    }

    private void Subframe(Span<int> x, int depth)
    {
        if (Bits(1) != 0) throw new InvalidDataException();
        int type = (int)Bits(6), wasted = Bits(1) == 0 ? 0 : Zeros() + 1;
        depth -= wasted;
        if (depth < 1) throw new InvalidDataException();

        if (type == 0) x.Fill(Signed(depth));
        else if (type == 1) for (int i = 0; i < x.Length; i++) x[i] = Signed(depth);
        else if (type is >= 8 and <= 12)
        {
            int order = type - 8;
            if (order > x.Length) throw new InvalidDataException();
            for (int i = 0; i < order; i++) x[i] = Signed(depth);
            Residual(x, order);
            switch (order)
            {
                case 1: for (int i = 1; i < x.Length; i++) x[i] += x[i - 1]; break;
                case 2: for (int i = 2; i < x.Length; i++) x[i] += 2 * x[i - 1] - x[i - 2]; break;
                case 3: for (int i = 3; i < x.Length; i++) x[i] += 3 * x[i - 1] - 3 * x[i - 2] + x[i - 3]; break;
                case 4: for (int i = 4; i < x.Length; i++) x[i] += 4 * x[i - 1] - 6 * x[i - 2] + 4 * x[i - 3] - x[i - 4]; break;
            }
        }
        else if (type >= 32)
        {
            int order = type - 31;
            if (order > x.Length) throw new InvalidDataException();
            for (int i = 0; i < order; i++) x[i] = Signed(depth);
            int precision = (int)Bits(4) + 1, shift = Signed(5);
            if (precision == 16 || shift < 0) throw new InvalidDataException();
            // коэффициенты — от дальнего отсчёта к ближнему, чтобы идти по памяти подряд
            for (int i = 0; i < order; i++) _coefficients[order - 1 - i] = Signed(precision);
            Residual(x, order);
            Predict(x, _coefficients.AsSpan(0, order), shift, depth + precision + BitOperations.Log2((uint)order) + 1 <= 31);
        }
        else throw new InvalidDataException();

        if (wasted > 0) for (int i = 0; i < x.Length; i++) x[i] <<= wasted;
    }

    private static void Predict(Span<int> x, ReadOnlySpan<int> c, int shift, bool narrow)
    {
        int order = c.Length;
        for (int i = order; i < x.Length; i++)
        {
            var past = x.Slice(i - order, order);
            if (narrow)
            {
                int sum = 0;
                for (int k = 0; k < c.Length; k++) sum += c[k] * past[k];
                x[i] += sum >> shift;
            }
            else
            {
                long sum = 0;
                for (int k = 0; k < c.Length; k++) sum += (long)c[k] * past[k];
                x[i] += (int)(sum >> shift);
            }
        }
    }

    private void Residual(Span<int> x, int order)
    {
        int method = (int)Bits(2);
        if (method > 1) throw new InvalidDataException();
        int width = method == 0 ? 4 : 5, escape = method == 0 ? 15 : 31, partitions = 1 << (int)Bits(4), size = x.Length / partitions;
        if (size * partitions != x.Length || size < order) throw new InvalidDataException();
        int i = order;
        for (int p = 0; p < partitions; p++)
        {
            int end = (p + 1) * size, rice = (int)Bits(width);
            if (rice == escape)
            {
                int raw = (int)Bits(5);
                for (; i < end; i++) x[i] = Signed(raw);
                continue;
            }
            for (; i < end; i++)
            {
                int high = Zeros();
                uint v = (uint)high << rice | Bits(rice);
                x[i] = (int)(v >> 1) ^ -(int)(v & 1);
            }
        }
    }

    // ─── выдача ────────────────────────────────────────────────────────────
    /// <summary>Стерео float с начала буфера; моно — в оба канала. 0 — конец.</summary>
    public int Read(float[] target, int frames)
    {
        if (TotalFrames > 0) frames = (int)Math.Min(frames, TotalFrames - _position);
        float scale = 1f / (1 << (BitDepth - 1));
        int done = 0;
        while (done < frames)
        {
            if (_blockAt >= _blockSize && !NextBlock()) break;
            // повреждённые кадры пропущены — тишина на их месте, чтобы не сбивалось время; лишнее до цели перемотки — мимо
            long gap = _blockStart + _blockAt - _position;
            if (gap > 0)
            {
                int silence = (int)Math.Min(gap, frames - done);
                Array.Clear(target, done * 2, silence * 2);
                done += silence;
                _position += silence;
                continue;
            }
            if (gap < 0)
            {
                _blockAt = (int)Math.Min(_blockSize, _blockAt - gap);
                continue;
            }
            int n = Math.Min(frames - done, _blockSize - _blockAt);
            var l = _channels[0];
            var r = _channels[Channels > 1 ? 1 : 0];
            for (int i = 0; i < n; i++)
            {
                target[(done + i) * 2] = l[_blockAt + i] * scale;
                target[(done + i) * 2 + 1] = r[_blockAt + i] * scale;
            }
            _blockAt += n;
            _position += n;
            done += n;
        }
        return done;
    }

    /// <summary>Встать точно на отсчёт: делением пополам по номерам кадров.</summary>
    public void Seek(long frame)
    {
        frame = Math.Clamp(frame, 0, TotalFrames > 0 ? TotalFrames : long.MaxValue);
        long low = _firstFrame, high = _stream.Length;
        while (high - low > 64 * 1024)
        {
            long middle = low + (high - low) / 2;
            if (Sync(middle) && BytePosition is var at && at < high && ReadHeader(out var h) && h.Start <= frame) low = at;
            else high = middle;
        }
        Jump(low);
        _blockSize = _blockAt = 0;
        _position = frame;                    // блоки до цели пропустит Read
    }

    /// <summary>
    /// Раскодировать файл целиком и сверить с контрольной суммой из заголовка. false — звук не сошёлся, есть
    /// повреждённые кадры или длина не та; null — всё цело, но суммы в файле нет.
    /// </summary>
    public bool? Verify()
    {
        Seek(0);
        bool whole = true;
        using var md5 = System.Security.Cryptography.MD5.Create();
        int width = (BitDepth + 7) / 8;
        var bytes = new byte[_maxBlock * Channels * width];
        long frames = 0;
        while (NextBlock())
        {
            whole &= _blockStart == frames;          // кадры идут подряд, ни один не пропущен
            int at = 0;
            for (int i = 0; i < _blockSize; i++)
                for (int c = 0; c < Channels; c++)
                {
                    int v = _channels[c][i];
                    for (int b = 0; b < width; b++, v >>= 8) bytes[at++] = (byte)v;
                }
            md5.TransformBlock(bytes, 0, at, null, 0);
            frames += _blockSize;
        }
        md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        Seek(0);
        if (!whole || TotalFrames > 0 && frames != TotalFrames) return false;
        return Array.TrueForAll(Md5, b => b == 0) ? null : md5.Hash.AsSpan().SequenceEqual(Md5);
    }

    private static readonly ushort[] Crc16 = Table16();

    private static ushort[] Table16()
    {
        var t = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            int c = i << 8;
            for (int k = 0; k < 8; k++) c = (c & 0x8000) != 0 ? c << 1 ^ 0x8005 : c << 1;
            t[i] = (ushort)c;
        }
        return t;
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint c = 0;
        var t = Crc16;
        foreach (byte b in bytes) c = (c << 8 ^ t[(c >> 8 ^ b) & 255]) & 0xFFFF;
        return c;
    }

    private static readonly byte[] Crc8 = Table();

    private static byte[] Table()
    {
        var t = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            int c = i;
            for (int k = 0; k < 8; k++) c = (c & 0x80) != 0 ? c << 1 ^ 0x07 : c << 1;
            t[i] = (byte)c;
        }
        return t;
    }

    public void Dispose() => _stream.Dispose();
}
