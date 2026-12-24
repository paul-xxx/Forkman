using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Hoditman.Core.Library;
using Hoditman.Core.Sound;

namespace Hoditman.PC;

/// <summary>
/// Один открытый трек: теги, обложка и звук, который ffmpeg раскодирует в память в фоне. Движок
/// держит текущий, следующий (открыт заранее — для стыка без пауз) и уходящий (во время сведения).
/// </summary>
public sealed class TrackDeck : ITrackFeed
{
    private const int Channels = PlayerEngine.Channels;
    private readonly object _lock = new();
    private float[] _source;
    private volatile int _frames;               // всего кадров (пока идёт декодирование — оценка по длительности)
    private volatile int _decoded;              // сколько уже раскодировано
    private volatile bool _done, _cancelled;
    private Process? _process;
    private int _at;

    public string Path { get; }
    public int SampleRate { get; }
    public TrackFormat Format { get; }
    public TrackInfo Track { get; }
    public string? CoverPath { get; }
    public TrackTags Tags { get; }
    public string WearKey { get; }
    public string? Error { get; private set; }

    /// <summary>Эфир: ни длины, ни перемотки, в память целиком не раскладывается.</summary>
    public Hoditman.Core.Streams.LiveRadio? Radio { get; }

    public TrackDeck(string url, int rate)
    {
        Path = url;
        SampleRate = rate;
        Format = new TrackFormat { SampleRate = rate, Channels = Channels };
        _source = Array.Empty<float>();
        _done = true;
        Radio = new Hoditman.Core.Streams.LiveRadio(url, rate, (radio, stop) => new FfmpegRadio(radio, stop));
        // кассета — как для MP3 128: файла, чтобы судить о качестве, нет
        Track = new TrackInfo { Path = "stream.mp3", SampleRate = 44_100, BitDepth = 16, Bitrate = 128_000 };
        Tags = new TrackTags("", "", "");
        WearKey = "";
    }

    public int Frames => _frames;
    public bool Done => _done;
    public double Duration => _frames / (double)SampleRate;
    long ITrackFeed.TotalFrames => _frames;

    /// <summary>Открыть трек и дождаться первой секунды звука; не вышло — исключение.</summary>
    /// <param name="format">Параметры из <see cref="MediaProbe.Probe"/>.</param>
    /// <param name="rate">Частота, на которой трек пойдёт в обработку.</param>
    public TrackDeck(string path, TrackFormat format, int rate)
    {
        Path = path;
        Format = format;
        SampleRate = rate;
        var cover = Task.Run(() => MediaProbe.ExtractCover(path, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hoditman-covers")));
        var tags = Task.Run(() => MediaProbe.ReadTags(path));

        // по длительности выделяем буфер сразу целиком
        int estimate = format.Duration > 0 ? (int)Math.Ceiling(format.Duration * rate) : 0;
        _source = new float[Math.Max(estimate, rate * 10) * Channels];
        _frames = estimate;
        Start();

        // ждём первую секунду (или весь трек, если он короче / длительность неизвестна)
        var clock = Stopwatch.StartNew();
        while (!_done && _decoded < rate && clock.ElapsedMilliseconds < 15_000) Thread.Sleep(5);
        if (_done && _decoded == 0) throw new InvalidOperationException(Error ?? Loc.T("ffmpeg_failed"));

        Track = new TrackInfo { Path = path, Title = System.IO.Path.GetFileNameWithoutExtension(path) };
        // параметры из медиатеки: ffmpeg знает больше, чем заголовок (например, ALAC в m4a)
        if (format.SampleRate > 0) Track.SampleRate = format.SampleRate;
        if (format.BitDepth > 0) Track.BitDepth = format.BitDepth;
        if (format.BitRate > 0) Track.Bitrate = format.BitRate;
        CoverPath = cover.Result;
        Tags = tags.Result;
        WearKey = TrackWear.KeyOf(Tags.Artist, Tags.Title, path);
    }

    /// <summary>Встать на кадр: следующее чтение пойдёт отсюда.</summary>
    public void Seek(int frame) { if (Radio is not null) Radio.Restart(); else _at = Math.Clamp(frame, 0, Math.Max(0, _frames - 1)); }

    public int Read(float[] buffer, int offset, int frames)
    {
        if (Radio is not null) return Radio.Read(buffer, offset, frames);
        // порядок важен: если конец объявили между двумя чтениями, длина уже точная
        bool done = _done;
        int left = (done ? _frames : _decoded) - _at;
        if (left <= 0) return done ? 0 : -1;
        int n = Math.Min(left, frames);
        lock (_lock) Array.Copy(_source, _at * Channels, buffer, offset * Channels, n * Channels);
        _at += n;
        return n;
    }

    private void Start()
    {
        var psi = new ProcessStartInfo
        {
            FileName = FFTools.Ffmpeg, RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var arg in new[]
                 {
                     "-hide_banner", "-loglevel", "error", "-nostdin", "-i", Path, "-vn",
                     "-ac", Channels.ToString(CultureInfo.InvariantCulture),
                     "-ar", SampleRate.ToString(CultureInfo.InvariantCulture),
                     "-f", "f32le", "-c:a", "pcm_f32le", "-"
                 })
            psi.ArgumentList.Add(arg);
        var process = Process.Start(psi) ?? throw new InvalidOperationException(Loc.T("ffmpeg_not_started"));
        _process = process;
        var errors = process.StandardError.ReadToEndAsync();
        new Thread(() => Decode(process, errors)) { IsBackground = true, Name = "hoditman-decode", Priority = ThreadPriority.BelowNormal }.Start();
    }

    private void Decode(Process process, Task<string> errors)
    {
        var buffer = new byte[256 * 1024];
        int carry = 0;                 // байты неполного кадра с прошлого чтения
        const int frameBytes = Channels * sizeof(float);
        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (!_cancelled)
            {
                int read = stream.Read(buffer, carry, buffer.Length - carry);
                if (read <= 0) break;
                int total = carry + read, frames = total / frameBytes;
                if (frames > 0)
                {
                    int at = _decoded;
                    var source = _source;
                    if ((at + frames) * Channels > source.Length)
                    {
                        // длительность была неизвестна или занижена — растим буфер
                        var bigger = new float[Math.Max(source.Length * 3 / 2, (at + frames) * Channels)];
                        Array.Copy(source, bigger, at * Channels);
                        lock (_lock) _source = bigger;
                        source = bigger;
                    }
                    Buffer.BlockCopy(buffer, 0, source, at * frameBytes, frames * frameBytes);
                    _decoded = at + frames;
                    if (_decoded > _frames) _frames = _decoded;
                }
                carry = total - frames * frameBytes;
                if (carry > 0) Buffer.BlockCopy(buffer, frames * frameBytes, buffer, 0, carry);
            }
            process.WaitForExit(5_000);
            if (!_cancelled && _decoded == 0)
            {
                string text = errors.Wait(2_000) ? errors.Result : "";
                Error = "ffmpeg: " + (text.Length > 400 ? text[^400..] : text);
            }
        }
        catch (Exception ex)
        {
            if (!_cancelled) Error = ex.Message;
        }
        finally
        {
            _frames = _decoded;         // точная длина — по факту
            _done = true;
            try { process.Dispose(); } catch (Exception) { }
        }
    }

    /// <summary>Трек больше не нужен: остановить ffmpeg и отпустить память.</summary>
    public void Close()
    {
        _cancelled = true;
        Radio?.Dispose();
        var process = _process;
        _process = null;
        try { if (process is { HasExited: false }) process.Kill(); } catch (Exception) { }
    }
}
