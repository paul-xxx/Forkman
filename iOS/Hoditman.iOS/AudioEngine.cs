using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using AVFoundation;
using Foundation;
using Hoditman.Core.Audio;
using Hoditman.Core.Library;
using Hoditman.Core.Sound;
using Hoditman.Droid;
using Hoditman.Droid.Audio;

namespace Hoditman.Droid.Audio
{
    /// <summary>Откуда читать трек: на iOS это всегда файл в папке приложения.</summary>
    public sealed class AudioSource
    {
        public string FilePath { get; }
        public string DisplayName => Path.GetFileName(FilePath);
        public AudioSource(string path) => FilePath = path;
    }
}

namespace Hoditman.Touch
{
    /// <summary>MP3, AAC, ALAC и прочее, что умеет система: AVAudioFile сам убирает служебную тишину по краям.</summary>
    public sealed unsafe class SystemDecoder : IAudioDecoder
    {
        private readonly AVAudioFile _file;
        private readonly AVAudioPcmBuffer _buffer;
        private const int Capacity = 8192;

        public SystemDecoder(string path)
        {
            _file = new AVAudioFile(NSUrl.FromFilename(path), out var error);
            if (error is not null) throw new IOException(error.LocalizedDescription);
            SampleRate = (int)_file.ProcessingFormat.SampleRate;
            Channels = (int)_file.ProcessingFormat.ChannelCount;
            _buffer = new AVAudioPcmBuffer(_file.ProcessingFormat, Capacity);
            string ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            var format = _file.FileFormat.StreamDescription.Format;
            CodecName = format == AudioToolbox.AudioFormatType.AppleLossless ? "alac" : format == AudioToolbox.AudioFormatType.MPEG4AAC ? "aac" : ext;
            // у ALAC разрядность лежит в номере варианта: 1 — 16, 2 — 20, 3 — 24, 4 — 32 бита
            if (CodecName == "alac") BitDepth = (int)_file.FileFormat.StreamDescription.FormatFlags switch { 1 => 16, 2 => 20, 3 => 24, 4 => 32, _ => 0 };
        }

        public int SampleRate { get; }
        public int Channels { get; }
        public int BitDepth { get; }
        public double DurationSeconds => _file.Length / (double)SampleRate;
        public bool Seekable => true;
        public string CodecName { get; }

        public int Read(float[] buffer, int frames)
        {
            if (_file.FramePosition >= _file.Length) return 0;
            if (!_file.ReadIntoBuffer(_buffer, (uint)Math.Min(frames, Capacity), out var error) || error is not null) return 0;
            int n = (int)_buffer.FrameLength;
            var data = (float**)_buffer.FloatChannelData;
            float* l = data[0], r = Channels > 1 ? data[1] : data[0];
            for (int i = 0; i < n; i++) (buffer[i * 2], buffer[i * 2 + 1]) = (l[i], r[i]);
            return n;
        }

        public bool Seek(double seconds)
        {
            _file.FramePosition = Math.Clamp((long)(seconds * SampleRate), 0, _file.Length);
            return true;
        }

        public void Dispose() { _buffer.Dispose(); _file.Dispose(); }
    }

    /// <summary>
    /// Движок на iOS: декодер → <see cref="DspChain"/> → AVAudioPlayerNode. Поток обработки держит в очереди
    /// узла несколько коротких кусков; место в треке считается по тем, что уже прозвучали.
    /// </summary>
    public sealed unsafe class AudioEngine
    {
        private const int Queued = 5;

        private sealed class Run
        {
            public volatile bool Stop, Ended;
            public int Pending;
            public readonly SemaphoreSlim Slots = new(Queued);
            public Thread? Thread;
        }

        private readonly record struct Mark(TrackFeed Feed, double Seconds, float[] Levels);

        private readonly AVAudioEngine _av = new();
        private readonly AVAudioPlayerNode _node = new();
        private readonly object _gate = new(), _control = new(), _clock = new();
        private TrackJoiner<TrackFeed> _join = new();
        private Run? _run;
        private TrackFeed? _shown;
        private double _seconds, _frozen, _block;
        private long _markAt;
        private bool _playing;
        private int _rate = 44_100;
        private AVAudioFormat? _format;

        private readonly FastWind _wind = new();
        private float _low, _mid;
        private volatile float[] _levels = new float[3];

        public DspChain Chain { get; } = new();
        /// <summary>Ускоренный ход ленты.</summary>
        public bool Fast { set => _wind.On = value; }
        public double WindSpeed => _wind.Speed;
        /// <summary>Громкость самого плеера, 0…1.</summary>
        public double Volume { set => _av.MainMixerNode.OutputVolume = (float)value; }
        /// <summary>Уровни низа, середины и верха в том куске, который звучит сейчас.</summary>
        public float[] Levels => _playing ? _levels : new float[3];
        public TrackWear Wear { get; } = new();
        public SoundSettings Settings { get; set; } = new();
        public string? LastError { get; private set; }
        public bool IsPlaying => _playing;
        public TrackFeed? Track => _shown;
        public double Duration => _shown?.Duration ?? 0;
        public int SampleRate => _rate;

        /// <summary>Зазвучал следующий трек (без остановки). Приходит не в главном потоке.</summary>
        public event Action<TrackFeed>? Advanced;
        public event Action? Ended;

        public AudioEngine()
        {
            _av.AttachNode(_node);
            // наушники вынули, частота вывода сменилась: система останавливает движок, поднимаем с того же места
            AVAudioEngine.Notifications.ObserveConfigurationChange(_av, (_, _) => ThreadPool.QueueUserWorkItem(_ =>
            {
                lock (_control)
                {
                    if (_shown is null) return;
                    bool playing = _playing;
                    double at = Position;
                    Halt();
                    Rewind(at);
                    if (playing) Go();
                }
            }));
        }

        public double Position
        {
            get
            {
                lock (_clock)
                {
                    if (!_playing) return _frozen;
                    return Math.Clamp(_seconds + Math.Min(_block, Stopwatch.GetElapsedTime(_markAt).TotalSeconds), 0, Math.Max(0, Duration));
                }
            }
        }

        public static IAudioDecoder Open(string path)
        {
            var file = File.OpenRead(path);
            try
            {
                var head = new byte[64];
                file.ReadAtLeast(head, head.Length, false);
                file.Position = 0;
                if (PcmFileDecoder.Supports(head)) return new PcmFileDecoder(file);
                if (DsdDecoder.Supports(head)) return DsdDecoder.Open(file);
                if (path.EndsWith(".flac", StringComparison.OrdinalIgnoreCase)) return new FlacFileDecoder(new FlacDecoder(file));
            }
            catch (Exception ex) { Files.Log("decoder: " + ex.Message); }
            file.Dispose();
            return new SystemDecoder(path);
        }

        public static TrackFeed OpenFeed(string path, LibraryTrackInfo info, int rate = 0)
        {
            var decoder = Open(path);
            if (rate > 0 && decoder.SampleRate != rate) decoder = new ResamplingDecoder(decoder, rate);
            double seconds = decoder.DurationSeconds;
            var format = new TrackFormat
            {
                CodecName = decoder.CodecName, SampleRate = decoder.SampleRate, Channels = decoder.Channels, BitDepth = decoder.BitDepth, Duration = seconds,
                BitRate = decoder.BitDepth > 0 || seconds <= 0 ? 0 : (int)(new FileInfo(path).Length * 8 / seconds)
            };
            return new TrackFeed(decoder, seconds) { Source = new AudioSource(path), Format = format, WearKey = info.WearKey, Cassette = info.Cassette, Info = info };
        }

        public void Load(TrackFeed feed)
        {
            lock (_control)
            {
                Halt();
                foreach (var old in _join.Open(null)) old.Dispose();
                _rate = feed.SampleRate;
                _wind.On = false;
                _wind.Reset();
                _join = new TrackJoiner<TrackFeed> { Mode = _join.Mode, Overlap = _join.Overlap };
                _join.Open(feed);
                lock (_gate)
                {
                    Chain.Configure(_rate);
                    Enter(feed);
                    Settings.ApplyTo(Chain);
                    Chain.Reset();
                }
                _shown = feed;
                lock (_clock) _seconds = _frozen = 0;
                _format = new AVAudioFormat(_rate, 2);
                _av.DisconnectNodeOutput(_node);
                _av.Connect(_node, _av.MainMixerNode, _format);
            }
        }

        private void Enter(TrackFeed feed)
        {
            Chain.Tape.Cassette = feed.Cassette;
            Chain.Hfx.SetSourceCodec(feed.Format.CodecName, feed.Format.BitRate, feed.Format.SampleRate);
            Wear.Enabled = Settings.TrackWear;
            Wear.Begin(feed.WearKey, feed.Duration);
            Chain.Tape.SetTrack(feed.WearKey, feed.Duration, Wear.Plays);
        }

        public void ApplySettings()
        {
            lock (_gate)
            {
                Settings.ApplyTo(Chain);
                Wear.Enabled = Settings.TrackWear;
                Chain.Tape.Plays = Wear.Plays;
            }
        }

        public void SetJoin(JoinMode mode, double seconds)
        {
            _join.Mode = mode;
            _join.Overlap = (long)(seconds * _rate);
        }

        public void PrepareNext(TrackFeed? feed, bool gapless)
        {
            feed?.Prefetch(Math.Min(feed.SampleRate / 2, 48_000));
            foreach (var old in _join.Prepare(feed, gapless)) old.Dispose();
        }

        public void Play() { lock (_control) Go(); }

        private void Go()
        {
            if (_playing || _shown is null) return;
            LastError = null;
            AVAudioSession.SharedInstance().SetActive(true, out _);
            if (!_av.Running && !_av.StartAndReturnError(out var error)) { LastError = error?.LocalizedDescription; return; }
            lock (_clock)
            {
                _markAt = Stopwatch.GetTimestamp();
                _seconds = _frozen;
                _playing = true;
            }
            if (_run is null)
            {
                var run = _run = new Run();
                run.Thread = new Thread(() => Loop(run)) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "hoditman-audio" };
                run.Thread.Start();
            }
            _node.Play();
        }

        public void Pause()
        {
            lock (_control)
            {
                if (!_playing) return;
                double at = Position;
                lock (_clock) { _frozen = at; _playing = false; }
                _node.Pause();
            }
        }

        public void Seek(double seconds)
        {
            lock (_control)
            {
                if (_shown is null) return;
                bool playing = _playing;
                Halt();
                Rewind(Math.Clamp(seconds, 0, Math.Max(0, Duration - 0.05)));
                if (playing) Go();
            }
        }

        private void Rewind(double seconds)
        {
            // на стыке звучать мог ещё прошлый трек, а читаться уже следующий: место относится к тому, что читается
            if (_join.Current is not { } feed) return;
            if (!ReferenceEquals(feed, _shown)) { seconds = 0; Show(feed); }
            feed.Seek(seconds);
            _wind.Reset();
            foreach (var old in _join.Moved((long)(seconds * _rate))) old.Dispose();
            lock (_gate) Chain.Reset();
            lock (_clock) _seconds = _frozen = seconds;
        }

        /// <summary>Остановить поток и выбросить то, что стоит в очереди узла (под _control).</summary>
        private void Halt()
        {
            double at = Position;
            lock (_clock) { _frozen = at; _playing = false; }
            if (_run is not { } run) { _node.Stop(); return; }
            _run = null;
            run.Stop = true;
            run.Slots.Release();
            _node.Stop();
            if (run.Thread != Thread.CurrentThread) run.Thread?.Join(1500);
        }

        private void Show(TrackFeed feed)
        {
            _shown = feed;
            ThreadPool.QueueUserWorkItem(_ => Advanced?.Invoke(feed));
        }

        private void Loop(Run run)
        {
            int frames = 2048 * Math.Max(1, _rate / 48_000);
            var block = new float[frames * 2];
            var free = new Stack<AVAudioPcmBuffer>();
            for (int i = 0; i < Queued; i++) free.Push(new AVAudioPcmBuffer(_format!, (uint)frames));
            lock (_clock) _block = frames / (double)_rate;
            int fade = _rate / 100;
            TrackFeed? started = null;
            int Pull(float[] part, int count)
            {
                int got = _join.Read(part, count, out var fresh, out var finished);
                if (fresh is not null) started = fresh;
                if (finished is not null) ThreadPool.QueueUserWorkItem(_ => finished.Dispose());
                return got;
            }
            try
            {
                while (!run.Stop)
                {
                    run.Slots.Wait();
                    if (run.Stop) return;
                    started = null;
                    int n = _wind.Read(block, frames, _rate, Pull);
                    if (n < 0) { Thread.Sleep(5); run.Slots.Release(); continue; }
                    if (n == 0)
                    {
                        run.Ended = true;
                        if (Volatile.Read(ref run.Pending) == 0) Finish(run);
                        return;
                    }
                    var feed = _join.Current!;
                    double to = _join.Position / (double)_rate, from = Math.Max(0, to - n / (double)_rate);
                    lock (_gate)
                    {
                        if (started is not null) Enter(started);
                        Chain.Tape.Position = from;
                        Wear.Approach(Chain.Chew, from, to);
                        Chain.ProcessInterleaved(block.AsSpan(0, n * 2));
                        Wear.Remember(Chain.Chew, from);
                        if (Wear.Advance(n / (double)_rate)) Chain.Tape.Plays = Wear.Plays;
                    }
                    var levels = Measure(block, n);
                    AVAudioPcmBuffer buffer;
                    lock (free) buffer = free.Pop();
                    var data = (float**)buffer.FloatChannelData;
                    float* l = data[0], r = data[1];
                    for (int i = 0; i < n; i++)
                    {
                        float g = fade > 0 ? 1f - fade-- / (_rate / 100f) : 1f;
                        l[i] = Math.Clamp(block[i * 2] * g, -1f, 1f);
                        r[i] = Math.Clamp(block[i * 2 + 1] * g, -1f, 1f);
                    }
                    buffer.FrameLength = (uint)n;
                    var mark = new Mark(feed, to, levels);
                    Interlocked.Increment(ref run.Pending);
                    _node.ScheduleBuffer(buffer, AVAudioPlayerNodeCompletionCallbackType.PlayedBack, _ =>
                    {
                        lock (free) free.Push(buffer);
                        if (run.Stop) return;
                        lock (_clock) { _seconds = mark.Seconds; _markAt = Stopwatch.GetTimestamp(); }
                        _levels = mark.Levels;
                        if (!ReferenceEquals(mark.Feed, _shown)) Show(mark.Feed);
                        int left = Interlocked.Decrement(ref run.Pending);
                        run.Slots.Release();
                        if (left == 0 && run.Ended) Finish(run);
                    });
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Files.Log("audio: " + ex);
                if (!run.Stop) Finish(run);
            }
        }

        /// <summary>Уровни трёх полос: до 250 Гц, до 2,5 кГц и выше — для полосок в списке.</summary>
        private float[] Measure(float[] block, int frames)
        {
            float a = 1f - (float)Math.Exp(-2 * Math.PI * 250 / _rate), b = 1f - (float)Math.Exp(-2 * Math.PI * 2500 / _rate);
            double low = 0, mid = 0, high = 0;
            for (int i = 0; i < frames; i++)
            {
                float m = (block[2 * i] + block[2 * i + 1]) * 0.5f;
                _low += a * (m - _low);
                _mid += b * (m - _mid);
                float middle = _mid - _low, top = m - _mid;
                low += _low * _low;
                mid += middle * middle;
                high += top * top;
            }
            return new[] { (float)Math.Sqrt(low / frames), (float)Math.Sqrt(mid / frames), (float)Math.Sqrt(high / frames) };
        }

        private int _finishing;

        private void Finish(Run run)
        {
            if (Interlocked.Exchange(ref _finishing, 1) == 1) return;
            // не в потоке узла: остановка узла из его же ответа зависает
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool mine;
                lock (_control)
                {
                    mine = ReferenceEquals(_run, run);
                    if (mine) { Halt(); lock (_clock) _frozen = Duration; }
                }
                Interlocked.Exchange(ref _finishing, 0);
                if (mine) Ended?.Invoke();
            });
        }
    }

    /// <summary>Что движку надо знать о треке библиотеки.</summary>
    public sealed record LibraryTrackInfo(Droid.Core.LibraryTrack Track, string WearKey, Core.Cassette.CassetteKind Cassette);
}
