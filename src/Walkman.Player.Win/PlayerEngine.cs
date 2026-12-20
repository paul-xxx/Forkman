using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Walkman.Core.Audio;
using Walkman.Core.Library;
using Walkman.Core.Sound;

namespace Walkman.Player.Win;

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
        _out.Dispose();
        OutputMode = mode;
        OutputDevice = device;
        OutputNote = null;
        _out = CreateOutput(mode, device);
        if (CurrentPath.Length == 0 || _sourceFrames == 0) return;
        int rate = _out.PreferredRate(Format.SampleRate);
        if (rate != SampleRate)
        {
            if (!Load(CurrentPath)) return;
        }
        SetPositionWhilePaused(pos);
        if (playing) Play();
    }
    private CancellationTokenSource? _cts;

    private float[] _source = Array.Empty<float>();
    private int _sourceFrames;                 // всего кадров (пока идёт декодирование — оценка по длительности)
    private volatile int _decodedFrames;       // сколько уже раскодировано
    private volatile bool _decodeDone = true;
    private Process? _decoder;
    private int _decodeGeneration;
    private int _feedFrame;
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
    public string CurrentPath { get; private set; } = "";
    public TrackInfo? Track { get; private set; }
    /// <summary>Параметры потока (кодек, частота, разрядность) — для строки формата на экране.</summary>
    public TrackFormat Format { get; private set; } = new();
    /// <summary>Путь к извлечённой обложке (null — обложки нет).</summary>
    public string? CoverPath { get; private set; }
    /// <summary>Метаданные из тегов (если они есть в файле).</summary>
    public string TagTitle { get; private set; } = "";
    public string TagArtist { get; private set; } = "";
    public string TagAlbum { get; private set; } = "";
    public double Duration => _sourceFrames / (double)SampleRate;
    /// <summary>Фоновое декодирование закончено (длительность точная).</summary>
    public bool DecodeFinished => _decodeDone;
    public bool IsPlaying => _cts is not null && !_cts.IsCancellationRequested && !_out.IsPaused;
    public string? LastError { get; private set; }
    /// <summary>Пик последнего обработанного блока (диагностика: слышно ли вообще что-то).</summary>
    public double LastBlockPeak { get; private set; }
    /// <summary>Сколько блоков прошло через DSP.</summary>
    public long BlocksProcessed { get; private set; }
    public event EventHandler? PositionChanged;
    /// <summary>Трек доиграл до конца (приходит из потока вывода).</summary>
    public event EventHandler? Ended;
    private bool _endedSignalled;

    /// <summary>
    /// Позиция считается по числу кадров, отданных драйверу, минус задержка буферов —
    /// так она монотонна и не зависит от того, в каких единицах драйвер отдаёт waveOutGetPosition.
    /// </summary>
    public double PositionSeconds
    {
        get
        {
            if (_cts is null) return Math.Clamp(_frozenPosition, 0, Math.Max(0, Duration));
            double fed = Interlocked.Read(ref _framesFed) / (double)SampleRate;
            double latency = _out.LatencyMs / 1000.0;
            return Math.Clamp(Math.Max(0, fed - latency), 0, Math.Max(0, Duration));
        }
    }

    /// <summary>Встать на позицию, не начиная играть (восстановление прошлой сессии).</summary>
    public void SetPositionWhilePaused(double seconds)
    {
        int frame = (int)Math.Clamp(seconds * SampleRate, 0, Math.Max(0, _sourceFrames - 1));
        _seekFrame = frame;
        _frozenPosition = frame / (double)SampleRate;
        Interlocked.Exchange(ref _framesFed, frame);
    }

    /// <summary>
    /// Открыть трек. Декодирование потоковое: ffmpeg отдаёт float прямо в память (без
    /// временного WAV на диске), играть можно, как только готова первая секунда — остальное
    /// докодируется в фоне. Обложка и теги читаются параллельно.
    /// </summary>
    public bool Load(string path)
    {
        Stop();
        CancelDecode();
        LastError = null;
        try
        {
            // формат и длительность — первым: по длительности выделяем буфер сразу целиком
            Format = MediaProbe.Probe(path);
            if (OutputMode == OutputMode.Exclusive && _out is not WasapiOut { Exclusive: true })
            {
                // прошлый трек пришлось играть в обычном режиме (карта была занята) — пробуем снова
                _out.Dispose();
                _out = CreateOutput(OutputMode, OutputDevice);
                OutputNote = null;
            }
            SampleRate = _out.PreferredRate(Format.SampleRate);
            // трек раскодируется в память целиком (float, стерео): длинный микс на 96/192 кГц
            // занял бы гигабайты — такие играем на базовой частоте своей «семьи» (44,1 / 48 кГц)
            if (SampleRate > 48_000 && Format.Duration * SampleRate * Channels * sizeof(float) > MaxDecodedBytes)
                SampleRate = _out.PreferredRate(SampleRate % 11_025 == 0 ? 44_100 : 48_000);
            var coverTask = Task.Run(() => MediaProbe.ExtractCover(path, Path.Combine(Path.GetTempPath(), "walkman-covers")));
            var tagsTask = Task.Run(() => MediaProbe.ReadTags(path));

            StartDecode(path, Format.Duration);
            // ждём первую секунду (или весь трек, если он короче / длительность неизвестна)
            var sw = Stopwatch.StartNew();
            while (!_decodeDone && _decodedFrames < SampleRate && sw.ElapsedMilliseconds < 15_000) Thread.Sleep(5);
            if (_decodeDone && _decodedFrames == 0)
                throw new InvalidOperationException(LastError ?? Loc.T("ffmpeg_failed"));

            _feedFrame = 0;
            CurrentPath = path;
            Track = new TrackInfo
            {
                Path = path,
                Title = Path.GetFileNameWithoutExtension(path)
            };

            // параметры из медиатеки: ffmpeg знает больше, чем заголовок (например, ALAC в m4a)
            if (Format.SampleRate > 0) Track.SampleRate = Format.SampleRate;
            if (Format.BitDepth > 0) Track.BitDepth = Format.BitDepth;
            if (Format.BitRate > 0) Track.Bitrate = Format.BitRate;

            CoverPath = coverTask.Result;
            var tags = tagsTask.Result;
            TagTitle = tags.Title;
            TagArtist = tags.Artist;
            TagAlbum = tags.Album;

            // плёнка «по типу кассеты» звучит как та кассета, что нарисована для этого трека
            _chain.Tape.Cassette = Track.Decision.Kind;
            _chain.Configure(SampleRate);
            // DSEE: полоса среза и модель сети — по кодеку и битрейту, как в прошивке
            _chain.Dsee.SetSourceCodec(Format.CodecName, Format.BitRate, Format.SampleRate);
            string wearKey = TrackWear.KeyOf(TagArtist, TagTitle, path);
            Wear.Enabled = Settings.TrackWear;
            Wear.Begin(wearKey, Duration);
            _chain.Tape.SetTrack(wearKey, Duration, Wear.Plays);
            Settings.ApplyTo(_chain);
            _chain.Reset();            // новый трек: эффекты сразу на местах, без памяти о прошлом
            Interlocked.Exchange(ref _framesFed, 0);
            _frozenPosition = 0;
            _endedSignalled = false;
            return true;
        }
        catch (Exception ex)
        {
            CancelDecode();
            LastError = ex.Message;
            _source = Array.Empty<float>();
            _sourceFrames = 0;
            _decodedFrames = 0;
            _decodeDone = true;
            return false;
        }
    }

    // ─── потоковое декодирование ───────────────────────────────────────────
    private void StartDecode(string path, double durationSeconds)
    {
        int estimate = durationSeconds > 0 ? (int)Math.Ceiling(durationSeconds * SampleRate) : 0;
        _source = new float[Math.Max(estimate, SampleRate * 10) * Channels];
        _sourceFrames = estimate;
        _decodedFrames = 0;
        _decodeDone = false;
        int generation = ++_decodeGeneration;

        var psi = new ProcessStartInfo
        {
            FileName = FFTools.Ffmpeg,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in new[]
                 {
                     "-hide_banner", "-loglevel", "error", "-nostdin", "-i", path, "-vn",
                     "-ac", Channels.ToString(CultureInfo.InvariantCulture),
                     "-ar", SampleRate.ToString(CultureInfo.InvariantCulture),
                     "-f", "f32le", "-c:a", "pcm_f32le", "-"
                 })
            psi.ArgumentList.Add(arg);

        var proc = Process.Start(psi) ?? throw new InvalidOperationException(Loc.T("ffmpeg_not_started"));
        _decoder = proc;
        var errTask = proc.StandardError.ReadToEndAsync();
        var thread = new Thread(() => DecodeLoop(proc, errTask, generation))
        {
            IsBackground = true,
            Name = "walkman-decode",
            Priority = ThreadPriority.BelowNormal
        };
        thread.Start();
    }

    private void DecodeLoop(Process proc, Task<string> errTask, int generation)
    {
        var buffer = new byte[256 * 1024];
        int carry = 0;                 // байты неполного кадра с прошлого чтения
        int frameBytes = Channels * sizeof(float);
        try
        {
            var stream = proc.StandardOutput.BaseStream;
            while (generation == _decodeGeneration)
            {
                int read = stream.Read(buffer, carry, buffer.Length - carry);
                if (read <= 0) break;
                int total = carry + read;
                int frames = total / frameBytes;
                if (frames > 0)
                {
                    int at = _decodedFrames;
                    var src = _source;
                    if ((at + frames) * Channels > src.Length)
                    {
                        // длительность была неизвестна или занижена — растим буфер
                        var bigger = new float[Math.Max(src.Length * 3 / 2, (at + frames) * Channels)];
                        Array.Copy(src, bigger, at * Channels);
                        lock (_lock) { _source = bigger; }
                        src = bigger;
                    }
                    Buffer.BlockCopy(buffer, 0, src, at * frameBytes, frames * frameBytes);
                    _decodedFrames = at + frames;
                    if (_decodedFrames > _sourceFrames) _sourceFrames = _decodedFrames;
                }
                carry = total - frames * frameBytes;
                if (carry > 0) Buffer.BlockCopy(buffer, frames * frameBytes, buffer, 0, carry);
            }
            proc.WaitForExit(5_000);
            if (generation == _decodeGeneration && _decodedFrames == 0)
            {
                string err = errTask.Wait(2_000) ? errTask.Result : "";
                LastError = "ffmpeg: " + (err.Length > 400 ? err[^400..] : err);
            }
        }
        catch (Exception ex)
        {
            if (generation == _decodeGeneration) LastError = ex.Message;
        }
        finally
        {
            if (generation == _decodeGeneration)
            {
                _sourceFrames = _decodedFrames;     // точная длина — по факту
                _decodeDone = true;
            }
            try { proc.Dispose(); } catch (Exception) { }
        }
    }

    private void CancelDecode()
    {
        Interlocked.Increment(ref _decodeGeneration);
        var proc = _decoder;
        _decoder = null;
        if (proc is null) return;
        try { if (!proc.HasExited) proc.Kill(); } catch (Exception) { }
    }

    /// <summary>
    /// Новые настройки эффектов — на ходу, без пересборки цепочки. Раньше здесь вызывался
    /// Configure (обнулял все фильтры, DSEE и ограничитель) и выбрасывался уже обработанный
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
        if (_sourceFrames == 0) return;
        if (_cts is not null)
        {
            _out.Resume();
            return;
        }

        if (_seekFrame >= 0)
        {
            _feedFrame = _seekFrame;
            Interlocked.Exchange(ref _framesFed, _seekFrame);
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
        _feedFrame = 0;
        lock (_lock) { _pendingFrames = 0; _pendingPos = 0; }
    }

    public void Seek(double seconds)
    {
        int frame = (int)Math.Clamp(seconds * SampleRate, 0, Math.Max(0, _sourceFrames - 1));
        bool wasPlaying = _cts is not null;
        Stop();
        _seekFrame = frame;
        // на паузе позиция должна сразу показывать новое место
        _frozenPosition = frame / (double)SampleRate;
        Interlocked.Exchange(ref _framesFed, frame);
        if (wasPlaying) Play();
    }

    private int Fill(float[] target, int frames)
    {
        if (_seekFrame >= 0)
        {
            _feedFrame = _seekFrame;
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

    private bool Refill()
    {
        const int chunkFrames = 2048;
        if (_pending.Length < chunkFrames * Channels) Array.Resize(ref _pending, chunkFrames * Channels);

        int ready = _decodeDone ? _sourceFrames : _decodedFrames;
        int remaining = ready - _feedFrame;
        if (remaining <= 0 && !_decodeDone)
        {
            // декодер ещё не дошёл сюда (сразу после открытия или перемотки вперёд) —
            // короткая тишина, позиция не двигается
            Array.Clear(_pending, 0, 256 * Channels);
            _pendingFrames = 256;
            _pendingPos = 0;
            return true;
        }
        if (remaining <= 0)
        {
            if (!_endedSignalled)
            {
                _endedSignalled = true;
                Ended?.Invoke(this, EventArgs.Empty);
            }
            return false;
        }
        int n = Math.Min(chunkFrames, remaining);

        lock (_lock) { Array.Copy(_source, _feedFrame * Channels, _pending, 0, n * Channels); }
        float volume = (float)Volume;

        lock (_lock)
        {
            _chain.Tape.Position = _feedFrame / (double)SampleRate;
            _chain.ProcessInterleaved(_pending.AsSpan(0, n * Channels));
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

        _feedFrame += n;
        Interlocked.Add(ref _framesFed, n);
        _pendingFrames = n;
        _pendingPos = 0;
        PositionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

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
        CancelDecode();
        _out.Dispose();
    }
}
