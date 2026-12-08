using System;
using Android.Media;

namespace Walkman.Player.Droid.Audio;

/// <summary>
/// Платформенный декодер: MediaExtractor выбирает первую аудиодорожку, MediaCodec раскодирует,
/// выход (PCM 16 бит или float) приводится к стерео-float на частоте файла.
/// Так играет всё, что Android умеет сам: MP3, AAC/M4A, FLAC (в том числе 24 бита),
/// OGG/Vorbis, OPUS, WAV, AMR. Форматы, которых платформа не знает (DSD, AIFF, ALAC, APE),
/// открывают свои декодеры — см. AudioEngine.CreateDecoder.
/// </summary>
public sealed class MediaCodecDecoder : IAudioDecoder
{
    private readonly MediaExtractor _extractor;
    private readonly MediaCodec _codec;
    private readonly MediaCodec.BufferInfo _info = new();
    private readonly int _sourceChannels;
    private bool _inputDone;
    private bool _eof;
    private bool _isFloat;
    private byte[] _scratch = new byte[64 * 1024];
    private float[] _pending = new float[8192];
    private int _pendingFrames;
    private int _pendingPos;
    private float[] _mono = new float[4096];
    private double _lastPtsSeconds;
    private readonly object _lock = new();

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
        // просим float на выходе: так 24-битный FLAC не усечётся до 16 бит
        try { format.SetInteger(MediaFormat.KeyPcmEncoding, (int)Encoding.PcmFloat); }
        catch (Exception) { }
        _codec.Configure(format, null, null, MediaCodecConfigFlags.None);
        _codec.Start();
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

    private void FeedInput()
    {
        if (_inputDone) return;
        int index = _codec.DequeueInputBuffer(2_000);
        if (index < 0) return;
        var buf = _codec.GetInputBuffer(index);
        if (buf is null) { _codec.QueueInputBuffer(index, 0, 0, 0, MediaCodecBufferFlags.None); return; }
        int size = _extractor.ReadSampleData(buf, 0);
        if (size < 0)
        {
            _codec.QueueInputBuffer(index, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
            _inputDone = true;
        }
        else
        {
            _codec.QueueInputBuffer(index, 0, size, _extractor.SampleTime, MediaCodecBufferFlags.None);
            _extractor.Advance();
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
                try
                {
                    var f = _codec.OutputFormat;
                    if (f is not null && f.ContainsKey(MediaFormat.KeyPcmEncoding))
                        _isFloat = f.GetInteger(MediaFormat.KeyPcmEncoding) == (int)Encoding.PcmFloat;
                }
                catch (Exception) { }
                continue;
            }
            if (index == -3) continue;    // INFO_OUTPUT_BUFFERS_CHANGED
            // -1: попробуй ещё раз
            if (_inputDone && _info.Size == 0 && _info.Flags == 0) return false;
        }
        return false;
    }

    private void Convert(Java.Nio.ByteBuffer buffer)
    {
        int bytes = buffer.Remaining();
        if (bytes <= 0) return;

        int channels = Math.Max(1, _sourceChannels);
        float[] samples;

        if (_isFloat)
        {
            int count = bytes / 4;
            if (count <= 0) return;
            var floatBuf = Java.Nio.ByteBuffer.AllocateDirect(bytes) is null ? null : buffer.AsFloatBuffer();
            if (floatBuf is null) return;
            samples = new float[count];
            floatBuf.Get(samples);
        }
        else
        {
            int count = bytes / 2;
            if (count <= 0) return;
            var shortBuf = buffer.AsShortBuffer();
            if (shortBuf is null) return;
            var int16 = new short[count];
            shortBuf.Get(int16);
            samples = new float[count];
            for (int i = 0; i < count; i++) samples[i] = int16[i] / 32768f;
        }

        int frames = samples.Length / channels;
        if (frames <= 0) return;

        if (_pending.Length < frames * 2) _pending = new float[frames * 2];
        if (channels == 1)
        {
            for (int i = 0; i < frames; i++)
            {
                _pending[i * 2] = samples[i];
                _pending[i * 2 + 1] = samples[i];
            }
        }
        else if (channels == 2)
        {
            Array.Copy(samples, _pending, frames * 2);
        }
        else
        {
            // многоканальный источник: берём L/R из середины (как ffmpeg без -ac)
            for (int i = 0; i < frames; i++)
            {
                _pending[i * 2] = samples[i * channels];
                _pending[i * 2 + 1] = samples[i * channels + 1];
            }
        }
        _pendingFrames = frames;
        _pendingPos = 0;
    }

    public bool Seek(double seconds)
    {
        try
        {
            _extractor.SeekTo((long)(Math.Max(0, seconds) * 1_000_000), MediaExtractorSeekTo.ClosestSync);
            _codec.Flush();
            _inputDone = false;
            _eof = false;
            _pendingFrames = 0;
            _pendingPos = 0;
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
        try { _extractor.Release(); } catch (Exception) { }
    }
}
