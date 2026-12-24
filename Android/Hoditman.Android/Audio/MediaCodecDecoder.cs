using System;
using Android.Media;
using Hoditman.Core.Audio;

namespace Hoditman.Droid.Audio;

/// <summary>
/// Платформенный декодер: MediaExtractor выбирает первую аудиодорожку, MediaCodec раскодирует,
/// выход (PCM 16 бит или float) приводится к стерео-float на частоте файла.
/// Так играет всё, что Android умеет сам: MP3, AAC/M4A, FLAC (в том числе 24 бита),
/// OGG/Vorbis, OPUS, WAV, AMR. Форматы, которых платформа не знает (DSD, AIFF, ALAC, APE),
/// открывают свои декодеры — см. AudioEngine.CreateDecoder.
/// </summary>
public sealed class MediaCodecDecoder : IAudioDecoder
{
    private readonly MediaExtractor? _extractor;
    private readonly Func<Java.Nio.ByteBuffer, int>? _feed;      // вместо файла — пакеты потока
    private long _fed;
    private readonly MediaCodec _codec;
    private readonly MediaCodec.BufferInfo _info = new();
    private readonly int _sourceChannels;
    private bool _inputDone;
    private bool _eof;
    private Sample _sample = Sample.Pcm16;   // во что кодек кладёт PCM (из его выходного формата)
    private int _outChannels;                // каналов на выходе кодека (может отличаться от дорожки)
    private Sample _declared = Sample.Pcm16; // что обещал сам кодек
    private int _widthVote;                  // ширина сэмпла, которую показал прошлый замер
    private bool _verified;                  // формат сверен по первым настоящим данным
    private int _sanityBuffers;
    private long _prevPts = -1;
    private int _prevSize;
    private int _widthChecks;
    private byte[] _scratch = new byte[64 * 1024];
    private float[] _pending = new float[8192];
    private int _pendingFrames;
    private int _pendingPos;
    private double _lastPtsSeconds;
    private readonly object _lock = new();

    private enum Sample { Pcm16, Pcm8, Pcm24, Pcm32, Float }

    // значения AudioFormat.ENCODING_* (часть появилась только в API 31)
    private const int EncPcm16 = 2, EncPcm8 = 3, EncFloat = 4, EncPcm24Packed = 21, EncPcm32 = 22;

    public int SampleRate { get; }
    public int Channels => _sourceChannels;
    public int BitDepth { get; }
    public double DurationSeconds { get; }
    public bool Seekable { get; }
    public string CodecName { get; }
    public string Mime { get; }

    public MediaCodecDecoder(AudioSource source)
    {
        _extractor = source.CreateExtractor();
        int trackIndex = -1;
        MediaFormat? format = null;
        for (int i = 0; i < _extractor.TrackCount; i++)
        {
            var f = _extractor.GetTrackFormat(i)!;
            string? mime = f.GetString(MediaFormat.KeyMime);
            if (mime is not null && mime.StartsWith("audio/", StringComparison.Ordinal))
            {
                trackIndex = i;
                format = f;
                break;
            }
        }
        if (trackIndex < 0 || format is null)
        {
            _extractor.Release();
            throw new InvalidOperationException("в файле нет звуковой дорожки");
        }
        _extractor.SelectTrack(trackIndex);

        SampleRate = format.ContainsKey(MediaFormat.KeySampleRate) ? format.GetInteger(MediaFormat.KeySampleRate) : 44_100;
        _sourceChannels = format.ContainsKey(MediaFormat.KeyChannelCount) ? format.GetInteger(MediaFormat.KeyChannelCount) : 2;
        DurationSeconds = format.ContainsKey(MediaFormat.KeyDuration) ? format.GetLong(MediaFormat.KeyDuration) / 1_000_000.0 : 0;
        Mime = format.GetString(MediaFormat.KeyMime) ?? "audio/unknown";
        CodecName = CodecNameFromMime(Mime);
        BitDepth = format.ContainsKey("bits-per-sample") ? format.GetInteger("bits-per-sample") : 0;
        if (Mime.Contains("flac", StringComparison.OrdinalIgnoreCase)) Seekable = true;
        else Seekable = true;

        _codec = MediaCodec.CreateDecoderByType(Mime)!;
        // float просим только там, где он нужен (больше 16 бит; FLAC с неизвестной разрядностью).
        // На 16-битных файлах декодер Samsung соглашается на float, но отдаёт 16 бит.
        bool wantFloat = BitDepth > 16 || (BitDepth == 0 && CodecName == "flac");
        if (wantFloat)
        {
            try { format.SetInteger(MediaFormat.KeyPcmEncoding, (int)Encoding.PcmFloat); }
            catch (Exception) { }
        }
        _codec.Configure(format, null, null, MediaCodecConfigFlags.None);
        _codec.Start();

        // Выходной формат известен уже после configure. Некоторые кодеки (Samsung c2.sec.flac.decoder)
        // сразу отдают float и НЕ присылают INFO_OUTPUT_FORMAT_CHANGED, потому что формат «не менялся».
        // Если ждать только этого события, float читается как 16 бит — вместо музыки шипение.
        _outChannels = _sourceChannels;
        try { ApplyOutputFormat(_codec.OutputFormat, "start"); }
        catch (Exception ex) { Files.Log("decoder: output format unknown at start: " + ex.Message); }
    }

    /// <summary>Поток: сжатые пакеты приносит <paramref name="feed"/> (−1 — больше не будет).</summary>
    public MediaCodecDecoder(Hoditman.Core.Streams.PacketFormat packets, Func<Java.Nio.ByteBuffer, int> feed)
    {
        _feed = feed;
        SampleRate = OutputRate = packets.Rate;
        _sourceChannels = _outChannels = packets.Channels;
        Mime = packets.Mime;
        CodecName = CodecNameFromMime(Mime);
        _widthChecks = 3;                     // меток времени у пакетов нет, сверять ширину не по чему
        var format = MediaFormat.CreateAudioFormat(Mime, packets.Rate, packets.Channels);
        for (int i = 0; i < packets.Setup.Length; i++) format.SetByteBuffer("csd-" + i, Java.Nio.ByteBuffer.Wrap(packets.Setup[i]));
        format.SetInteger(MediaFormat.KeyMaxInputSize, 64 * 1024);
        _codec = MediaCodec.CreateDecoderByType(Mime)!;
        try
        {
            _codec.Configure(format, null, null, MediaCodecConfigFlags.None);
            _codec.Start();
        }
        catch { _codec.Release(); throw; }
        try { ApplyOutputFormat(_codec.OutputFormat, "start"); }
        catch (Exception ex) { Files.Log("decoder: output format unknown at start: " + ex.Message); }
    }

    /// <summary>Частота, с которой звук выходит на самом деле: у HE-AAC она вдвое выше записанной в кадрах.</summary>
    public int OutputRate { get; private set; }

    private void ApplyOutputFormat(MediaFormat? f, string when)
    {
        if (f is null) return;
        int enc = f.ContainsKey(MediaFormat.KeyPcmEncoding) ? f.GetInteger(MediaFormat.KeyPcmEncoding) : EncPcm16;
        _sample = enc switch
        {
            EncFloat => Sample.Float,
            EncPcm8 => Sample.Pcm8,
            EncPcm24Packed => Sample.Pcm24,
            EncPcm32 => Sample.Pcm32,
            _ => Sample.Pcm16,
        };
        _declared = _sample;
        _verified = false;
        if (f.ContainsKey(MediaFormat.KeyChannelCount))
        {
            int ch = f.GetInteger(MediaFormat.KeyChannelCount);
            if (ch > 0) _outChannels = ch;
        }
        int rate = f.ContainsKey(MediaFormat.KeySampleRate) ? f.GetInteger(MediaFormat.KeySampleRate) : 0;
        if (rate > 0) OutputRate = rate;
        string name = "";
        try { name = _codec.Name ?? ""; } catch (Exception) { }
        Files.Log($"decoder {name} [{when}]: {Mime} {SampleRate} Hz {BitDepth} bit -> pcm {_sample}, {_outChannels} ch, {rate} Hz");
    }

    private static string CodecNameFromMime(string mime)
    {
        string m = mime.ToLowerInvariant();
        if (m.Contains("flac")) return "flac";
        if (m.Contains("mpeg")) return "mp3";
        if (m.Contains("mp4a") || m.Contains("aac")) return "aac";
        if (m.Contains("vorbis")) return "vorbis";
        if (m.Contains("opus")) return "opus";
        if (m.Contains("raw")) return "pcm_s16le";
        if (m.Contains("amr")) return "amr";
        if (m.Contains("alac")) return "alac";
        if (m.Contains("dsd")) return "dsd";
        return m;
    }

    public double PositionSeconds
    {
        get { lock (_lock) return _lastPtsSeconds; }
    }

    public int Read(float[] buffer, int frames)
    {
        int produced = 0;
        while (produced < frames)
        {
            if (_pendingPos >= _pendingFrames && !FillPending()) break;
            int available = Math.Min(frames - produced, _pendingFrames - _pendingPos);
            Array.Copy(_pending, _pendingPos * 2, buffer, produced * 2, available * 2);
            _pendingPos += available;
            produced += available;
        }
        return produced;
    }

    /// <summary>Сколько уже раскодировано, не дожидаясь полного буфера: частота внутри одного куска не меняется.</summary>
    public int ReadSome(float[] buffer, int frames)
    {
        if (_pendingPos >= _pendingFrames && !FillPending()) return 0;
        int n = Math.Min(frames, _pendingFrames - _pendingPos);
        Array.Copy(_pending, _pendingPos * 2, buffer, 0, n * 2);
        _pendingPos += n;
        return n;
    }

    private void FeedInput()
    {
        if (_inputDone) return;
        int index = _codec.DequeueInputBuffer(2_000);
        if (index < 0) return;
        var buf = _codec.GetInputBuffer(index);
        if (buf is null) { _codec.QueueInputBuffer(index, 0, 0, 0, MediaCodecBufferFlags.None); return; }
        int size = _feed is not null ? _feed(buf) : _extractor!.ReadSampleData(buf, 0);
        if (size < 0)
        {
            _codec.QueueInputBuffer(index, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
            _inputDone = true;
        }
        else
        {
            _codec.QueueInputBuffer(index, 0, size, _extractor?.SampleTime ?? ++_fed * 20_000, MediaCodecBufferFlags.None);
            _extractor?.Advance();
        }
    }

    /// <summary>Тянет из кодека один выходной буфер и раскладывает его в <see cref="_pending"/>.</summary>
    private bool FillPending()
    {
        if (_eof) return false;
        _pendingFrames = 0;
        _pendingPos = 0;

        for (int guard = 0; guard < 4000; guard++)
        {
            FeedInput();
            int index = _codec.DequeueOutputBuffer(_info, 5_000);
            if (index >= 0)
            {
                try
                {
                    if (_info.Size > 0)
                    {
                        var outBuf = _codec.GetOutputBuffer(index);
                        if (outBuf is not null)
                        {
                            outBuf.Position(_info.Offset);
                            outBuf.Limit(_info.Offset + _info.Size);
                            Convert(outBuf);
                            CheckWidth(_info.Size, _info.PresentationTimeUs);
                            lock (_lock) _lastPtsSeconds = _info.PresentationTimeUs / 1_000_000.0;
                        }
                    }
                    if ((_info.Flags & MediaCodecBufferFlags.EndOfStream) != 0) _eof = true;
                }
                finally
                {
                    _codec.ReleaseOutputBuffer(index, false);
                }
                if (_pendingFrames > 0) return true;
                if (_eof) return false;
                continue;
            }
            if (index == -2)   // INFO_OUTPUT_FORMAT_CHANGED
            {
                try { ApplyOutputFormat(_codec.OutputFormat, "changed"); }
                catch (Exception) { }
                continue;
            }
            if (index == -3) continue;    // INFO_OUTPUT_BUFFERS_CHANGED
            // -1: попробуй ещё раз
            if (_inputDone && _info.Size == 0 && _info.Flags == 0) return false;
        }
        return false;
    }

    /// <summary>
    /// Один выходной буфер кодека → стерео-float в <see cref="_pending"/>.
    /// Байты копируются одним вызовом в переиспользуемый массив и разбираются здесь же
    /// (Android — little-endian): без выделений памяти на каждый буфер, чтобы сборщик мусора
    /// не прерывал звуковой поток.
    /// </summary>
    private void Convert(Java.Nio.ByteBuffer buffer)
    {
        int bytes = buffer.Remaining();
        if (bytes <= 0) return;
        if (_scratch.Length < bytes) _scratch = new byte[bytes];
        buffer.Get(_scratch, 0, bytes);

        if (!_verified) Verify(bytes);

        int channels = Math.Max(1, _outChannels);
        int width = _sample switch { Sample.Pcm8 => 1, Sample.Pcm16 => 2, Sample.Pcm24 => 3, _ => 4 };
        int frames = bytes / (width * channels);
        if (frames <= 0) return;
        if (_pending.Length < frames * 2) _pending = new float[frames * 2];

        var src = _scratch.AsSpan(0, frames * width * channels);
        for (int i = 0; i < frames; i++)
        {
            int at = i * channels * width;
            float l = ReadSample(src, at, width);
            float r = channels == 1 ? l : ReadSample(src, at + width, width);
            _pending[i * 2] = l;
            _pending[i * 2 + 1] = r;
        }
        _pendingFrames = frames;
        _pendingPos = 0;
    }

    /// <summary>
    /// Вторая страховка: настоящая ширина сэмпла по двум соседним буферам — байты буфера,
    /// делённые на число кадров между их метками времени. Так отличаются 16, 24 и 32 бита,
    /// которые проверка «похоже на float» различить не может. Срабатывает в первые буферы трека.
    /// </summary>
    private void CheckWidth(int size, long ptsUs)
    {
        if (_widthChecks >= 3 || size <= 0) return;
        long prev = _prevPts;
        int prevSize = _prevSize;
        _prevPts = ptsUs;
        _prevSize = size;
        if (prev < 0 || ptsUs <= prev) return;
        double frames = (ptsUs - prev) * SampleRate / 1_000_000.0;
        int channels = Math.Max(1, _outChannels);
        if (frames < 64) return;
        double width = prevSize / (frames * channels);
        int rounded = (int)Math.Round(width);
        // 8 бит музыкальные декодеры не отдают: такой «замер» — первый буфер MP3 короче своей метки
        // времени из-за задержки кодера в начале файла. Читать 16 бит как 8 — это шум вместо музыки.
        if (rounded < 2 || rounded > 4 || Math.Abs(width - rounded) > 0.1) return;
        _widthChecks++;
        int current = _sample switch { Sample.Pcm8 => 1, Sample.Pcm16 => 2, Sample.Pcm24 => 3, _ => 4 };
        if (rounded == current) { _widthChecks = 3; _widthVote = 0; return; }
        // формат меняем, только если два замера подряд согласны
        if (_widthVote != rounded) { _widthVote = rounded; return; }
        var fixedSample = rounded switch
        {
            1 => Sample.Pcm8,
            2 => Sample.Pcm16,
            3 => Sample.Pcm24,
            _ => _sample == Sample.Float ? Sample.Float : Sample.Pcm32,
        };
        Files.Log($"decoder: buffers carry {rounded} bytes per sample, not {current} — reading as {fixedSample}");
        _sample = _declared = fixedSample;
        _widthChecks = 3;
    }

    private float ReadSample(ReadOnlySpan<byte> s, int at, int width)
    {
        switch (_sample)
        {
            case Sample.Float:
                return BitConverter.Int32BitsToSingle(s[at] | s[at + 1] << 8 | s[at + 2] << 16 | s[at + 3] << 24);
            case Sample.Pcm16:
                return (short)(s[at] | s[at + 1] << 8) / 32768f;
            case Sample.Pcm24:
                return ((s[at] << 8 | s[at + 1] << 16 | s[at + 2] << 24) >> 8) / 8388608f;
            case Sample.Pcm32:
                return (s[at] | s[at + 1] << 8 | s[at + 2] << 16 | s[at + 3] << 24) / 2147483648f;
            default:
                return (s[at] - 128) / 128f;
        }
    }

    /// <summary>
    /// Страховка от кодеков, которые пишут в формат одно, а отдают другое. Проверяется КАЖДЫЙ
    /// буфер, пока не наберётся достаточно сигнала. Раньше тихое начало трека до решения
    /// читалось «как обещано»: −1 в 16 битах, прочитанное как float, — это NaN, он навсегда
    /// оседал в фильтрах и давал гул вместо музыки.
    /// </summary>
    private void Verify(int bytes)
    {
        if (_declared is Sample.Pcm24 or Sample.Pcm32 or Sample.Pcm8) { _verified = true; return; }
        var guess = PcmSniffer.Inspect(_scratch.AsSpan(0, bytes), out int nonZero, out int floatLike);
        _sample = guess switch
        {
            PcmSniffer.Guess.Float => Sample.Float,
            PcmSniffer.Guess.Pcm16 => Sample.Pcm16,
            _ => _declared,
        };
        if (nonZero < PcmSniffer.EnoughWords)
        {
            // тишина в начале трека: окончательно решим по следующим буферам (но не бесконечно)
            if (++_sanityBuffers > 200) _verified = true;
            return;
        }
        _verified = true;
        if (_sample != _declared)
            Files.Log($"decoder: format says {_declared}, data is {_sample} ({floatLike}/{nonZero} float-like)");
    }

    public bool Seek(double seconds)
    {
        if (_extractor is null) return false;
        try
        {
            _extractor.SeekTo((long)(Math.Max(0, seconds) * 1_000_000), MediaExtractorSeekTo.ClosestSync);
            _codec.Flush();
            _inputDone = false;
            _eof = false;
            _pendingFrames = 0;
            _pendingPos = 0;
            _prevPts = -1;
            lock (_lock) _lastPtsSeconds = seconds;
            return true;
        }
        catch (Exception ex)
        {
            Files.Log("seek: " + ex.Message);
            return false;
        }
    }

    public void Dispose()
    {
        try { _codec.Stop(); } catch (Exception) { }
        try { _codec.Release(); } catch (Exception) { }
        try { _extractor?.Release(); } catch (Exception) { }
    }
}
