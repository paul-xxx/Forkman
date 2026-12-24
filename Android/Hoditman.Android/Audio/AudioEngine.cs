using System;
using Stream = System.IO.Stream;
using System.Threading;
using Android.Media;
using Hoditman.Core.Sound;

namespace Hoditman.Droid.Audio;

/// <summary>
/// Движок плеера на Android: декодер (платформенный MediaCodec или свой) → DSP-цепочка
/// <see cref="DspChain"/> → AudioTrack. Обработка идёт блоками по 2048 кадров на частоте файла —
/// ровно как в Windows-плеере (там блоки идут в WASAPI/waveOut), поэтому все эффекты порта
/// работают теми же классами <c>Hoditman.Core</c> и дают тот же звук.
/// Отличия от Windows: вывод через AudioTrack (без эксклюзивного режима) и нет ffmpeg —
/// форматы платформы декодирует MediaCodec, WAV/AIFF/DSD — свои читалки.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    public const int Channels = 2;
    public const int ChunkFrames = 2048;

    private readonly object _lock = new();
    private readonly DspChain _chain = new();

    /// <summary>
    /// Один запуск звукового потока. Флаг остановки и декодер принадлежат запуску, а не движку:
    /// раньше общий флаг сбрасывался следующим Play, и при быстром переключении недобитый поток
    /// прошлого трека оживал и писал звук вместе с новым.
    /// </summary>
    private sealed class Run
    {
        /// <summary>Сшитые треки. Свой у каждой загрузки: застрявший поток не держит новую.</summary>
        public required TrackJoiner<TrackFeed> Join { get; init; }
        public volatile bool Stop;
        /// <summary>Поток не успел выйти вовремя: декодер закроет он сам, когда закончит.</summary>
        public volatile bool Orphan;
    }

    /// <summary>Управление (Load / Play / Stop) — по одному: жмут из интерфейса, шторки и гарнитуры.</summary>
    private readonly object _control = new();
    private Thread? _thread;
    private Run? _run;
    private volatile bool _paused;
    private volatile bool _seekPending;
    private volatile bool _finished;          // декодер дошёл до конца файла (поток уже завершён)
    private double _seekSeconds;

    private TrackFeed? _feed;                 // что играет сейчас
    private TrackJoiner<TrackFeed> _join = new();
    private TrackFeed? _spare;                // следующий открыт, но на другой частоте: для него AudioTrack откроется заново
    private TrackFeed? _seekFor;              // к какому треку относится перемотка
    private int _prepareRun;
    private JoinMode _joinMode = JoinMode.Gapless;
    private double _crossfade = 5;
    private long _framesFed;
    private double _frozenPosition;
    private double _anchor;                   // позиция не может быть меньше места последней перемотки
    private volatile int _bufferFrames;
    private volatile int _latencyFrames;      // сколько записанного ещё не прозвучало

    /// <summary>
    /// Плеер не на экране: телефон придерживает процессор, поэтому запас звука — около секунды.
    /// На экране запас короткий, иначе эквалайзер и громкость откликались бы с опозданием.
    /// </summary>
    public bool Background { get; set; }

    public DspChain Chain => _chain;
    /// <summary>Счёт прослушиваний для «Износа трека».</summary>
    public TrackWear Wear { get; } = new();
    public SoundSettings Settings { get; set; } = new();
    public TrackFormat Format { get; private set; } = new();
    public string? CurrentPath { get; private set; }
    public AudioSource? Source { get; private set; }
    public int SampleRate { get; private set; } = 48_000;
    public double Volume { get; set; } = 0.9;

    /// <summary>
    /// «Играет» — по намерению, а не по состоянию AudioTrack: сразу после нажатия Play
    /// кнопка уже показывает паузу, даже если звуковой поток ещё не проснулся.
    /// </summary>
    public bool IsPlaying => _thread is not null && !_paused;
    public bool IsPaused => _paused;
    public bool HasTrack => _feed is not null && (Duration > 0 || Radio is not null);
    /// <summary>Играет поток (null — обычный файл).</summary>
    public Hoditman.Core.Streams.LiveRadio? Radio => _feed?.Radio;
    /// <summary>У потока что-то сменилось: связь, песня. Приходит из фонового потока.</summary>
    public event Action? RadioChanged;
    private readonly Hoditman.Core.Audio.FastWind _wind = new();
    /// <summary>Ускоренный ход ленты; у эфира его нет.</summary>
    public bool Fast { set => _wind.On = value && Radio is null; }
    public double WindSpeed => _wind.Speed;
    public string? LastError { get; private set; }
    public double LastBlockPeak { get; private set; }
    public long BlocksProcessed { get; private set; }
    /// <summary>Что играет прямо сейчас: AudioTrack, частота, разрядность (для экрана настроек).</summary>
    public string OutputDescription =>
        Tr.F(Resource.String.output_desc, (int)(SampleRate / 1000.0 * 10) / 10.0);

    public double Duration => _feed is null ? 0 : _durationSeconds;
    private double _durationSeconds;

    public event EventHandler? PositionChanged;
    public event EventHandler? Ended;
    /// <summary>Без остановки зазвучал следующий трек.</summary>
    public event Action<TrackFeed>? Advanced;
    public event EventHandler? StateChanged;

    public double PositionSeconds
    {
        get
        {
            double max = Radio is not null ? double.MaxValue : Math.Max(0, Duration);
            // остановлен, на паузе или ждёт перемотки — показываем запомненное место
            if (_thread is null || _paused || _seekPending) return Math.Clamp(_frozenPosition, 0, max);
            double fed = Interlocked.Read(ref _framesFed) / (double)SampleRate;
            double latency = SampleRate > 0 ? _latencyFrames / (double)SampleRate : 0;
            return Math.Clamp(Math.Max(_anchor, fed - latency), 0, max);
        }
    }

    /// <summary>Встать на позицию, не начиная играть (восстановление прошлой сессии).</summary>
    public void SetPositionWhilePaused(double seconds) => Seek(seconds);

    /// <summary>
    /// Открыть трек: выбираем декодер, готовим цепочку под частоту и разрядность файла.
    /// Возвращает false — файл не открылся (причина в <see cref="LastError"/>).
    /// </summary>
    public bool Load(AudioSource source, TrackFormat format, string wearKey = "", Hoditman.Core.Cassette.CassetteKind cassette = Hoditman.Core.Cassette.CassetteKind.Chf)
    {
        lock (_control)
        {
            Stop();
            Close();
            LastError = null;
            _finished = false;
            try
            {
                var decoder = CreateDecoder(source);
                var feed = new TrackFeed(decoder, format.Duration) { Source = source, Format = format, WearKey = wearKey, Cassette = cassette };
                if (feed.Radio is { } radio) radio.Changed += () => RadioChanged?.Invoke();
                _wind.On = false;
                _wind.Reset();
                SampleRate = decoder.SampleRate > 0 ? decoder.SampleRate : 44_100;
                _join = new TrackJoiner<TrackFeed> { Mode = _joinMode, Overlap = (long)(_crossfade * SampleRate) };
                _join.Open(feed);

                lock (_lock)
                {
                    _chain.Configure(SampleRate);
                _chain.Configure(SampleRate);
                    Enter(feed);
                    Settings.ApplyTo(_chain);
                    Settings.ApplyTo(_chain);
                    _chain.Reset();               // звук прошлого трека в новый не переходит
                    _lpLow = _lpMid = 0;
                }

                Interlocked.Exchange(ref _framesFed, 0);
                _frozenPosition = 0;
                _anchor = 0;
                _seekSeconds = 0;
                _seekPending = false;
                _feed = feed;                     // последним: с этого момента Play разрешён
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Files.Log("load: " + ex.Message);
                Close();
                return false;
            }
        }
    }

    /// <summary>Что в цепочке и на экране зависит от трека. На стыке меняется на ходу, без сброса эффектов (под _lock).</summary>
    private void Enter(TrackFeed feed)
    {
        Format = feed.Format;
        Source = feed.Source;
        CurrentPath = feed.Source.FilePath;
        _durationSeconds = feed.Duration;
        // плёнка «по типу кассеты» звучит как та кассета, что нарисована для этого трека
        _chain.Tape.Cassette = feed.Cassette;
        // HFX: полоса среза и модель сети — по кодеку и битрейту, как в прошивке
        _chain.Hfx.SetSourceCodec(feed.Format.CodecName, feed.Format.BitRate, feed.Format.SampleRate);
        _chain.Chew.Unbreakable = feed.Radio is not null;
        Wear.Enabled = Settings.TrackWear;
        Wear.Begin(feed.WearKey, feed.Duration);
        _chain.Tape.SetTrack(feed.WearKey, feed.Duration, Wear.Plays);
    }

    // ─── следующий трек ──────────────────────────────────────────────────────
    /// <summary>Что между треками и сколько секунд длится сведение.</summary>
    public void SetJoin(JoinMode mode, double seconds)
    {
        _joinMode = mode;
        _crossfade = seconds;
        _join.Mode = mode;
        _join.Overlap = (long)(seconds * SampleRate);
        if (mode == JoinMode.Off) CancelNext();
    }

    /// <summary>
    /// Открыть следующий трек заранее (в фоне). На той же частоте он встанет вплотную. При сведении
    /// другая частота пересчитывается в текущую; без сведения для неё откроется новый AudioTrack.
    /// </summary>
    /// <param name="gapless">Не сводить с текущим (соседи по альбому).</param>
    /// <param name="info">Вернётся в <see cref="Advanced"/>, когда трек зазвучит.</param>
    public void PrepareNext(AudioSource source, TrackFormat format, string wearKey, Hoditman.Core.Cassette.CassetteKind cassette, bool gapless, object? info)
    {
        int run = Volatile.Read(ref _prepareRun);
        var join = _join;
        int rate = SampleRate;
        var decoder = CreateDecoder(source);
        if (decoder.SampleRate != rate && _joinMode == JoinMode.Crossfade && !gapless) decoder = new ResamplingDecoder(decoder, rate);
        var feed = new TrackFeed(decoder, format.Duration) { Source = source, Format = format, WearKey = wearKey, Cassette = cassette, Info = info };
        feed.Prefetch(ChunkFrames * 4);
        lock (_lock)
        {
            if (run != _prepareRun || join != _join) { feed.Dispose(); return; }
            if (feed.SampleRate == rate) Dispose(join.Prepare(feed, gapless));
            else { _spare?.Dispose(); _spare = feed; }
        }
    }

    /// <summary>Следующий изменился (очередь, повтор, перемешивание) — заранее открытый не нужен.</summary>
    public void CancelNext()
    {
        lock (_lock)
        {
            _prepareRun++;
            Dispose(_join.Prepare(null));
            _spare?.Dispose();
            _spare = null;
        }
    }

    private static void Dispose(params TrackFeed?[] feeds)
    {
        foreach (var feed in feeds) feed?.Dispose();
    }

    /// <summary>Кодек закрывается миллисекунды — звуковой поток их не ждёт.</summary>
    private static void DisposeLater(params TrackFeed?[] feeds)
    {
        if (Array.Exists(feeds, f => f is not null)) ThreadPool.QueueUserWorkItem(_ => Dispose(feeds));
    }

    internal static IAudioDecoder CreateDecoder(AudioSource source)
    {
        if (source.StreamUrl is { } url) return new LiveDecoder(url);
        // 1) свои читалки: WAV/AIFF/DSD — платформа их либо не открывает, либо теряет разрядность
        var extension = System.IO.Path.GetExtension(source.DisplayName).ToLowerInvariant();
        bool wantOwn = extension is ".wav" or ".aif" or ".aiff" or ".aifc" or ".dsf" or ".dff";
        if (wantOwn)
        {
            var stream = source.OpenStream();
            var head = new byte[12];
            int got = 0;
            while (got < head.Length)
            {
                int n = stream.Read(head, got, head.Length - got);
                if (n <= 0) break;
                got += n;
            }
            stream.Position = 0;
            if (PcmFileDecoder.Supports(head)) return new PcmFileDecoder(stream);
            if (DsdDecoder.Supports(head)) return DsdDecoder.Open(stream);
            stream.Dispose();
        }
        // 2) FLAC — свой: системные декодеры теряют конец трека, без пауз с ними не сыграть
        if (extension == ".flac" || source.Mime.Contains("flac", StringComparison.OrdinalIgnoreCase))
        {
            System.IO.Stream? stream = null;
            try
            {
                stream = source.OpenStream();
                return new FlacFileDecoder(new Hoditman.Core.Audio.FlacDecoder(stream));
            }
            catch (Exception ex)
            {
                // 32 бита, FLAC внутри другого контейнера, поток без перемотки
                Files.Log("flac: " + ex.Message + ", using the system decoder");
                stream?.Dispose();
            }
        }
        // 3) всё остальное — MediaCodec
        return new MediaCodecDecoder(source);
    }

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
        lock (_control)
        {
            if (_feed is null) return;
            var running = _thread;
            if (running is not null && running.IsAlive)
            {
                _paused = false;
            }
            else
            {
                // трек доигран до конца: Play начинает его заново (если не было перемотки)
                if (_finished && !_seekPending) RequestSeek(0);
                _finished = false;
                _paused = false;
                var run = new Run { Join = _join };
                var thread = new Thread(() => AudioLoop(run))
                {
                    IsBackground = true,
                    Name = "hoditman-audio",
                    Priority = ThreadPriority.AboveNormal
                };
                _run = run;
                _thread = thread;
                thread.Start();
            }
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Pause()
    {
        if (_thread is null) return;
        _frozenPosition = PositionSeconds;
        _paused = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Стоп как в Windows-плеере: звук молчит, следующий Play начнёт трек с начала.</summary>
    public void Stop()
    {
        lock (_control)
        {
            var thread = _thread;
            var run = _run;
            if (thread is not null && run is not null)
            {
                run.Stop = true;
                bool exited = true;
                try { exited = thread.Join(1500); } catch (Exception) { }
                if (!exited)
                {
                    // поток застрял в кодеке: он сам закроет свой декодер, новый трек его не ждёт
                    run.Orphan = true;
                    Files.Log("audio loop: previous run did not stop in time");
                    _feed = null;
                    _join = new TrackJoiner<TrackFeed>();
                    _durationSeconds = 0;
                }
                _thread = null;
                _run = null;
            }
            lock (_lock) { _chain.Reset(); }
            _paused = false;
            _finished = false;
            if (_feed is not null) RequestSeek(0);
            else
            {
                _seekPending = false;
                _frozenPosition = 0;
                _anchor = 0;
                Interlocked.Exchange(ref _framesFed, 0);
            }
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Seek(double seconds)
    {
        if (_feed is null || Radio is not null) return;
        // после конца трека перемотка снова «оживляет» его: Play продолжит с нового места
        _finished = false;
        RequestSeek(seconds);
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RequestSeek(double seconds)
    {
        double clamped = Math.Clamp(seconds, 0, Math.Max(0, Duration));
        _seekSeconds = clamped;
        _frozenPosition = clamped;
        _anchor = clamped;
        Interlocked.Exchange(ref _framesFed, (long)(clamped * SampleRate));
        _seekFor = _feed;
        _seekPending = true;
    }

    /// <summary>±10 секунд (⏪ / ⏩ на экране кассеты).</summary>
    public void SeekRelative(double seconds) => Seek(PositionSeconds + seconds);

    // ─── звуковой поток ──────────────────────────────────────────────────────
    private void AudioLoop(Run run)
    {
        bool reachedEnd = false;
        AudioTrack? track = null;
        bool statePlaying = false;
        var block = new float[ChunkFrames * Channels];
        long written = 0;                         // сколько кадров записано в этот AudioTrack
        int fadeIn = FadeFrames;                  // первые миллисекунды — плавно, без щелчка
        int gaps = 0;                             // недогрузок уже записано в журнал
        bool? roomy = null;                       // какой запас сейчас у AudioTrack
        TrackFeed? startedNow = null, finishedNow = null;
        int Pull(float[] to, int count)
        {
            int n = run.Join.Read(to, count, out var s, out var f);
            startedNow = s ?? startedNow;
            if (f is not null) { DisposeLater(finishedNow); finishedNow = f; }
            return n;
        }
        try
        {
            // приоритет звукового потока Android (как у AudioTrack-клиентов в системных плеерах):
            // без него на Samsung фоновые задачи вытесняют декодер и звук «троит»
            try { Android.OS.Process.SetThreadPriority(Android.OS.ThreadPriority.Audio); }
            catch (Exception) { }
            _runPeak = _runSum = 0;
            _runSamples = 0;
            track = CreateTrack();

            while (!run.Stop)
            {
                if (_paused)
                {
                    // пауза без Flush: буфер AudioTrack доиграет с того же места после снятия паузы
                    if (statePlaying)
                    {
                        try { track.Pause(); } catch (Exception) { }
                        statePlaying = false;
                    }
                    Thread.Sleep(15);
                    continue;
                }

                if (_seekPending)
                {
                    DoSeek(run, track);
                    written = 0;
                    statePlaying = false;
                    fadeIn = FadeFrames;
                }

                if (!statePlaying)
                {
                    track.Play();
                    statePlaying = true;
                }

                if (roomy != Background)
                {
                    roomy = Background;
                    Reserve(track, roomy.Value);
                }
                long before = System.Environment.TickCount64;
                int frames = _wind.Read(block, ChunkFrames, SampleRate, Pull);
                TrackFeed? started = startedNow, finished = finishedNow;
                startedNow = finishedNow = null;
                long decoded = System.Environment.TickCount64;
                DisposeLater(finished);
                if (run.Stop) break;
                if (started is not null) Start(started);
                if (frames <= 0 && TakeSpare(run) is { } other)
                {
                    // следующий трек на другой частоте: пока доигрывает хвост, его начало уже лежит в новом AudioTrack
                    var next = CreateTrack();
                    long ahead = 0;
                    fadeIn = 0;
                    for (int i = 0; i < 2 && !run.Stop; i++)
                    {
                        int n = run.Join.Read(block, ChunkFrames, out _, out _);
                        if (n <= 0) break;
                        Process(run, block, n, ref fadeIn);
                        next.Write(block, 0, n * Channels, WriteMode.Blocking);
                        ahead += n;
                    }
                    Drain(run, track, written, untilPause: false);
                    next.Play();
                    Files.Log($"next track at {SampleRate} Hz, {ahead} frames were ready");
                    var old = track;
                    track = next;
                    written = ahead;
                    gaps = 0;
                    roomy = null;
                    ThreadPool.QueueUserWorkItem(_ => { try { old.Release(); } catch (Exception) { } });
                    if (!_seekPending) Interlocked.Exchange(ref _framesFed, run.Join.Position);
                    Announce(other);
                    continue;
                }
                if (frames <= 0)
                {
                    // декодер дошёл до конца: даём AudioTrack доиграть хвост, потом сообщаем
                    Drain(run, track, written, untilPause: true);
                    // во время «доигрывания» перемотали или поставили на паузу — продолжаем цикл
                    if (!run.Stop && (_seekPending || _paused)) continue;
                    reachedEnd = !run.Stop;
                    break;
                }
                Process(run, block, frames, ref fadeIn);
                if (run.Stop) break;
                long processed = System.Environment.TickCount64;

                int sent = track.Write(block, 0, frames * Channels, WriteMode.Blocking);
                if (sent < 0)
                {
                    // выход пропал (отключились Bluetooth-наушники): открываем заново, не теряя блок
                    Files.Log($"audiotrack: write error {sent}, reopening");
                    try { track.Release(); } catch (Exception) { }
                    track = CreateTrack();
                    written = 0;
                    gaps = 0;
                    roomy = null;
                    track.Play();
                    if (track.Write(block, 0, frames * Channels, WriteMode.Blocking) < 0)
                        throw new InvalidOperationException("AudioTrack: " + sent);
                }
                if (run.Stop) break;
                written += frames;
                _latencyFrames = (int)Math.Clamp(written - (uint)track.PlaybackHeadPosition, 0, _bufferFrames);
                int now = track.UnderrunCount;
                if (now > gaps)
                {
                    // звук прервался: чем были заняты — чтением файла, эффектами или потоку не дали процессор
                    Files.Log($"audiotrack: gap {now}, background {Background}, decode {decoded - before} ms, effects {processed - decoded} ms");
                    gaps = now;
                }
                if (!_seekPending) Interlocked.Exchange(ref _framesFed, run.Join.Position);
                if (started is not null) Announce(started);      // когда позиция уже отсчитывается от его начала
                PositionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Files.Log("audio loop: " + ex);
        }
        finally
        {
            if (_runSamples > 0 && !run.Orphan)
                Files.Log(System.FormattableString.Invariant($"run: {_runSamples / 2.0 / SampleRate:F1} s, peak {_runPeak:F3}, dc {_runSum / _runSamples:F5}"));
            int underruns = 0;
            try { underruns = track?.UnderrunCount ?? 0; } catch (Exception) { }
            if (underruns > 0) Files.Log($"audiotrack: {underruns} underruns in this run");
            if (_chain.Faults != _loggedFaults)
            {
                _loggedFaults = _chain.Faults;
                Files.Log($"dsp: {_loggedFaults} blocks with NaN/Inf since start");
            }
            try { track?.Pause(); track?.Flush(); } catch (Exception) { }
            try { track?.Release(); } catch (Exception) { }

            if (run.Orphan)
            {
                // движок давно играет другое: своё закрываем сами, общее состояние не трогаем
                Dispose(run.Join.Open(null));
            }
            else
            {
                if (reachedEnd)
                {
                    _finished = true;
                    _frozenPosition = Math.Max(0, Duration);
                    _anchor = _frozenPosition;
                }
                else if (!_seekPending)
                {
                    _frozenPosition = PositionSecondsRaw();
                }
                // поток больше не играет: обнуляем ссылку, чтобы Play() запустил новый
                Interlocked.CompareExchange(ref _thread, null, Thread.CurrentThread);
                ThreadPool.QueueUserWorkItem(_ => StateChanged?.Invoke(this, EventArgs.Empty));
                if (reachedEnd) ThreadPool.QueueUserWorkItem(_ => Ended?.Invoke(this, EventArgs.Empty));
            }
        }
    }

#if TESTBUILD
    /// <summary>Звук после стыка треков, до эффектов.</summary>
    internal Action<float[], int>? Tap;
#endif
    private const int FadeFrames = 441;           // ≈ 10 мс
    private long _loggedFaults;
    // итог запуска для журнала: пик и постоянная составляющая (у здоровой музыки ≈ 0)
    private double _runPeak, _runSum;
    private long _runSamples;

    private double PositionSecondsRaw()
    {
        double fed = Interlocked.Read(ref _framesFed) / (double)SampleRate;
        double latency = SampleRate > 0 ? _latencyFrames / (double)SampleRate : 0;
        return Math.Clamp(Math.Max(_anchor, fed - latency), 0, Radio is not null ? double.MaxValue : Math.Max(0, Duration));
    }

    private void Start(TrackFeed feed)
    {
        lock (_lock)
        {
            Enter(feed);
            _feed = feed;
            _anchor = 0;
        }
    }

    private void Announce(TrackFeed feed) => ThreadPool.QueueUserWorkItem(_ => Advanced?.Invoke(feed));

    /// <summary>Текущий доиграл, а следующий открыт на другой частоте — перевести на неё всю цепочку.</summary>
    private TrackFeed? TakeSpare(Run run)
    {
        lock (_lock)
        {
            if (_spare is not { } feed || _seekPending || run.Stop) return null;
            _spare = null;
            DisposeLater(run.Join.Open(feed));
            SampleRate = feed.SampleRate;
            run.Join.Overlap = (long)(_crossfade * SampleRate);
            _chain.Configure(SampleRate);
            _chain.Reset();
            _lpLow = _lpMid = 0;
            Enter(feed);
            _feed = feed;
            _anchor = 0;
            Interlocked.Exchange(ref _framesFed, 0);
            return feed;
        }
    }

    /// <summary>Ждём, пока AudioTrack проиграет то, что уже записано (иначе обрезается хвост трека).</summary>
    private void Drain(Run run, AudioTrack track, long written, bool untilPause)
    {
        if (SampleRate <= 0) return;
        int waitedMs = 0;
        int limitMs = (int)(_bufferFrames * 1000.0 / SampleRate) + 400;
        int lastHead = -1;
        while (!run.Stop && !(untilPause && _paused) && !_seekPending && waitedMs < limitMs)
        {
            int head;
            try { head = track.PlaybackHeadPosition; } catch (Exception) { break; }
            if (written > 0 && head >= written) break;
            if (head == lastHead && waitedMs > _bufferFrames * 1000.0 / SampleRate) break;
            lastHead = head;
            Thread.Sleep(5);
            waitedMs += 5;
        }
    }

    private void Process(Run run, float[] _block, int frames, ref int fadeIn)
    {
        lock (_lock)
        {
            _chain.Tape.Position = Math.Max(0, run.Join.Position - frames) / (double)SampleRate;
#if TESTBUILD
            Tap?.Invoke(_block, frames);
#endif
            double to = run.Join.Position / (double)SampleRate, from = Math.Max(0, to - frames / (double)SampleRate);
            Wear.Approach(_chain.Chew, from, to);
            _chain.ProcessInterleaved(_block.AsSpan(0, frames * Channels));
            Wear.Remember(_chain.Chew, from);
            if (Wear.Advance(frames / (double)SampleRate)) _chain.Tape.Plays = Wear.Plays;
            // уровни для полосок — до регулятора громкости: индикатор показывает музыку, а не ползунок
            MeasureBands(_block, frames);
            float volume = (float)Volume;
            double peak = 0;
            for (int i = 0; i < frames * Channels; i++)
            {
                float v = _block[i] * volume;
                if (fadeIn > 0)
                {
                    v *= 1f - fadeIn / (float)FadeFrames;
                    if ((i & 1) == 1) fadeIn--;
                }
                double abs = Math.Abs(v);
                if (abs > peak) peak = abs;
                _block[i] = Math.Clamp(v, -1f, 1f);
            }
            LastBlockPeak = peak;
            _runPeak = Math.Max(_runPeak, peak);
            for (int i = 0; i < frames * Channels; i++) _runSum += _block[i];
            _runSamples += frames * Channels;
            BlocksProcessed++;
        }
    }

    // ── уровни трёх полос для «живых» полосок в списке (низ / середина / верх) ──
    private float _lpLow, _lpMid;
    private readonly float[] _levels = new float[3];

    /// <summary>Среднеквадратичный уровень последнего блока: [0] — до ~250 Гц, [1] — 250 Гц…2,5 кГц, [2] — выше.</summary>
    public float[] Levels
    {
        get
        {
            if (!IsPlaying) return new float[3];
            lock (_levels) return (float[])_levels.Clone();
        }
    }

    private void MeasureBands(float[] _block, int frames)
    {
        float aLow = 1f - (float)Math.Exp(-2 * Math.PI * 250 / SampleRate);
        float aMid = 1f - (float)Math.Exp(-2 * Math.PI * 2500 / SampleRate);
        double low = 0, mid = 0, high = 0;
        for (int i = 0; i < frames; i++)
        {
            float m = (_block[2 * i] + _block[2 * i + 1]) * 0.5f;
            _lpLow += aLow * (m - _lpLow);
            _lpMid += aMid * (m - _lpMid);
            float l = _lpLow, md = _lpMid - _lpLow, h = m - _lpMid;
            low += l * l;
            mid += md * md;
            high += h * h;
        }
        if (frames <= 0) return;
        lock (_levels)
        {
            _levels[0] = (float)Math.Sqrt(low / frames);
            _levels[1] = (float)Math.Sqrt(mid / frames);
            _levels[2] = (float)Math.Sqrt(high / frames);
        }
    }

    private AudioTrack CreateTrack()
    {
        int rate = SampleRate;
        int min = AudioTrack.GetMinBufferSize(rate, ChannelOut.Stereo, Encoding.PcmFloat);
        // запас: не меньше 4 блоков DSP и 3 системных минимумов (на S21 Ultra ≈ 300 мс).
        // 2 блока (~93 мс) было мало — паузы сборщика мусора и тяжёлые эффекты (HFX, RXT)
        // на Exynos/Snapdragon 888 давали недогрузку и треск
        _shortFrames = Math.Max(min * 3 / (Channels * sizeof(float)), ChunkFrames * 4);
        // место сразу под длинный запас; сколько из него занимать, решает Reserve
        int bytes = Math.Max(_shortFrames, rate) * Channels * sizeof(float);
        var format = new AudioFormat.Builder()
            .SetEncoding(Encoding.PcmFloat)
            .SetSampleRate(rate)
            .SetChannelMask(ChannelOut.Stereo)
            .Build();
        var attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Media)
            .SetContentType(AudioContentType.Music)
            .Build();
        var track = new AudioTrack.Builder()
            .SetAudioAttributes(attributes)
            .SetAudioFormat(format)
            .SetTransferMode(AudioTrackMode.Stream)
            .SetBufferSizeInBytes(bytes)
            .Build();
        Reserve(track, Background);
        _latencyFrames = _bufferFrames;
#if TESTBUILD
        if (TestHooks.Silent) track.SetVolume(0f);
#endif
        Files.Log($"audiotrack: {rate} Hz float, buffer {_bufferFrames} frames (min {min / (Channels * sizeof(float))})");
        return track;
    }

    private int _shortFrames;

    private void Reserve(AudioTrack track, bool roomy)
    {
        int got = 0;
        try { got = track.SetBufferSizeInFrames(roomy ? track.BufferCapacityInFrames : _shortFrames); }
        catch (Exception ex) { Files.Log("audiotrack: buffer " + ex.Message); }
        _bufferFrames = got > 0 ? got : track.BufferSizeInFrames;
    }

    private void DoSeek(Run run, AudioTrack track)
    {
        _seekPending = false;
        double target = _seekSeconds;
        if (_seekFor != _feed) return;            // перематывали трек, который только что кончился
        try
        {
            track.Pause();
            track.Flush();
        }
        catch (Exception) { }
        _feed?.Seek(target);
        _wind.Reset();
        DisposeLater(run.Join.Moved((long)(target * SampleRate)));
        lock (_lock) _chain.Reset();
        // счётчик записанных кадров теперь отсчитывается от места перемотки
        _anchor = target;
        _frozenPosition = target;
        Interlocked.Exchange(ref _framesFed, (long)(target * SampleRate));
    }

    private void Close()
    {
        CancelNext();
        Dispose(_join.Open(null));
        _feed = null;
        _durationSeconds = 0;
    }

    public void Dispose()
    {
        Stop();
        Close();
        _chain.Hfx.SetMode(HfxProcessor.Mode.Off);
    }
}
