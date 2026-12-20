using System;

namespace Hoditman.Core.Sound;

/// <summary>Что между треками: пауза на загрузку, стык без пауз, сведение.</summary>
public enum JoinMode { Off, Gapless, Crossfade }

/// <summary>Раскодированный трек: стерео float на частоте вывода.</summary>
public interface ITrackFeed
{
    /// <summary>Сколько кадров прочитано; 0 — трек кончился, −1 — данных ещё нет (декодер не успел).</summary>
    int Read(float[] buffer, int offset, int frames);
    /// <summary>Длина в кадрах (0 — неизвестна). Может быть оценкой: конец всё равно определяет Read.</summary>
    long TotalFrames { get; }
}

/// <summary>
/// Сшивает треки в один поток до эффектов. Без пауз: за последним отсчётом одного трека сразу идёт
/// первый отсчёт другого, эффекты ничего не замечают. Сведение: конец и начало звучат вместе,
/// громкости меняются по синусу и косинусу — общая остаётся ровной.
/// Текущим трек становится, как только зазвучал.
/// </summary>
public sealed class TrackJoiner<T> where T : class, ITrackFeed
{
    private readonly object _gate = new();
    private float[] _mix = Array.Empty<float>();
    private T? _current, _next, _tail;
    private bool _nextGapless, _ended;
    private long _position, _fadeAt, _fadeLength;

    public JoinMode Mode { get; set; } = JoinMode.Gapless;
    /// <summary>Длина сведения, кадров.</summary>
    public long Overlap { get; set; }

    public T? Current { get { lock (_gate) return _current; } }
    public T? Next { get { lock (_gate) return _next; } }
    /// <summary>Сколько кадров текущего трека уже отдано.</summary>
    public long Position { get { lock (_gate) return _position; } }
    public bool Fading { get { lock (_gate) return _tail is not null; } }

    /// <summary>Начать с этого трека. Вернёт то, что больше не нужно (вызывающий закроет).</summary>
    public T[] Open(T? track)
    {
        lock (_gate)
        {
            var old = Others(track, _current, _next, _tail);
            _current = track;
            _next = _tail = null;
            _position = 0;
            _ended = false;
            return old;
        }
    }

    /// <summary>Трек, который пойдёт следом (null — передумали). gapless — не сводить даже в режиме сведения.</summary>
    public T[] Prepare(T? next, bool gapless = false)
    {
        lock (_gate)
        {
            if (next is not null && (_ended || _current is null)) return new[] { next };     // опоздали: текущий уже доиграл
            var old = Others(next, _next);
            _next = next;
            _nextGapless = gapless;
            return old;
        }
    }

    /// <summary>Перемотка текущего трека: хвост прошлого обрывается.</summary>
    public T[] Moved(long position)
    {
        lock (_gate)
        {
            var old = Others(null, _tail);
            _tail = null;
            _position = position;
            _ended = false;
            return old;
        }
    }

    private static T[] Others(T? keep, params T?[] all) => Array.FindAll(all, t => t is not null && !ReferenceEquals(t, keep))!;

    /// <summary>
    /// Следующий кусок. 0 — всё доиграло, −1 — данных ещё нет. <paramref name="started"/> — в этом куске
    /// зазвучал новый трек (он уже текущий), <paramref name="finished"/> — этот трек больше не нужен.
    /// </summary>
    public int Read(float[] block, int frames, out T? started, out T? finished)
    {
        lock (_gate)
        {
            started = finished = null;
            int got = 0;
            while (got < frames && _current is not null)
            {
                long want = frames - got;
                if (_next is not null && _tail is null && Mode == JoinMode.Crossfade && !_nextGapless && _current.TotalFrames > 0)
                {
                    long left = _current.TotalFrames - _position, length = FadeLength();
                    if (left <= length && left > 0)
                    {
                        _tail = Switch(ref started);
                        _fadeAt = 0;
                        _fadeLength = left;
                        continue;
                    }
                    if (left > length) want = Math.Min(want, left - length);       // сведение начнётся ровно в свой кадр
                }
                if (_tail is not null) want = Math.Min(want, _fadeLength - _fadeAt);

                int n = _current.Read(block, got, (int)want);
                if (n < 0) return got > 0 ? got : -1;
                if (n == 0)
                {
                    if (_next is null) { _ended = true; break; }
                    if (_tail is not null) { finished = _tail; _tail = null; }
                    var done = Switch(ref started);
                    finished ??= done;
                    continue;
                }
                if (_tail is not null && Blend(block, got, n)) { finished = _tail; _tail = null; }
                _position += n;
                got += n;
            }
            return got;
        }
    }

    /// <summary>Сведение не длиннее половины любого из двух треков.</summary>
    private long FadeLength()
    {
        long length = Math.Min(Overlap, _current!.TotalFrames / 2);
        return _next!.TotalFrames > 0 ? Math.Min(length, _next.TotalFrames / 2) : length;
    }

    private T Switch(ref T? started)
    {
        var old = _current!;
        _current = started = _next;
        _next = null;
        _position = 0;
        return old;
    }

    /// <summary>Подмешать уходящий трек; true — сведение закончилось.</summary>
    private bool Blend(float[] block, int offset, int frames)
    {
        if (_mix.Length < frames * 2) _mix = new float[frames * 2];
        Array.Clear(_mix, 0, frames * 2);
        for (int got = 0, misses = 0; got < frames;)
        {
            int n = _tail!.Read(_mix, got, frames - got);
            if (n < 0 && ++misses < 8) continue;        // декодер на миг не успел
            if (n <= 0) break;                          // кончился раньше оценки — дальше тишина
            got += n;
        }
        for (int i = 0; i < frames; i++)
        {
            double angle = (_fadeAt + i + 0.5) / _fadeLength * (Math.PI / 2);
            float rise = (float)Math.Sin(angle), fall = (float)Math.Cos(angle);
            int at = (offset + i) * 2;
            block[at] = block[at] * rise + _mix[i * 2] * fall;
            block[at + 1] = block[at + 1] * rise + _mix[i * 2 + 1] * fall;
        }
        _fadeAt += frames;
        return _fadeAt >= _fadeLength;
    }
}
