using System;
using Stream = System.IO.Stream;
using System.Threading;
using Android.Media;
using Walkman.Core.Sound;

namespace Walkman.Player.Droid.Audio;

/// <summary>
/// Движок плеера на Android: декодер (платформенный MediaCodec или свой) → DSP-цепочка
/// <see cref="DspChain"/> → AudioTrack. Обработка идёт блоками по 2048 кадров на частоте файла —
/// ровно как в Windows-плеере (там блоки идут в WASAPI/waveOut), поэтому все эффекты порта
/// работают теми же классами <c>Walkman.Core</c> и дают тот же звук.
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
        public required IAudioDecoder Decoder { get; init; }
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

    private IAudioDecoder? _decoder;
    private long _framesFed;
    private double _frozenPosition;
    private double _anchor;                   // позиция не может быть меньше места последней перемотки
    private volatile int _bufferFrames;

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
    public bool HasTrack => _decoder is not null && Duration > 0;
    public string? LastError { get; private set; }
    public double LastBlockPeak { get; private set; }
    public long BlocksProcessed { get; private set; }
    /// <summary>Что играет прямо сейчас: AudioTrack, частота, разрядность (для экрана настроек).</summary>
    public string OutputDescription =>
        Tr.F(Resource.String.output_desc, (int)(SampleRate / 1000.0 * 10) / 10.0);

    public double Duration => _decoder is null ? 0 : _durationSeconds;
    private double _durationSeconds;

    public event EventHandler? PositionChanged;
    public event EventHandler? Ended;
    public event EventHandler? StateChanged;

    public double PositionSeconds
    {
        get
        {
            double max = Math.Max(0, Duration);
            // остановлен, на паузе или ждёт перемотки — показываем запомненное место
            if (_thread is null || _paused || _seekPending) return Math.Clamp(_frozenPosition, 0, max);
            double fed = Interlocked.Read(ref _framesFed) / (double)SampleRate;
            double latency = SampleRate > 0 ? _bufferFrames / (double)SampleRate : 0;
            return Math.Clamp(Math.Max(_anchor, fed - latency), 0, max);
        }
    }

    /// <summary>Встать на позицию, не начиная играть (восстановление прошлой сессии).</summary>
    public void SetPositionWhilePaused(double seconds) => Seek(seconds);

    /// <summary>
    /// Открыть трек: выбираем декодер, готовим цепочку под частоту и разрядность файла.
    /// Возвращает false — файл не открылся (причина в <see cref="LastError"/>).
    /// </summary>
    public bool Load(AudioSource source, TrackFormat format, string wearKey = "")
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
                Format = format;
                Source = source;
                SampleRate = decoder.SampleRate > 0 ? decoder.SampleRate : 44_100;
                _durationSeconds = decoder.DurationSeconds;
                if (_durationSeconds <= 0 && format.Duration > 0) _durationSeconds = format.Duration;

                lock (_lock)
                {
                    _chain.Configure(SampleRate);
                    // DSEE: полоса среза и модель сети — по кодеку и битрейту, как в прошивке
                    _chain.Dsee.SetSourceCodec(format.CodecName, format.BitRate, format.SampleRate);
                    Wear.Enabled = Settings.TrackWear;
                    Wear.Begin(wearKey, _durationSeconds);
                    _chain.Tape.SetTrack(wearKey, _durationSeconds, Wear.Plays);
                    Settings.ApplyTo(_chain);
                    _chain.Reset();               // звук прошлого трека в новый не переходит
                    _lpLow = _lpMid = 0;
                }

                CurrentPath = source.FilePath;
                Interlocked.Exchange(ref _framesFed, 0);
                _frozenPosition = 0;
                _anchor = 0;
                _seekSeconds = 0;
                _seekPending = false;
                _decoder = decoder;               // последним: с этого момента Play разрешён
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

    private static IAudioDecoder CreateDecoder(AudioSource source)
    {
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
        // 2) всё остальное — MediaCodec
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
            if (_decoder is null) return;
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
                var run = new Run { Decoder = _decoder };
                var thread = new Thread(() => AudioLoop(run))
                {
                    IsBackground = true,
                    Name = "walkman-audio",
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
                    _decoder = null;
                    _durationSeconds = 0;
                }
                _thread = null;
                _run = null;
            }
            lock (_lock) { _chain.Reset(); }
            _paused = false;
            _finished = false;
            if (_decoder is not null) RequestSeek(0);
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
        if (_decoder is null) return;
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
        var part = new float[ChunkFrames * Channels];
        int fadeIn = FadeFrames;                  // первые миллисекунды — плавно, без щелчка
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
                    statePlaying = false;
                    fadeIn = FadeFrames;
                }

                if (!statePlaying)
                {
                    track.Play();
                    statePlaying = true;
                }

                int frames = FillBlock(run, block, part);
                if (run.Stop) break;
                if (frames <= 0)
                {
                    // декодер дошёл до конца: даём AudioTrack доиграть хвост, потом сообщаем
                    Drain(run, track);
                    // во время «доигрывания» перемотали или поставили на паузу — продолжаем цикл
                    if (!run.Stop && (_seekPending || _paused)) continue;
                    reachedEnd = !run.Stop;
                    break;
                }
                Process(block, frames, ref fadeIn);
                if (run.Stop) break;

                int written = track.Write(block, 0, frames * Channels, WriteMode.Blocking);
                if (written < 0)
                {
                    // выход пропал (отключились Bluetooth-наушники): открываем заново, не теряя блок
                    Files.Log($"audiotrack: write error {written}, reopening");
                    try { track.Release(); } catch (Exception) { }
                    track = CreateTrack();
                    track.Play();
                    if (track.Write(block, 0, frames * Channels, WriteMode.Blocking) < 0)
                        throw new InvalidOperationException("AudioTrack: " + written);
                }
                if (run.Stop) break;
                Interlocked.Add(ref _framesFed, frames);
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
                try { run.Decoder.Dispose(); } catch (Exception) { }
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

    private const int FadeFrames = 441;           // ≈ 10 мс
    private long _loggedFaults;
    // итог запуска для журнала: пик и постоянная составляющая (у здоровой музыки ≈ 0)
    private double _runPeak, _runSum;
    private long _runSamples;

    private double PositionSecondsRaw()
    {
        double fed = Interlocked.Read(ref _framesFed) / (double)SampleRate;
        double latency = SampleRate > 0 ? _bufferFrames / (double)SampleRate : 0;
        return Math.Clamp(Math.Max(_anchor, fed - latency), 0, Math.Max(0, Duration));
    }

    /// <summary>Ждём, пока AudioTrack проиграет то, что уже записано (иначе обрезается хвост трека).</summary>
    private void Drain(Run run, AudioTrack track)
    {
        if (SampleRate <= 0) return;
        long written = Interlocked.Read(ref _framesFed) - (long)(_seekSeconds * SampleRate);
        int waitedMs = 0;
        int limitMs = (int)(_bufferFrames * 1000.0 / SampleRate) + 400;
        int lastHead = -1;
        while (!run.Stop && !_paused && !_seekPending && waitedMs < limitMs)
        {
            int head;
            try { head = track.PlaybackHeadPosition; } catch (Exception) { break; }
            if (written > 0 && head >= written) break;
            if (head == lastHead && waitedMs > _bufferFrames * 1000.0 / SampleRate) break;
            lastHead = head;
            Thread.Sleep(20);
            waitedMs += 20;
        }
    }

    /// <summary>Собирает полный блок 2048 кадров; хвост трека отдаётся короче.</summary>
    private static int FillBlock(Run run, float[] block, float[] part)
    {
        int got = 0;
        while (got < ChunkFrames && !run.Stop)
        {
            // декодер пишет с начала буфера: продолжение блока читаем отдельно и приклеиваем
            // (раньше второй кусок ложился поверх первого, а хвост оставался от прошлого блока)
            var target = got == 0 ? block : part;
            int n = run.Decoder.Read(target, ChunkFrames - got);
            if (n <= 0) break;
            if (got > 0) Array.Copy(part, 0, block, got * Channels, n * Channels);
            got += n;
        }
        return got;
    }

    private void Process(float[] _block, int frames, ref int fadeIn)
    {
        lock (_lock)
        {
            _chain.Tape.Position = Interlocked.Read(ref _framesFed) / (double)SampleRate;
            _chain.ProcessInterleaved(_block.AsSpan(0, frames * Channels));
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
        // 2 блока (~93 мс) было мало — паузы сборщика мусора и тяжёлые эффекты (DSEE, VPT)
        // на Exynos/Snapdragon 888 давали недогрузку и треск
        _bufferFrames = ChunkFrames * 4;
        int bytes = Math.Max(min * 3, _bufferFrames * Channels * sizeof(float));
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
        _bufferFrames = track.BufferSizeInFrames > 0 ? track.BufferSizeInFrames : bytes / (Channels * sizeof(float));
#if TESTBUILD
        if (TestHooks.Silent) track.SetVolume(0f);
#endif
        Files.Log($"audiotrack: {rate} Hz float, buffer {_bufferFrames} frames (min {min / (Channels * sizeof(float))})");
        return track;
    }

    private void DoSeek(Run run, AudioTrack track)
    {
        _seekPending = false;
        double target = _seekSeconds;
        try
        {
            track.Pause();
            track.Flush();
        }
        catch (Exception) { }
        run.Decoder.Seek(target);
        lock (_lock) _chain.Reset();
        // счётчик записанных кадров теперь отсчитывается от места перемотки
        _anchor = target;
        _frozenPosition = target;
        Interlocked.Exchange(ref _framesFed, (long)(target * SampleRate));
    }

    private void Close()
    {
        try { _decoder?.Dispose(); } catch (Exception) { }
        _decoder = null;
        _durationSeconds = 0;
    }

    public void Dispose()
    {
        Stop();
        Close();
        _chain.Dsee.SetMode(DseeProcessor.Mode.Off);
    }
}
