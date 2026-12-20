using System;
using Hoditman.Core.Audio;
using Hoditman.Core.Cassette;
using Hoditman.Core.Sound;

namespace Hoditman.Droid.Audio;

/// <summary>
/// Открытый трек: декодер и всё, что о треке надо знать эффектам. Движок держит текущий, следующий
/// (открыт заранее — для стыка без пауз) и уходящий (во время сведения).
/// </summary>
public sealed class TrackFeed : ITrackFeed, IDisposable
{
    private readonly IAudioDecoder _decoder;
    private float[] _part = Array.Empty<float>(), _head = Array.Empty<float>();
    private int _headFrames, _headAt;

    public required AudioSource Source { get; init; }
    public required TrackFormat Format { get; init; }
    public string WearKey { get; init; } = "";
    public CassetteKind Cassette { get; init; } = CassetteKind.Chf;
    /// <summary>Что вернуть экрану, когда трек зазвучит.</summary>
    public object? Info { get; init; }

    public int SampleRate => _decoder.SampleRate;
    public double Duration { get; }
    public long TotalFrames => (long)(Duration * SampleRate);

    public TrackFeed(IAudioDecoder decoder, double formatDuration)
    {
        _decoder = decoder;
        Duration = decoder.DurationSeconds > 0 ? decoder.DurationSeconds : Math.Max(0, formatDuration);
    }

    /// <summary>Раскодировать начало заранее: на стыке кодек не должен заставить себя ждать.</summary>
    public void Prefetch(int frames)
    {
        _head = new float[frames * 2];
        _part = new float[frames * 2];
        _headFrames = _headAt = 0;
        while (_headFrames < frames)
        {
            int n = _decoder.Read(_part, frames - _headFrames);
            if (n <= 0) break;
            Array.Copy(_part, 0, _head, _headFrames * 2, n * 2);
            _headFrames += n;
        }
    }

    public int Read(float[] buffer, int offset, int frames)
    {
        if (_headAt < _headFrames)
        {
            int ready = Math.Min(frames, _headFrames - _headAt);
            Array.Copy(_head, _headAt * 2, buffer, offset * 2, ready * 2);
            _headAt += ready;
            return ready;
        }
        if (offset == 0) return Math.Max(0, _decoder.Read(buffer, frames));
        // декодер пишет только с начала буфера: продолжение блока читаем отдельно и приклеиваем
        if (_part.Length < frames * 2) _part = new float[frames * 2];
        int n2 = Math.Max(0, _decoder.Read(_part, frames));
        Array.Copy(_part, 0, buffer, offset * 2, n2 * 2);
        return n2;
    }

    public void Seek(double seconds)
    {
        _headFrames = _headAt = 0;
        _decoder.Seek(seconds);
    }

    public void Dispose()
    {
        try { _decoder.Dispose(); } catch (Exception) { }
    }
}

/// <summary>Декодер, чей звук на ходу пересчитывается в другую частоту (сведение треков с разной частотой).</summary>
public sealed class ResamplingDecoder : IAudioDecoder
{
    private readonly IAudioDecoder _inner;
    private readonly Resampler _resampler;

    public ResamplingDecoder(IAudioDecoder inner, int rate)
    {
        _inner = inner;
        SampleRate = rate;
        _resampler = new Resampler(inner.SampleRate, rate, (buffer, frames) => Math.Max(0, inner.Read(buffer, frames)));
    }

    public int SampleRate { get; }
    public int Channels => _inner.Channels;
    public int BitDepth => _inner.BitDepth;
    public double DurationSeconds => _inner.DurationSeconds;
    public bool Seekable => _inner.Seekable;
    public string CodecName => _inner.CodecName;
    public int Read(float[] buffer, int frames) => _resampler.Read(buffer, frames);

    public bool Seek(double seconds)
    {
        bool ok = _inner.Seek(seconds);
        _resampler.Reset();
        return ok;
    }

    public void Dispose() => _inner.Dispose();
}
