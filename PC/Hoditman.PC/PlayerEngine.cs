using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Hoditman.Core.Audio;
using Hoditman.Core.Library;
using Hoditman.Core.Sound;

namespace Hoditman.PC;

/// <summary>
/// Движок плеера: декодирование файла (ffmpeg → WAV float), DSP-цепочка из ядра,
/// потоковый вывод через WASAPI (обычный или прямой режим; запасной — waveOut). Обработка
/// идёт «на лету» блоками по 2048 кадров на частоте, которую выбрал вывод: в обычном режиме —
/// частота микшера Windows, в прямом — частота самого трека, если карта её умеет.
/// </summary>
public sealed class PlayerEngine : IDisposable
{
    public const int Channels = 2;
    private const double MaxDecodedBytes = 1.0e9;

    /// <summary>Частота обработки и вывода для текущего трека.</summary>
    public int SampleRate { get; private set; } = 48_000;

    private readonly DspChain _chain = new();
    private IAudioOutput _out;

    public PlayerEngine(OutputMode mode = OutputMode.Shared, string? device = null)
    {
        OutputMode = mode;
        OutputDevice = device ?? "";
        _out = CreateOutput(mode, OutputDevice);
    }

    public OutputMode OutputMode { get; private set; }
    public string OutputDevice { get; private set; }
    /// <summary>Чем сейчас играем: режим, частота, разрядность, устройство.</summary>
    public string OutputDescription => _out.Description;
    /// <summary>Почему пришлось отступить от выбранного режима (null — всё как выбрано).</summary>
    public string? OutputNote { get; private set; }

    private static IAudioOutput CreateOutput(OutputMode mode, string device)
    {
        try { return new WasapiOut(mode, device); }
        catch (Exception) { return new WaveOut(); }
    }

    /// <summary>
    /// Сменить режим/устройство. Трек продолжает с того же места; если меняется частота —
    /// перекодируется заново.
    /// </summary>
    public void SetOutput(OutputMode mode, string? device)
    {
        device ??= "";
        if (mode == OutputMode && device == OutputDevice) return;
        bool playing = IsPlaying;
        double pos = PositionSeconds;
        Stop();
        CancelNext();
        _out.Dispose();
        OutputMode = mode;
        OutputDevice = device;
        OutputNote = null;
        _out = CreateOutput(mode, device);
        if (!HasTrack) return;
        int rate = RateFor(Format);
        if (rate != SampleRate)
        {
            if (!Load(CurrentPath)) return;
        }
        SetPositionWhilePaused(pos);
        if (playing) Play();
    }
    private CancellationTokenSource? _cts;

    private int _seekFrame = -1;
    private readonly object _lock = new();
    private float[] _pending = new float[4096 * Channels];
    private long _framesFed;                 // сколько кадров реально ушло в драйвер
    private double _frozenPosition;           // позиция на момент паузы/остановки
    private int _pendingFrames;
    private int _pendingPos;

    public DspChain Chain => _chain;
    /// <summary>Счёт прослушиваний для «Износа трека».</summary>
    public TrackWear Wear { get; } = new();
    /// <summary>Настройки эффектов (восстанавливаются из сессии при запуске).</summary>
    public SoundSettings Settings { get; set; } = new();
    public double Volume { get; set; } = 0.9;
    private readonly TrackJoiner<TrackDeck> _join = new();
    private TrackDeck? _spare;                // следующий открыт заранее, но на другой частоте: в тот же поток не встанет
    private int _spareOutput;                 // частота вывода для него: на стыке спрашивать устройство уже нельзя
    private int _trackRate = 48_000;          // частота, на которой раскодированы и сшиты треки
    private Resampler? _resampler;            // из неё — в частоту вывода (null — они совпали)
    private TrackDeck? _started, _finished;
    private int _prepareRun;
    private string? _failedNext;
    private double _crossfade = 5;

    private int Frames => _join.Current?.Frames ?? 0;
    /// <summary>Играет поток (null — обычный файл).</summary>
    public Hoditman.Core.Streams.LiveRadio? Radio => _join.Current?.Radio;
    public bool HasTrack => Frames > 0 || Radio is not null;
    /// <summary>У потока что-то сменилось: связь, песня. Приходит из фонового потока.</summary>
    public event Action? RadioChanged;
    private double End => Radio is not null ? double.MaxValue : Math.Max(0, Duration);
    private readonly FastWind _wind = new();
    /// <summary>Ускоренный ход ленты; у эфира его нет.</summary>
    public bool Fast { set => _wind.On = value && Radio is null; }
    public double WindSpeed => _wind.Speed;
    public string CurrentPath => _join.Current?.Path ?? "";
    public TrackInfo? Track => _join.Current?.Track;
    /// <summary>Параметры потока (кодек, частота, разрядность) — для строки формата на экране.</summary>
    public TrackFormat Format => _join.Current?.Format ?? new TrackFormat();
    /// <summary>Путь к извлечённой обложке (null — обложки нет).</summary>
    public string? CoverPath => _join.Current?.CoverPath;
    /// <summary>Метаданные из тегов (если они есть в файле).</summary>
    public string TagTitle => _join.Current?.Tags.Title ?? "";
    public string TagArtist => _join.Current?.Tags.Artist ?? "";
    public string TagAlbum => _join.Current?.Tags.Album ?? "";
    public double Duration => Frames / (double)_trackRate;
    /// <summary>Фоновое декодирование закончено (длительность точная).</summary>
    public bool DecodeFinished => _join.Current?.Done ?? true;
    public bool IsPlaying => _cts is not null && !_cts.IsCancellationRequested && !_out.IsPaused;
    public string? LastError { get; private set; }
    /// <summary>Пик последнего обработанного блока (диагностика: слышно ли вообще что-то).</summary>
    public double LastBlockPeak { get; private set; }
    /// <summary>Сколько блоков прошло через DSP.</summary>
    public long BlocksProcessed { get; private set; }
    public event EventHandler? PositionChanged;
    /// <summary>Трек доиграл до конца (приходит из потока вывода).</summary>
    public event EventHandler? Ended;
    /// <summary>Без остановки зазвучал следующий трек (приходит из потока вывода).</summary>
    public event Action<TrackDeck>? Advanced;
    private bool _endedSignalled;

    /// <summary>
    /// Позиция считается по числу кадров, отданных драйверу, минус задержка буферов —
    /// так она монотонна и не зависит от того, в каких единицах драйвер отдаёт waveOutGetPosition.
    /// </summary>
    public double PositionSeconds
    {
        get
        {
            if (_cts is null) return Math.Clamp(_frozenPosition, 0, End);
            double fed = Interlocked.Read(ref _framesFed) / (double)_trackRate;
            double latency = _out.LatencyMs / 1000.0;
            return Math.Clamp(Math.Max(0, fed - latency), 0, End);
        }
    }

    /// <summary>Встать на позицию, не начиная играть (восстановление прошлой сессии).</summary>
    public void SetPositionWhilePaused(double seconds)
    {
        int frame = (int)Math.Clamp(seconds * _trackRate, 0, Math.Max(0, Frames - 1));
        _seekFrame = frame;
        _frozenPosition = frame / (double)_trackRate;
        Interlocked.Exchange(ref _framesFed, frame);
    }

    /// <summary>
    /// Частота обработки для трека. Он раскодируется в память целиком (float, стерео): длинный микс на
    /// 96/192 кГц занял бы гигабайты — такие играем на базовой частоте своей «семьи» (44,1 / 48 кГц).
    /// </summary>
    private int RateFor(TrackFormat format)
    {
        int rate = _out.PreferredRate(format.SampleRate);
        return rate > 48_000 && format.Duration * rate * Channels * sizeof(float) > MaxDecodedBytes
            ? _out.PreferredRate(rate % 11_025 == 0 ? 44_100 : 48_000) : rate;
    }

    /// <summary>
    /// Открыть трек. Декодирование потоковое: ffmpeg отдаёт float прямо в память (без
    /// временного WAV на диске), играть можно, как только готова первая секунда — остальное
    /// докодируется в фоне. Обложка и теги читаются параллельно. Если этот трек уже открыт заранее, берётся он.
    /// </summary>
    public bool Load(string path)
    {
        Stop();
        Interlocked.Increment(ref _prepareRun);
        LastError = null;
        try
        {
            if (OutputMode == OutputMode.Exclusive && _out is not WasapiOut { Exclusive: true })
            {
                // прошлый трек пришлось играть в обычном режиме (карта была занята) — пробуем снова
                _out.Dispose();
                _out = CreateOutput(OutputMode, OutputDevice);
                OutputNote = null;
            }
            var ready = _join.Next ?? _spare;
            if (ready is null || ready.Path != path || ready.SampleRate != DecodeRate(ready.Format))
            {
                // старый трек отпускаем до открытия нового: вместе они могли бы занять слишком много памяти
                Close(_join.Open(null));
                if (Hoditman.Core.Streams.RadioLink.Is(path))
                {
                    ready = new TrackDeck(path, DecodeRate(new TrackFormat { SampleRate = 48_000 }));
                    ready.Radio!.Changed += () => RadioChanged?.Invoke();
                }
                else
                {
                    var format = MediaProbe.Probe(path);
                    ready = new TrackDeck(path, format, DecodeRate(format));
                }
            }
            _wind.On = false;
            ready.Seek(0);
            SampleRate = RateFor(ready.Format);
            if (ReferenceEquals(_spare, ready)) _spare = null;
            Close(_join.Open(ready));
            CancelNext();
            SetTrackRate(ready.SampleRate);

            _chain.Configure(SampleRate);
            Enter(ready);
            Settings.ApplyTo(_chain);
            _chain.Reset();            // новый трек: эффекты сразу на местах, без памяти о прошлом
            Interlocked.Exchange(ref _framesFed, 0);
            _frozenPosition = 0;
            _endedSignalled = false;
            return true;
        }
        catch (Exception ex)
        {
            Close(_join.Open(null));
            CancelNext();
            LastError = ex.Message;
            return false;
        }
    }

    /// <summary>Что в цепочке зависит от трека. На стыке меняется на ходу, без сброса.</summary>
    private void Enter(TrackDeck deck)
    {
        // плёнка «по типу кассеты» звучит как та кассета, что нарисована для этого трека
        _chain.Tape.Cassette = deck.Track.Decision.Kind;
        // HFX: полоса среза и модель сети — по кодеку и битрейту, как в прошивке
        _chain.Hfx.SetSourceCodec(deck.Format.CodecName, deck.Format.BitRate, deck.Format.SampleRate);
        _chain.Chew.Unbreakable = deck.Radio is not null;
        Wear.Enabled = Settings.TrackWear;
        Wear.Begin(deck.WearKey, deck.Duration);
        _chain.Tape.SetTrack(deck.WearKey, deck.Duration, Wear.Plays);
    }

    /// <summary>
    /// На какой частоте раскодировать. Обычно на родной: соседние треки сшиваются отсчёт в отсчёт, и
    /// уже общий поток пересчитывается под вывод. Если пересчитывать каждый трек отдельно, фильтр на
    /// их краях видит тишину, и на стыке остаётся провал. DSD и выше 96 кГц — сразу на частоте вывода.
    /// </summary>
    private int DecodeRate(TrackFormat format)
    {
        int output = RateFor(format), own = format.SampleRate;
        if (own == output || own < 8_000 || own > 96_000) return output;
        return format.Duration * own * Channels * sizeof(float) > MaxDecodedBytes ? output : own;
    }

    private void SetTrackRate(int rate)
    {
        _trackRate = rate;
        _resampler = rate == SampleRate ? null : new Resampler(rate, SampleRate, (buffer, frames) => Pull(buffer, frames));
        ApplyJoin();
    }

    /// <summary>Сшитый поток на частоте треков (под _lock).</summary>
    private int Pull(float[] buffer, int frames) => _wind.Read(buffer, frames, _trackRate, Straight);

    private int Straight(float[] buffer, int frames)
    {
        int n = _join.Read(buffer, frames, out var started, out var finished);
        if (started is not null) _started = started;
        if (finished is not null) _finished = finished;
        return n;
    }

    private static void Close(params TrackDeck?[] decks)
    {
        foreach (var deck in decks) deck?.Close();
    }

    // ─── следующий трек ────────────────────────────────────────────────────
    /// <summary>Что между треками и сколько секунд длится сведение.</summary>
    public void SetJoin(JoinMode mode, double seconds)
    {
        _crossfade = seconds;
        _join.Mode = mode;
        ApplyJoin();
        if (mode == JoinMode.Off) CancelNext();
    }

    private void ApplyJoin() => _join.Overlap = (long)(_crossfade * _trackRate);

    /// <summary>Путь трека, который открыт (или открывается) следующим.</summary>
    public string? NextPath { get; private set; }

    /// <summary>
    /// Открыть следующий трек заранее. При сведении он идёт на частоте текущего (подгонит ffmpeg).
    /// Без сведения у каждого своя частота: в обычном выводе на стыке просто меняется пересчёт, а в
    /// прямом карту переключат на новую частоту — заранее открытый файл сократит эту паузу.
    /// </summary>
    /// <param name="gapless">Не сводить с текущим (соседи по альбому).</param>
    public void PrepareNext(string path, bool gapless)
    {
        if (path == NextPath || path == _failedNext || _join.Current is null) return;
        CancelNext();
        NextPath = path;
        int run = _prepareRun;
        bool blend = _join.Mode == JoinMode.Crossfade && !gapless;
        int rate = _trackRate;
        Task.Run(() =>
        {
            TrackDeck? deck = null;
            int output = 0;
            try
            {
                var format = MediaProbe.Probe(path);
                output = RateFor(format);
                deck = new TrackDeck(path, format, blend ? rate : DecodeRate(format));
            }
            catch (Exception ex)
            {
                _failedNext = path;
#if DEBUG
                _failedWhy = ex.Message;
#else
                _ = ex;
#endif
            }        // откроется (или сообщит об ошибке) обычным путём
            lock (_lock)
            {
                if (deck is null || run != _prepareRun) { deck?.Close(); return; }
                if (Wear.IsApart(deck.WearKey)) { _failedNext = path; deck.Close(); return; }        // разобранная не заиграет
                if (deck.SampleRate == _trackRate && (blend || output == SampleRate || _out is not WasapiOut { Exclusive: true })) Close(_join.Prepare(deck, gapless));
                else (_spare, _spareOutput) = (deck, output);
            }
        });
    }

    /// <summary>Следующий изменился (очередь, повтор, перемешивание) — заранее открытый не нужен.</summary>
    public void CancelNext()
    {
        Interlocked.Increment(ref _prepareRun);
        NextPath = null;
        lock (_lock)
        {
            Close(_join.Prepare(null));
            Close(_spare);
            _spare = null;
        }
    }

    /// <summary>
    /// Новые настройки эффектов — на ходу, без пересборки цепочки. Раньше здесь вызывался
    /// Configure (обнулял все фильтры, HFX и ограничитель) и выбрасывался уже обработанный
    /// кусок звука — каждое движение ползунка давало пропуск и щелчок, при ведении — хруст.
    /// Теперь эффекты сами плавно переходят к новым значениям.
    /// </summary>
    public void ApplySettings()
    {
        lock (_lock)
        {
            Wear.Enabled = Settings.TrackWear;
            _chain.Tape.Plays = Wear.Plays;
            Settings.ApplyTo(_chain);
        }
    }

    public void Play()
    {
        if (!HasTrack) return;
        if (_cts is not null)
        {
            _out.Resume();
            return;
        }

        if (_seekFrame >= 0)
        {
            Interlocked.Exchange(ref _framesFed, _seekFrame);
            MoveTo(_seekFrame);
            _seekFrame = -1;
        }

        _cts = new CancellationTokenSource();
        _out.Fill = Fill;
        if (!_out.Start(SampleRate) && !FallBack())
        {
            _cts = null;
            return;
        }
    }

    /// <summary>
    /// Выбранный вывод не открылся: прямой → обычный → совместимый waveOut. Частота трека
    /// остаётся прежней (обычный режим и waveOut пересчитают её сами).
    /// </summary>
    private bool FallBack()
    {
        string why = _out.LastError ?? Loc.T("out_device_not_opened");
        if (_out is WasapiOut { Exclusive: true })
        {
            _out.Dispose();
            _out = new WasapiOut(OutputMode.Shared, OutputDevice);
            _out.Fill = Fill;
            OutputNote = Loc.F("out_direct_unavailable", why);
            if (_out.Start(SampleRate)) return true;
            why = _out.LastError ?? why;
        }
        if (_out is WasapiOut)
        {
            _out.Dispose();
            _out = new WaveOut();
            _out.Fill = Fill;
            OutputNote = Loc.F("out_wasapi_unavailable", why);
            if (_out.Start(SampleRate)) return true;
        }
        LastError = Loc.F("out_open_failed", _out.LastError ?? why);
        return false;
    }

    public void Pause() => _out.Pause();

    public void Stop()
    {
        _frozenPosition = PositionSeconds;
        if (_cts is not null)
        {
            _cts.Cancel();
            _cts = null;
        }
        _out.Silence();
        lock (_lock) { _chain.Reset(); }
        MoveTo(0);
        lock (_lock) { _pendingFrames = 0; _pendingPos = 0; }
    }

    private void MoveTo(int frame)
    {
        _join.Current?.Seek(frame);
        Close(_join.Moved(frame));
        _wind.Reset();
        _resampler?.Reset();
        _endedSignalled = false;
    }

    public void Seek(double seconds)
    {
        if (Radio is not null) return;
        int frame = (int)Math.Clamp(seconds * _trackRate, 0, Math.Max(0, Frames - 1));
        bool wasPlaying = _cts is not null;
        Stop();
        _seekFrame = frame;
        // на паузе позиция должна сразу показывать новое место
        _frozenPosition = frame / (double)_trackRate;
        Interlocked.Exchange(ref _framesFed, frame);
        if (wasPlaying) Play();
    }

    private int Fill(float[] target, int frames)
    {
        if (_seekFrame >= 0)
        {
            MoveTo(_seekFrame);
            _seekFrame = -1;
        }

        // выводу нужен буфер любой длины (WASAPI: от сотен до тысяч кадров) — набираем его
        // из обработанных кусков по 2048, без вставок тишины посередине
        int written = 0;
        while (written < frames)
        {
            if (_pendingPos >= _pendingFrames && !Refill()) break;
            int available = Math.Min(frames - written, _pendingFrames - _pendingPos);
            Array.Copy(_pending, _pendingPos * Channels, target, written * Channels, available * Channels);
            _pendingPos += available;
            written += available;
        }
        if (written == 0) return 0;
        if (written < frames)
        {
            // хвост трека — добить тишиной, чтобы буфер не «дрожал» по длине
            Array.Clear(target, written * Channels, (frames - written) * Channels);
        }
        return frames;
    }

    /// <summary>Сшитый поток на частоте вывода: −1 — данных ещё нет, 0 — всё доиграло.</summary>
    private int Joined(int frames)
    {
        if (_resampler is null) return Pull(_pending, frames);
        int n = _resampler.Read(_pending, frames);
        return n == 0 && !_resampler.Ended ? -1 : n;
    }

    private bool Refill()
    {
        const int chunkFrames = 2048;
        if (_pending.Length < chunkFrames * Channels) Array.Resize(ref _pending, chunkFrames * Channels);

        int n;
        TrackDeck? started, finished;
        lock (_lock)
        {
            _started = _finished = null;
            n = Joined(chunkFrames);
            if (n == 0 && _spare is { } other && (_spareOutput == SampleRate || _out is not WasapiOut { Exclusive: true }))
            {
                // у следующего другая частота, но вывод тот же: поток не прерывается, меняется только пересчёт
                _spare = null;
                _finished = _join.Current;
                Close(Array.FindAll(_join.Open(other), d => d != _finished));
                SetTrackRate(other.SampleRate);
                _started = other;
                n = Joined(chunkFrames);
            }
            started = _started;
            finished = _finished;
            if (started is not null)
            {
                NextPath = null;
                Enter(started);
            }
        }
        finished?.Close();
        if (n < 0)
        {
            // декодер ещё не дошёл сюда (сразу после открытия или перемотки вперёд) —
            // короткая тишина, позиция не двигается
            Array.Clear(_pending, 0, 256 * Channels);
            _pendingFrames = 256;
            _pendingPos = 0;
            return true;
        }
        if (n == 0)
        {
            if (!_endedSignalled)
            {
                _endedSignalled = true;
                Ended?.Invoke(this, EventArgs.Empty);
            }
            return false;
        }
        long position = _join.Position;
#if DEBUG
        Tap?.Invoke(_pending, n);
#endif
        float volume = (float)Volume;

        lock (_lock)
        {
            _chain.Tape.Position = Math.Max(0, position / (double)_trackRate - n / (double)SampleRate);
            double to = position / (double)_trackRate, from = Math.Max(0, to - n / (double)SampleRate);
            Wear.Approach(_chain.Chew, from, to);
            _chain.ProcessInterleaved(_pending.AsSpan(0, n * Channels));
            Wear.Remember(_chain.Chew, from);
            if (Wear.Advance(n / (double)SampleRate)) _chain.Tape.Plays = Wear.Plays;
            // уровни для полосок — до регулятора громкости: индикатор показывает музыку,
            // а не положение ползунка (тихо или без звука полоски всё равно живые)
            MeasureBands(n);
            double peak = 0;
            for (int i = 0; i < n * Channels; i++)
            {
                float v = _pending[i] * volume;
                if (Math.Abs(v) > peak) peak = Math.Abs(v);
                _pending[i] = Math.Clamp(v, -1f, 1f);
            }
            LastBlockPeak = peak;
            BlocksProcessed++;
        }

        Interlocked.Exchange(ref _framesFed, position);
        if (started is not null) Advanced?.Invoke(started);      // когда позиция уже отсчитывается от его начала
        _pendingFrames = n;
        _pendingPos = 0;
        PositionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

#if DEBUG
    /// <summary>Автотест: звук после стыка треков, до эффектов.</summary>
    internal Action<float[], int>? Tap;
    internal string JoinState => $"{_join.Mode}, поток {_trackRate}→{SampleRate}, готов {_join.Next?.SampleRate}, запасной {_spare?.SampleRate}, не открылся {_failedNext} {_failedWhy}";
    private string? _failedWhy;
#endif

    // уровни трёх полос для «живых» полосок у играющего трека: низ / середина / верх
    private float _lpLow, _lpMid;
    private readonly float[] _levels = new float[3];

    public float[] Levels
    {
        get { if (!IsPlaying) return new float[3]; lock (_levels) return (float[])_levels.Clone(); }
    }

    private void MeasureBands(int frames)
    {
        if (frames <= 0) return;
        float aLow = 1f - (float)Math.Exp(-2 * Math.PI * 250 / SampleRate);
        float aMid = 1f - (float)Math.Exp(-2 * Math.PI * 2500 / SampleRate);
        double low = 0, mid = 0, high = 0;
        for (int i = 0; i < frames; i++)
        {
            float m = (_pending[2 * i] + _pending[2 * i + 1]) * 0.5f;
            _lpLow += aLow * (m - _lpLow);
            _lpMid += aMid * (m - _lpMid);
            float l = _lpLow, md = _lpMid - _lpLow, h = m - _lpMid;
            low += l * l; mid += md * md; high += h * h;
        }
        lock (_levels)
        {
            _levels[0] = (float)Math.Sqrt(low / frames);
            _levels[1] = (float)Math.Sqrt(mid / frames);
            _levels[2] = (float)Math.Sqrt(high / frames);
        }
    }

    public void Dispose()
    {
        Stop();
        CancelNext();
        Close(_join.Open(null));
        _out.Dispose();
    }
}
