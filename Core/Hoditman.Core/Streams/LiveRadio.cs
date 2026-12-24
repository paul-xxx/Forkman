using System;
using System.Threading;
using Hoditman.Core.Audio;

namespace Hoditman.Core.Streams;

/// <summary>Раскодированный звук одного соединения: стерео float на своей частоте.</summary>
public interface ILiveSound : IDisposable
{
    int Rate { get; }
    /// <summary>Файл известной длины: кончился — значит, доиграл, а не оборвался.</summary>
    bool Finite { get; }
    /// <summary>Ждёт данных из сети; 0 — соединение кончилось.</summary>
    int Read(float[] buffer, int frames);
}

public enum LiveState { Idle, Connecting, Playing, Failed, Finished }

/// <summary>
/// Поток для движка: свой поток выполнения качает и декодирует с запасом, звуковой только забирает готовое
/// и никогда не ждёт сеть — если данных нет, получает тишину. Обрыв — переподключение. Встали на паузу
/// надолго — соединение закрывается, а потом эфир продолжается с настоящего времени.
/// </summary>
public sealed class LiveRadio : IDisposable
{
    private const double Room = 12, Start = 1.5, Again = 3, Sleep = 15;

    private readonly Func<LiveRadio, CancellationToken, ILiveSound> _open;
    private readonly object _gate = new();
    private readonly float[] _ring;
    private readonly int _cap;
    private int _at, _count, _ramp;
    private bool _filling = true, _asleep, _running, _done, _disposed;
    private double _need = Start;
    private long _lastRead;
    private CancellationTokenSource _stop = new();

    public string Url { get; }
    public int Rate { get; }
    public LiveState State { get; private set; }
    /// <summary>Что звучит, как написала станция: обычно «Исполнитель - Песня».</summary>
    public string Song { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Codec { get; private set; } = "";
    public int Kbps { get; private set; }
    public string? Error { get; private set; }
    /// <summary>Сменились состояние, песня или сведения о станции. Приходит из фонового потока.</summary>
    public event Action? Changed;

    public LiveRadio(string url, int rate, Func<LiveRadio, CancellationToken, ILiveSound> open)
    {
        (Url, Rate, _open) = (url, rate, open);
        _cap = (int)(Room * rate);
        _ring = new float[_cap * 2];
    }

    public void SetSong(string song) { if (song == Song) return; Song = song; Changed?.Invoke(); }

    public void Describe(string? name, string? codec, int kbps)
    {
        if (!string.IsNullOrEmpty(name)) Name = name;
        if (!string.IsNullOrEmpty(codec)) Codec = codec;
        if (kbps > 0) Kbps = kbps;
        Changed?.Invoke();
    }

    private void Set(LiveState state) { if (State == state) return; State = state; Changed?.Invoke(); }

    /// <summary>Сколько секунд звука в запасе.</summary>
    public double Ready { get { lock (_gate) return _count / (double)Rate; } }

    /// <summary>Звуковой поток. 0 — эфир кончился или станция так и не ответила.</summary>
    public int Read(float[] buffer, int offset, int frames)
    {
        lock (_gate)
        {
            _lastRead = Environment.TickCount64;
            if (_disposed) return 0;
            if (_asleep) { _asleep = false; Forget(); Monitor.PulseAll(_gate); }
            if (!_running && !_done)
            {
                _running = true;
                var stop = _stop;
                new Thread(() => Work(stop)) { IsBackground = true, Name = "hoditman-radio" }.Start();
            }
            if (_count == 0 && _done) return 0;
            if (_filling && (_count >= _need * Rate || _done)) { _filling = false; _ramp = 0; }
            if (_filling || _count == 0)
            {
                if (!_filling) { _filling = true; _need = Again; }        // запас кончился: копим побольше, чем в начале
                Array.Clear(buffer, offset * 2, frames * 2);
                return frames;
            }
            int n = Math.Min(frames, _count), fade = Rate / 100;
            for (int i = 0; i < n; i++)
            {
                float g = _ramp < fade ? _ramp++ / (float)fade : 1f;       // начало и край запаса — без щелчка
                if (!_done && _count - i <= fade) g *= (_count - i) / (float)fade;
                int from = (_at + i) % _cap * 2, to = (offset + i) * 2;
                buffer[to] = _ring[from] * g;
                buffer[to + 1] = _ring[from + 1] * g;
            }
            _at = (_at + n) % _cap;
            _count -= n;
            Monitor.PulseAll(_gate);
            return n;
        }
    }

    private void Forget()
    {
        _at = _count = _ramp = 0;
        _filling = true;
        _need = Start;
    }

    /// <summary>Остановили: запас устарел. Следующий Read начнёт заново, в том числе после неудачи.</summary>
    public void Restart()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _stop.Cancel();
            _stop = new CancellationTokenSource();
            _running = _done = _asleep = false;
            Error = null;
            Forget();
            Monitor.PulseAll(_gate);
        }
    }

    private void Work(CancellationTokenSource own)
    {
        var stop = own.Token;
        var part = new float[2048 * 2];
        int fails = 0;
        bool ever = false, finished = false;
        while (!stop.IsCancellationRequested)
        {
            Set(LiveState.Connecting);
            bool heard = false, slept = false;
            try
            {
                using var sound = _open(this, stop);
                Resampler? resampler = null;
                int rate = 0;
                while (!stop.IsCancellationRequested)
                {
                    if (rate != sound.Rate)
                    {
                        rate = sound.Rate;
                        resampler = rate == Rate || rate <= 0 ? null : new Resampler(rate, Rate, sound.Read);
                    }
                    int n = resampler?.Read(part, 2048) ?? sound.Read(part, 2048);
                    if (n <= 0) { finished = sound.Finite && heard; break; }
                    if (!Push(part, n, sound.Finite, stop)) { slept = !stop.IsCancellationRequested; break; }
                    if (heard) continue;
                    heard = ever = true;
                    fails = 0;
                    Error = null;
                    Set(LiveState.Playing);
                }
            }
            catch (Exception ex) { if (!stop.IsCancellationRequested) Error = ex.Message; }
            if (stop.IsCancellationRequested) return;
            if (slept)
            {
                Set(LiveState.Idle);
                lock (_gate) while (_asleep && !stop.IsCancellationRequested) Monitor.Wait(_gate, 1000);
                continue;
            }
            if (finished || ++fails >= (ever ? 8 : 3))
            {
                lock (_gate) { if (stop.IsCancellationRequested) return; _done = true; _running = false; }
                Set(finished ? LiveState.Finished : LiveState.Failed);
                return;
            }
            stop.WaitHandle.WaitOne(Math.Min(8000, 500 << (fails - 1)));
        }
    }

    /// <summary>Сложить в запас, дождавшись места. false — звук никто не забирает: пауза.</summary>
    private bool Push(float[] part, int frames, bool finite, CancellationToken stop)
    {
        lock (_gate)
        {
            while (_cap - _count < frames)
            {
                if (stop.IsCancellationRequested) return false;
                if (!finite && Environment.TickCount64 - _lastRead > Sleep * 1000) { _asleep = true; return false; }
                Monitor.Wait(_gate, 500);
            }
            if (stop.IsCancellationRequested) return false;
            for (int i = 0; i < frames; i++)
            {
                int to = (_at + _count + i) % _cap * 2;
                _ring[to] = part[i * 2];
                _ring[to + 1] = part[i * 2 + 1];
            }
            _count += frames;
            return true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _stop.Cancel();
            Monitor.PulseAll(_gate);
        }
    }
}
