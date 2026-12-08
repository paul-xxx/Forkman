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

    private Thread? _thread;
    private volatile bool _stop;
    private volatile bool _paused;
    private volatile bool _seekPending;
    private volatile bool _finished;
    private double _seekSeconds;
    private int _seekGeneration;

    private IAudioDecoder? _decoder;
    private AudioTrack? _track;
    private float[] _block = new float[ChunkFrames * Channels];
    private long _framesFed;
    private double _frozenPosition;
    private bool _endedSignalled;
    private int _bufferFrames;
    private volatile bool _statePlaying;

    public DspChain Chain => _chain;
    public SoundSettings Settings { get; set; } = new();
    public TrackFormat Format { get; private set; } = new();
    public string? CurrentPath { get; private set; }
    public AudioSource? Source { get; private set; }
    public int SampleRate { get; private set; } = 48_000;
    public double Volume { get; set; } = 0.9;
    public bool IsPlaying => _statePlaying && _thread is not null && !_paused;
    public bool IsPaused => _paused;
    public bool HasTrack => _decoder is not null && Duration > 0;
    public string? LastError { get; private set; }
    public double LastBlockPeak { get; private set; }
    public long BlocksProcessed { get; private set; }
    /// <summary>Что играет прямо сейчас: AudioTrack, частота, разрядность (для экрана настроек).</summary>
    public string OutputDescription =>
        $"AudioTrack: {(int)(SampleRate / 1000.0 * 10) / 10.0} кГц / float 32 бита / стерео";

    public double Duration => _decoder is null ? 0 : _durationSeconds;
    private double _durationSeconds;

    public event EventHandler? PositionChanged;
    public event EventHandler? Ended;
    public event EventHandler? StateChanged;

    public double PositionSeconds
    {
        get
        {
            if (_thread is null) return Math.Clamp(_frozenPosition, 0, Math.Max(0, Duration));
            double fed = Interlocked.Read(ref _framesFed) / (double)SampleRate;
            double latency = SampleRate > 0 ? _bufferFrames / (double)SampleRate : 0;
            return Math.Clamp(Math.Max(0, fed - latency), 0, Math.Max(0, Duration));
        }
    }

    /// <summary>Встать на позицию, не начиная играть (восстановление прошлой сессии).</summary>
    public void SetPositionWhilePaused(double seconds)
    {
        double clamped = Math.Clamp(seconds, 0, Math.Max(0, Duration));
        _frozenPosition = clamped;
        _seekSeconds = clamped;
        _seekPending = true;
        Interlocked.Exchange(ref _framesFed, (long)(clamped * SampleRate));
    }

    /// <summary>
    /// Открыть трек: выбираем декодер, готовим цепочку под частоту и разрядность файла.
    /// Возвращает false — файл не открылся (причина в <see cref="LastError"/>).
    /// </summary>
    public bool Load(AudioSource source, TrackFormat format)
    {
        Stop();
        Close();
        LastError = null;
        _finished = false;
        _endedSignalled = false;
        try
        {
            Format = format;
            Source = source;
            _decoder = CreateDecoder(source);
            SampleRate = _decoder.SampleRate > 0 ? _decoder.SampleRate : 44_100;
            _durationSeconds = _decoder.DurationSeconds;
            if (_durationSeconds <= 0 && format.Duration > 0) _durationSeconds = format.Duration;

            _chain.Configure(SampleRate);
            // DSEE: полоса среза и модель сети — по кодеку и битрейту, как в прошивке
            _chain.Dsee.SetSourceCodec(format.CodecName, format.BitRate, format.SampleRate);
            lock (_lock) Settings.ApplyTo(_chain);

            CurrentPath = source.FilePath;
            Interlocked.Exchange(ref _framesFed, 0);
            _frozenPosition = 0;
            _seekSeconds = 0;
            _seekPending = false;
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
        lock (_lock) Settings.ApplyTo(_chain);
    }

    public void Play()
    {
        if (_decoder is null) return;
        if (_thread is not null)
        {
            _paused = false;
            try { if (_statePlaying) _track?.Play(); } catch (Exception) { }
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        _stop = false;
        _paused = false;
        _finished = false;
        _endedSignalled = false;
        var thread = new Thread(AudioLoop)
        {
            IsBackground = true,
            Name = "walkman-audio",
            Priority = ThreadPriority.AboveNormal
        };
        _thread = thread;
        thread.Start();
    }

    public void Pause()
    {
        if (_thread is null) return;
        _frozenPosition = PositionSeconds;
        _paused = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        _frozenPosition = PositionSeconds;
        if (_thread is not null)
        {
            _stop = true;
            try { _thread.Join(1500); } catch (Exception) { }
            _thread = null;
        }
        lock (_lock) { _chain.Dsee.ResetState(); }
        _statePlaying = false;
        if (_seekPending) _seekPending = false;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Seek(double seconds)
    {
        if (_decoder is null) return;
        double clamped = Math.Clamp(seconds, 0, Math.Max(0, Duration));
        _frozenPosition = clamped;
        _seekSeconds = clamped;
        _seekPending = true;
        Interlocked.Exchange(ref _framesFed, (long)(clamped * SampleRate));
        if (_thread is null)
        {
            // на паузе позиция должна сразу показывать новое место
            PositionChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>±10 секунд (⏪ / ⏩ на экране кассеты).</summary>
    public void SeekRelative(double seconds) => Seek(PositionSeconds + seconds);

    // ─── звуковой поток ──────────────────────────────────────────────────────
    private void AudioLoop()
    {
        try
        {
            if (_decoder is null) return;
            CreateTrack();

            // на паузе звук молчит; при первом запуске начинаем сразу
            if (!_paused)
            {
                _track!.Play();
                _statePlaying = true;
            }

            while (!_stop)
            {
                if (_paused)
                {
                    if (_statePlaying) Quiet();
                    Thread.Sleep(15);
                    continue;
                }
                if (!_statePlaying)
                {
                    _track?.Play();
                    _statePlaying = true;
                }

                if (_seekPending) DoSeek();

                int frames = FillBlock();
                if (frames <= 0)
                {
                    // декодер дошёл до конца
                    FlushTail();
                    _finished = true;
                    if (!_endedSignalled)
                    {
                        _endedSignalled = true;
                        ThreadPool.QueueUserWorkItem(_ => Ended?.Invoke(this, EventArgs.Empty));
                    }
                    break;
                }
                ProcessAndWrite(frames);
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Files.Log("audio loop: " + ex);
        }
        finally
        {
            _statePlaying = false;
            Quiet();
            ThreadPool.QueueUserWorkItem(_ => StateChanged?.Invoke(this, EventArgs.Empty));
        }
    }

    /// <summary>Собирает полный блок 2048 кадров; хвост трека отдаётся короче.</summary>
    private int FillBlock()
    {
        int got = 0;
        while (got < ChunkFrames && !_stop)
        {
            int n = _decoder!.Read(_block, ChunkFrames - got);
            if (n <= 0) break;
            got += n;
        }
        return got;
    }

    private void ProcessAndWrite(int frames)
    {
        lock (_lock)
        {
            _chain.ProcessInterleaved(_block.AsSpan(0, frames * Channels));
            float volume = (float)Volume;
            double peak = 0;
            for (int i = 0; i < frames * Channels; i++)
            {
                float v = _block[i] * volume;
                double abs = Math.Abs(v);
                if (abs > peak) peak = abs;
                _block[i] = Math.Clamp(v, -1f, 1f);
            }
            LastBlockPeak = peak;
            BlocksProcessed++;
        }

        _track?.Write(_block, 0, frames * Channels, WriteMode.Blocking);
        Interlocked.Add(ref _framesFed, frames);
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void FlushTail()
    {
        // пустой хвост не нужен: блок всегда кратен кадру, лишнее писать нечем
    }

    private void CreateTrack()
    {
        int rate = SampleRate;
        int min = AudioTrack.GetMinBufferSize(rate, ChannelOut.Stereo, Encoding.PcmFloat);
        _bufferFrames = ChunkFrames * 2;
        int bytes = Math.Max(min, _bufferFrames * Channels * sizeof(float));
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
        _track = track;
        _bufferFrames = bytes / (Channels * sizeof(float));
    }

    private void DoSeek()
    {
        int generation = _seekGeneration;
        _seekPending = false;
        double target = _seekSeconds;
        try
        {
            _track?.Pause();
            _track?.Flush();
            if (!_statePlaying == false && !_paused) _track?.Play();
        }
        catch (Exception) { }
        if (_decoder?.Seek(target) == true)
        {
            lock (_lock) _chain.Dsee.ResetState();
            Interlocked.Exchange(ref _framesFed, (long)(target * SampleRate));
            _frozenPosition = target;
        }
        if (generation != _seekGeneration) return;
    }

    private void Quiet()
    {
        try
        {
            _track?.Pause();
            _track?.Flush();
        }
        catch (Exception) { }
    }

    private void Close()
    {
        try { _track?.Stop(); } catch (Exception) { }
        try { _track?.Release(); } catch (Exception) { }
        _track = null;
        try { _decoder?.Dispose(); } catch (Exception) { }
        _decoder = null;
        _statePlaying = false;
        _durationSeconds = 0;
    }

    public void Dispose()
    {
        Stop();
        Close();
        _chain.Dsee.SetMode(DseeProcessor.Mode.Off);
    }
}
