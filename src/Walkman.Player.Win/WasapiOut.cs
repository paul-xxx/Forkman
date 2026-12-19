using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Walkman.Player.Win;

/// <summary>Вывод звука: движок отдаёт float-кадры, вывод сам решает, как довезти их до карты.</summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>Поставщик данных: (буфер, кадров) → сколько кадров записано (0 — конец трека).</summary>
    Func<float[], int, int>? Fill { set; }
    /// <summary>Открыть устройство на частоте <paramref name="rate"/> (если ещё не) и начать подачу.</summary>
    bool Start(int rate);
    void Pause();
    void Resume();
    /// <summary>Остановить подачу и сбросить буферы; после возврата Fill больше не вызывается.</summary>
    void Silence();
    /// <summary>Частота, на которой выгоднее всего играть трек с частотой <paramref name="sourceRate"/>.</summary>
    int PreferredRate(int sourceRate);
    bool IsPaused { get; }
    int LatencyMs { get; }
    string Description { get; }
    string? LastError { get; }
}

/// <summary>Режим вывода: обычный (как у всех программ) или прямой на карту для аудиофилов.</summary>
public enum OutputMode { Shared, Exclusive }

/// <summary>
/// Вывод через WASAPI.
/// <list type="bullet">
/// <item><b>Общий режим</b>: float 32 бит в частоте микшера Windows — без обрезки до 16 бит и без
/// лишнего пересчёта частоты; громкость Windows работает как обычно.</item>
/// <item><b>Эксклюзивный («прямой»)</b>: устройство целиком наше, звук идёт мимо микшера Windows в
/// частоте трека (если карта её умеет) и в лучшей разрядности, которую принимает драйвер
/// (32 → 24 → float → 16 бит). Пока играем, другие программы это устройство не слышат;
/// на паузе дольше 5 с устройство отпускается.</item>
/// </list>
/// Все вызовы COM идут в собственном потоке (MTA): интерфейс только ставит команды в очередь.
/// </summary>
public sealed class WasapiOut : IAudioOutput
{
    private enum Sample { Float32, Int32, Int24In32, Int24, Int16 }

    private const long ExclusiveBufferHns = 400_000;      // 40 мс
    private const long SharedBufferHns = 1_000_000;        // 100 мс
    private const int IdleReleaseMs = 5000;

    private readonly bool _exclusive;
    private readonly string _deviceId;
    private readonly Thread _thread;
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly AutoResetEvent _commandEvent = new(false);
    private readonly AutoResetEvent _audioEvent = new(false);
    private volatile bool _disposed;

    // состояние потока устройства
    private Com.IMMDeviceEnumerator? _enumerator;
    private Com.IMMDevice? _device;
    private Com.IAudioClient? _client;
    private Com.IAudioRenderClient? _render;
    private bool _streaming, _ended;
    private long _idleSince = -1;
    private int _rate, _bufferFrames, _containerBytes;
    private Sample _sample;
    private float[] _floats = Array.Empty<float>();
    private byte[] _bytes = Array.Empty<byte>();
    private uint _dither = 0x12345678;
    private Func<float[], int, int>? _fill;

    public WasapiOut(OutputMode mode, string? deviceId)
    {
        _exclusive = mode == OutputMode.Exclusive;
        _deviceId = deviceId ?? "";
        _thread = new Thread(Run) { IsBackground = true, Name = "walkman-wasapi", Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public bool Exclusive => _exclusive;
    public Func<float[], int, int>? Fill { set => _fill = value; }
    public bool IsPaused { get; private set; }
    public int LatencyMs { get; private set; }
    public string Description { get; private set; } = Loc.T("out_not_open");
    public string? LastError { get; private set; }

    // ─── команды (из любого потока) ───────────────────────────────────────
    public bool Start(int rate) => Invoke(() =>
    {
        if (_client is null || _rate != rate)
        {
            CloseClient();
            if (!OpenClient(rate)) return false;
        }
        _ended = false;
        if (!_streaming)
        {
            if (!FeedOnce(prefill: true)) return false;
            int hr = _client!.Start();
            if (hr < 0) { LastError = Explain(hr); return false; }
            _streaming = true;
        }
        IsPaused = false;
        _idleSince = -1;
        return true;
    }, false);

    public void Pause()
    {
        IsPaused = true;
        Post(() =>
        {
            if (_client is null || !_streaming) return;
            _client.Stop();
            _streaming = false;
            _idleSince = Environment.TickCount64;
        });
    }

    public void Resume()
    {
        IsPaused = false;
        Post(() =>
        {
            _idleSince = -1;
            if (_streaming) return;
            if (_client is null && (_rate == 0 || !OpenClient(_rate))) return;
            if (!FeedOnce(prefill: true)) return;
            if (_client!.Start() >= 0) _streaming = true;
        });
    }

    public void Silence() => Invoke(() =>
    {
        IsPaused = false;
        if (_client is null) return true;
        _client.Stop();
        _client.Reset();
        _streaming = false;
        _idleSince = Environment.TickCount64;
        return true;
    }, false);

    public int PreferredRate(int sourceRate) => Invoke(() =>
    {
        if (!EnsureDevice()) return 48_000;
        var probe = Activate();
        if (probe is null) return 48_000;
        try
        {
            if (!_exclusive)
            {
                // микшер на разумной частоте — играем прямо в ней (Windows ничего не пересчитывает);
                // микшер на 192/384 кГц — обработка на частоте трека (не выше 96 кГц), остальное
                // пересчитает Windows: эффекты на 384 кГц только грели бы процессор и память
                int mix = MixRate(probe) ?? 48_000;
                if (mix <= 96_000) return mix;
                return sourceRate is >= 44_100 and <= 96_000 ? sourceRate : sourceRate > 96_000 ? 96_000 : 48_000;
            }
            foreach (int rate in RateCandidates(sourceRate))
                if (Negotiate(probe, rate) is not null) return rate;
            return 48_000;
        }
        finally { Marshal.ReleaseComObject(probe); }
    }, 48_000);

    public void Dispose()
    {
        if (_disposed) return;
        Invoke(() => { CloseClient(); return true; }, false);
        _disposed = true;
        _commandEvent.Set();
        _thread.Join(2000);
    }

    private void Post(Action a)
    {
        if (_disposed) return;
        _commands.Enqueue(a);
        _commandEvent.Set();
    }

    private T Invoke<T>(Func<T> f, T fallback)
    {
        if (_disposed) return fallback;
        if (Thread.CurrentThread == _thread) return f();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { done.SetResult(f()); }
            catch (Exception ex) { LastError = ex.Message; done.SetResult(fallback); }
        });
        return done.Task.Wait(5000) ? done.Task.Result : fallback;
    }

    // ─── поток устройства ────────────────────────────────────────────────
    private void Run()
    {
        int task = 0;
        IntPtr mm = IntPtr.Zero;
        try { mm = AvSetMmThreadCharacteristics("Pro Audio", ref task); } catch (Exception) { }
        var handles = new WaitHandle[] { _commandEvent, _audioEvent };
        while (!_disposed)
        {
            while (_commands.TryDequeue(out var cmd))
            {
                try { cmd(); } catch (Exception ex) { LastError = ex.Message; }
            }
            if (_disposed) break;
            if (_streaming)
            {
                if (WaitHandle.WaitAny(handles, 200) == 1 && _streaming) FeedOnce(prefill: false);
                continue;
            }
            // эксклюзив: на паузе/в остановке устройство долго не держим
            if (_exclusive && _client is not null && _idleSince >= 0 &&
                Environment.TickCount64 - _idleSince > IdleReleaseMs)
                CloseClient();
            _commandEvent.WaitOne(_exclusive && _client is not null ? 500 : Timeout.Infinite);
        }
        while (_commands.TryDequeue(out var rest)) { try { rest(); } catch (Exception) { } }
        CloseClient();
        Release(ref _device);
        Release(ref _enumerator);
        if (mm != IntPtr.Zero) try { AvRevertMmThreadCharacteristics(mm); } catch (Exception) { }
    }

    private bool EnsureDevice()
    {
        try
        {
            _enumerator ??= (Com.IMMDeviceEnumerator)new Com.MMDeviceEnumerator();
            if (_device is not null) return true;
            int hr = _deviceId.Length > 0 ? _enumerator.GetDevice(_deviceId, out _device) : -1;
            if (hr < 0 || _device is null)
            {
                // выбранной карты нет (отключили) — играем на системную
                hr = _enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out _device);
            }
            if (hr < 0 || _device is null) { LastError = Loc.F("out_no_device", hr.ToString("X8")); _device = null; return false; }
            return true;
        }
        catch (Exception ex) { LastError = ex.Message; return false; }
    }

    private Com.IAudioClient? Activate()
    {
        if (_device is null) return null;
        var iid = typeof(Com.IAudioClient).GUID;
        int hr = _device.Activate(ref iid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out object o);
        if (hr < 0) { LastError = $"Activate 0x{hr:X8}"; return null; }
        return (Com.IAudioClient)o;
    }

    private bool OpenClient(int rate)
    {
        if (!EnsureDevice()) return false;
        var client = Activate();
        if (client is null) return false;

        IntPtr fmt;
        Sample sample;
        if (_exclusive)
        {
            var neg = Negotiate(client, rate);
            if (neg is null)
            {
                Marshal.ReleaseComObject(client);
                LastError = Loc.F("out_rate_unsupported", (rate / 1000.0).ToString("0.#", Loc.Culture));
                return false;
            }
            (fmt, sample) = neg.Value;
        }
        else
        {
            sample = Sample.Float32;
            fmt = MakeFormat(rate, sample);
        }

        try
        {
            const uint EventCallback = 0x00040000, AutoConvert = 0x80000000, SrcQuality = 0x08000000;
            uint flags = EventCallback | (_exclusive ? 0 : AutoConvert | SrcQuality);
            long duration = _exclusive ? ExclusiveBufferHns : SharedBufferHns;
            int hr = client.Initialize(_exclusive ? 1 : 0, flags, duration, _exclusive ? duration : 0, fmt, IntPtr.Zero);
            if (_exclusive && hr == AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED)
            {
                // драйвер хочет буфер, кратный своему шагу — берём предложенный размер
                client.GetBufferSize(out uint frames);
                Marshal.ReleaseComObject(client);
                client = Activate();
                if (client is null) return false;
                duration = (long)(10_000_000.0 * frames / rate + 0.5);
                hr = client.Initialize(1, flags, duration, duration, fmt, IntPtr.Zero);
            }
            if (_exclusive && hr is AUDCLNT_E_INVALID_DEVICE_PERIOD or E_INVALIDARG)
            {
                Marshal.ReleaseComObject(client);
                client = Activate();
                if (client is null) return false;
                client.GetDevicePeriod(out long def, out _);
                hr = client.Initialize(1, flags, def, def, fmt, IntPtr.Zero);
            }
            if (hr < 0)
            {
                LastError = Explain(hr);
                Marshal.ReleaseComObject(client);
                return false;
            }
            client.SetEventHandle(_audioEvent.SafeWaitHandle.DangerousGetHandle());
            client.GetBufferSize(out uint bufferFrames);
            var iid = typeof(Com.IAudioRenderClient).GUID;
            hr = client.GetService(ref iid, out object r);
            if (hr < 0) { LastError = Explain(hr); Marshal.ReleaseComObject(client); return false; }

            _client = client;
            _render = (Com.IAudioRenderClient)r;
            _rate = rate;
            _sample = sample;
            _containerBytes = sample switch { Sample.Int16 => 2, Sample.Int24 => 3, _ => 4 };
            _bufferFrames = (int)bufferFrames;
            _floats = new float[_bufferFrames * 2];
            _bytes = new byte[_bufferFrames * 2 * _containerBytes];
            _streaming = false;
            LatencyMs = (int)(_bufferFrames * 1000L / rate) + (_exclusive ? 0 : 10);
            Description = Loc.T(_exclusive ? "out_exclusive" : "out_shared") +
                          " · " + Loc.F("unit_khz", (rate / 1000.0).ToString("0.#", Loc.Culture)) + " · " + sample switch
                          {
                              Sample.Float32 => Loc.F("unit_bit", 32) + " float",
                              Sample.Int32 => Loc.F("unit_bit", 32),
                              Sample.Int24In32 or Sample.Int24 => Loc.F("unit_bit", 24),
                              _ => Loc.F("unit_bit", 16)
                          } + " · " + DeviceName(_device);
            LastError = null;
            return true;
        }
        finally { Marshal.FreeHGlobal(fmt); }
    }

    private void CloseClient()
    {
        if (_client is not null) { try { _client.Stop(); } catch (Exception) { } }
        Release(ref _render);
        Release(ref _client);
        _streaming = false;
        _idleSince = -1;
    }

    private static void Release<T>(ref T? o) where T : class
    {
        if (o is not null) { try { Marshal.ReleaseComObject(o); } catch (Exception) { } }
        o = null;
    }

    /// <summary>Подлить данные. prefill — перед стартом: заполнить весь буфер.</summary>
    private bool FeedOnce(bool prefill)
    {
        if (_client is null || _render is null) return false;
        int frames;
        if (_exclusive) frames = _bufferFrames;
        else
        {
            int hr0 = _client.GetCurrentPadding(out uint padding);
            if (hr0 < 0) return Recover(hr0);
            frames = _bufferFrames - (int)padding;
        }
        if (frames <= 0) return true;

        int hr = _render.GetBuffer((uint)frames, out IntPtr data);
        if (hr < 0) return Recover(hr);
        int written = 0;
        if (!_ended && _fill is { } fill)
        {
            try { written = fill(_floats, frames); }
            catch (Exception ex) { LastError = ex.Message; written = 0; }
            if (written <= 0) _ended = true;
        }
        if (written <= 0)
        {
            _render.ReleaseBuffer((uint)frames, 2 /*AUDCLNT_BUFFERFLAGS_SILENT*/);
            return true;
        }
        if (written < frames) Array.Clear(_floats, written * 2, (frames - written) * 2);
        int bytes = Convert(_floats, frames * 2, _bytes);
        Marshal.Copy(_bytes, 0, data, bytes);
        _render.ReleaseBuffer((uint)frames, 0);
        return true;
    }

    /// <summary>Карту выдернули/сменили: переоткрыть на той же частоте (или системной картой).</summary>
    private bool Recover(int hr)
    {
        LastError = Explain(hr);
        bool was = _streaming;
        CloseClient();
        if (hr != AUDCLNT_E_DEVICE_INVALIDATED || _recovering) return false;
        _recovering = true;
        try
        {
            Release(ref _device);
            if (!OpenClient(_rate) || !FeedOnce(prefill: true)) return false;
            if (was && _client!.Start() >= 0) _streaming = true;
            return true;
        }
        finally { _recovering = false; }
    }
    private bool _recovering;

    // ─── форматы ─────────────────────────────────────────────────────────
    private int Convert(float[] src, int n, byte[] dst)
    {
        int o = 0;
        switch (_sample)
        {
            case Sample.Float32:
                Buffer.BlockCopy(src, 0, dst, 0, n * 4);
                return n * 4;
            case Sample.Int32:
            case Sample.Int24In32:
                for (int i = 0; i < n; i++)
                {
                    int v = ToInt(src[i], 2147483648.0);
                    if (_sample == Sample.Int24In32) v &= unchecked((int)0xFFFFFF00);
                    dst[o++] = (byte)v; dst[o++] = (byte)(v >> 8); dst[o++] = (byte)(v >> 16); dst[o++] = (byte)(v >> 24);
                }
                return o;
            case Sample.Int24:
                for (int i = 0; i < n; i++)
                {
                    int v = ToInt(src[i], 8388608.0, 8388607);
                    dst[o++] = (byte)v; dst[o++] = (byte)(v >> 8); dst[o++] = (byte)(v >> 16);
                }
                return o;
            default:
                for (int i = 0; i < n; i++)
                {
                    // 16 бит: треугольный дизер ±1 МЗР вместо простого округления
                    double d = (Rnd() - Rnd()) / 32768.0;
                    int v = ToInt((float)(src[i] + d), 32768.0, 32767);
                    dst[o++] = (byte)v; dst[o++] = (byte)(v >> 8);
                }
                return o;
        }
    }

    private static int ToInt(float v, double scale, int max = int.MaxValue)
    {
        double x = Math.Round(v * scale);
        return x >= max ? max : x <= -max - 1.0 ? -max - 1 : (int)x;
    }

    private double Rnd()
    {
        _dither ^= _dither << 13; _dither ^= _dither >> 17; _dither ^= _dither << 5;
        return _dither / 4294967296.0;
    }

    private static IEnumerable<int> RateCandidates(int source)
    {
        var seen = new HashSet<int>();
        if (source >= 8000 && seen.Add(source)) yield return source;
        // та же «семья» частот: кратно 44,1 или 48 кГц — без дробного пересчёта
        int[] family = source > 0 && source % 11025 == 0
            ? new[] { 176400, 88200, 44100, 192000, 96000, 48000 }
            : new[] { 192000, 96000, 48000, 176400, 88200, 44100 };
        foreach (int r in family)
            if ((source <= 0 || r <= Math.Max(source, 48000)) && seen.Add(r)) yield return r;
        foreach (int r in family) if (seen.Add(r)) yield return r;
    }

    /// <summary>Лучший формат, который драйвер принимает в эксклюзиве (память под формат — вызывающему).</summary>
    private static (IntPtr, Sample)? Negotiate(Com.IAudioClient client, int rate)
    {
        foreach (var s in new[] { Sample.Int32, Sample.Int24In32, Sample.Int24, Sample.Float32, Sample.Int16 })
        {
            IntPtr fmt = MakeFormat(rate, s);
            if (client.IsFormatSupported(1, fmt, IntPtr.Zero) == 0) return (fmt, s);
            Marshal.FreeHGlobal(fmt);
        }
        return null;
    }

    private static int? MixRate(Com.IAudioClient client)
    {
        if (client.GetMixFormat(out IntPtr p) < 0 || p == IntPtr.Zero) return null;
        int rate = Marshal.ReadInt32(p, 4);
        Marshal.FreeCoTaskMem(p);
        return rate;
    }

    /// <summary>WAVEFORMATEXTENSIBLE, стерео (40 байт, раскладка по mmreg.h).</summary>
    private static IntPtr MakeFormat(int rate, Sample s)
    {
        int container = s switch { Sample.Int16 => 16, Sample.Int24 => 24, _ => 32 };
        int valid = s is Sample.Int24In32 ? 24 : container;
        int block = 2 * container / 8;
        IntPtr p = Marshal.AllocHGlobal(40);
        Marshal.WriteInt16(p, 0, unchecked((short)0xFFFE));
        Marshal.WriteInt16(p, 2, 2);
        Marshal.WriteInt32(p, 4, rate);
        Marshal.WriteInt32(p, 8, rate * block);
        Marshal.WriteInt16(p, 12, (short)block);
        Marshal.WriteInt16(p, 14, (short)container);
        Marshal.WriteInt16(p, 16, 22);
        Marshal.WriteInt16(p, 18, (short)valid);
        Marshal.WriteInt32(p, 20, 3);                     // перед-лево | перед-право
        var sub = new Guid(s == Sample.Float32 ? 3 : 1, 0, 0x10, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
        Marshal.Copy(sub.ToByteArray(), 0, p + 24, 16);
        return p;
    }

    private const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
    private const int AUDCLNT_E_UNSUPPORTED_FORMAT = unchecked((int)0x88890008);
    private const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A);
    private const int AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED = unchecked((int)0x8889000E);
    private const int AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED = unchecked((int)0x88890019);
    private const int AUDCLNT_E_INVALID_DEVICE_PERIOD = unchecked((int)0x88890020);
    private const int E_INVALIDARG = unchecked((int)0x80070057);

    private static string Explain(int hr) => hr switch
    {
        AUDCLNT_E_DEVICE_IN_USE => Loc.T("out_busy"),
        AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED => Loc.T("out_exclusive_forbidden"),
        AUDCLNT_E_UNSUPPORTED_FORMAT => Loc.T("out_format_unsupported"),
        AUDCLNT_E_DEVICE_INVALIDATED => Loc.T("out_unplugged"),
        _ => Loc.F("out_wasapi_error", hr.ToString("X8"))
    };

    // ─── список устройств ────────────────────────────────────────────────
    public sealed record Device(string Id, string Name);

    /// <summary>Активные устройства вывода (пустой список, если WASAPI недоступен).</summary>
    public static List<Device> Devices()
    {
        return Task.Run(() =>
        {
            var list = new List<Device>();
            try
            {
                var en = (Com.IMMDeviceEnumerator)new Com.MMDeviceEnumerator();
                if (en.EnumAudioEndpoints(0, 1 /*ACTIVE*/, out var col) >= 0)
                {
                    col.GetCount(out uint n);
                    for (uint i = 0; i < n; i++)
                    {
                        if (col.Item(i, out var dev) < 0) continue;
                        dev.GetId(out string id);
                        list.Add(new Device(id, DeviceName(dev)));
                        Marshal.ReleaseComObject(dev);
                    }
                    Marshal.ReleaseComObject(col);
                }
                Marshal.ReleaseComObject(en);
            }
            catch (Exception) { }
            return list;
        }).Result;
    }

    private static string DeviceName(Com.IMMDevice? dev)
    {
        if (dev is null) return "";
        try
        {
            if (dev.OpenPropertyStore(0, out var store) < 0) return "";
            var key = new Com.PropertyKey { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            string name = "";
            if (store.GetValue(ref key, out var pv) >= 0)
            {
                if (pv.vt == 31 /*VT_LPWSTR*/) name = Marshal.PtrToStringUni(pv.p) ?? "";
                PropVariantClear(ref pv);
            }
            Marshal.ReleaseComObject(store);
            return name;
        }
        catch (Exception) { return ""; }
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Com.PropVariant pv);
    [DllImport("avrt.dll", CharSet = CharSet.Unicode)] private static extern IntPtr AvSetMmThreadCharacteristics(string task, ref int index);
    [DllImport("avrt.dll")] private static extern bool AvRevertMmThreadCharacteristics(IntPtr h);

    /// <summary>
    /// Автотест без звука: список устройств, частота микшера, какие частоты карта берёт в
    /// эксклюзиве (только вопрос драйверу, устройство не захватывается), поток тишины в общем
    /// режиме — позиция идёт, ошибок нет; упаковка 24/32/16 бит.
    /// </summary>
    public static string SelfTest()
    {
        var log = new System.Text.StringBuilder();
        void Check(bool ok, string what) => log.AppendLine((ok ? "[ok] " : "[ОШИБКА] ") + what);

        var devices = Devices();
        Check(devices.Count > 0, $"устройств вывода: {devices.Count}");
        foreach (var d in devices) log.AppendLine("     · " + d.Name);

        using (var shared = new WasapiOut(OutputMode.Shared, null))
        {
            int mix = shared.PreferredRate(96000);
            Check(mix >= 8000, $"общий режим: частота микшера {mix} Гц");
            long calls = 0, frames = 0;
            shared.Fill = (buf, n) => { Interlocked.Increment(ref calls); Array.Clear(buf, 0, n * 2); frames += n; return n; };
            bool started = shared.Start(mix);
            Check(started, "общий режим открылся: " + shared.Description + (shared.LastError is { } e ? " / " + e : ""));
            Thread.Sleep(600);
            shared.Pause();
            Thread.Sleep(150);
            long afterPause = Interlocked.Read(ref calls);
            Thread.Sleep(300);
            Check(started && frames > mix / 4, $"тишина подаётся: {frames} кадров за 0,6 с");
            Check(Interlocked.Read(ref calls) == afterPause, "на паузе данные не запрашиваются");
            shared.Silence();
        }

        using (var excl = new WasapiOut(OutputMode.Exclusive, null))
        {
            int r44 = excl.PreferredRate(44100), r96 = excl.PreferredRate(96000), r192 = excl.PreferredRate(192000);
            Check(r44 > 0 && r96 > 0, $"эксклюзив (только опрос): 44,1 → {r44}, 96 → {r96}, 192 → {r192}");
        }

        var t = new WasapiOut(OutputMode.Shared, null);
        t._sample = Sample.Int24;
        var b = new byte[6];
        t.Convert(new[] { 1f, -1f }, 2, b);
        Check(b[0] == 0xFF && b[1] == 0xFF && b[2] == 0x7F && b[3] == 0 && b[4] == 0 && b[5] == 0x80, "24 бит: +1 → 7FFFFF, −1 → 800000");
        t._sample = Sample.Int32;
        var c = new byte[8];
        t.Convert(new[] { 0.5f, 2f }, 2, c);
        Check(BitConverter.ToInt32(c, 0) == 1 << 30 && BitConverter.ToInt32(c, 4) == int.MaxValue, "32 бит: 0,5 → 2^30, перегруз зажат");
        t.Dispose();
        return log.ToString();
    }
}

/// <summary>COM-интерфейсы Core Audio (порядок методов — как в mmdeviceapi.h / audioclient.h).</summary>
internal static class Com
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey { public Guid fmtid; public int pid; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort vt, r1, r2, r3;
        public IntPtr p, p2;
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }
}
