using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Walkman.Player.Win;

/// <summary>
/// Запасной вывод через winmm waveOut (если WASAPI недоступен): 16 бит, стерео, частота —
/// какую попросит движок (Windows пересчитает сама); буферы по 2048 кадров, 4 штуки.
/// </summary>
public sealed class WaveOut : IAudioOutput
{
    private const int BufferFrames = 2048;
    private const int BufferCount = 4;
    private int SampleRate = 48_000;
    private const int Channels = 2;
    private const int BytesPerFrame = Channels * 2;

    // флаги WAVEHDR (по winmm.h): WHDR_DONE = 0x1, WHDR_PREPARED = 0x2, WHDR_INQUEUE = 0x10
    private const uint WhdrDone = 0x00000001;
    private const uint WhdrInQueue = 0x00000010;

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hWaveOut, int uDeviceID, ref WaveFormatEx lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint dwFlags);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutPause(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutRestart(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutGetPosition(IntPtr hWaveOut, ref MmTime pmmt, int cbmmt);

    /// <summary>MMTIME: 4 байта типа + 8 байт union. Итого 12 — столько и надо передавать в API.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 12)]
    private struct MmTime
    {
        public uint wType;
        public uint value1;
        public uint value2;
    }

    private readonly IntPtr[] _headers = new IntPtr[BufferCount];
    private readonly byte[][] _buffers = new byte[BufferCount][];
    private readonly bool[] _queued = new bool[BufferCount];
    private IntPtr _handle;
    private bool _open;
    private bool _paused;
    private int _next;

    /// <summary>Поставщик данных: заполняет interleaved float[-1..1], возвращает число кадров (0 = конец).</summary>
    public Func<float[], int, int>? Fill { get; set; }

    public int LatencyMs => BufferCount * BufferFrames * 1000 / SampleRate;
    /// <summary>Код последней ошибки открытия (0 — всё хорошо).</summary>
    public int OpenError { get; private set; }
    string? IAudioOutput.LastError => OpenError != 0 ? Loc.F("out_waveout_code", OpenError) : PumpError;
    public string Description => Loc.T("out_compat") + " · " +
        Loc.F("unit_khz", (SampleRate / 1000.0).ToString("0.#", Loc.Culture)) + " · " + Loc.F("unit_bit", 16);
    public int PreferredRate(int sourceRate) => 48_000;

    private Thread? _pump;
    private CancellationTokenSource? _pumpCts;
    /// <summary>Код последней ошибки waveOutWrite (0 — всё хорошо).</summary>
    public int LastWriteError { get; private set; }
    /// <summary>Сколько буферов реально отдано драйверу и сколько раз не нашли свободный.</summary>
    public long Writes { get; private set; }
    public long Misses { get; private set; }
    public string? PumpError { get; private set; }
    public bool IsOpen => _open;
    public bool IsPaused => _paused;

    /// <summary>Позиция воспроизведения в секундах по данным драйвера.</summary>
    public double PositionSeconds
    {
        get
        {
            if (!_open) return 0;
            var t = new MmTime { wType = 0x0004 /* TIME_SAMPLES */ };
            if (waveOutGetPosition(_handle, ref t, 12) != 0) return 0;
            ulong samples = t.value1;
            return samples / (double)SampleRate;
        }
    }

    public void Open()
    {
        if (_open) return;

        var format = new WaveFormatEx
        {
            wFormatTag = 1,                       // PCM
            nChannels = Channels,
            nSamplesPerSec = (uint)SampleRate,
            wBitsPerSample = 16,
            nBlockAlign = BytesPerFrame,
            nAvgBytesPerSec = (uint)(SampleRate * BytesPerFrame),
            cbSize = 0
        };

        int rc = waveOutOpen(out _handle, -1 /*WAVE_MAPPER*/, ref format, IntPtr.Zero, IntPtr.Zero, 0);
        OpenError = rc;
        if (rc != 0) throw new InvalidOperationException(Loc.F("out_waveout_none", rc));

        for (int i = 0; i < BufferCount; i++)
        {
            _buffers[i] = new byte[BufferFrames * BytesPerFrame];
            _headers[i] = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHeader>());
            var header = new WaveHeader { lpData = Marshal.AllocHGlobal(_buffers[i].Length), dwBufferLength = (uint)_buffers[i].Length };
            Marshal.StructureToPtr(header, _headers[i], false);
            waveOutPrepareHeader(_handle, _headers[i], Marshal.SizeOf<WaveHeader>());
        }

        _open = true;
        _paused = false;
        _next = 0;
        Array.Clear(_queued);
    }

    /// <summary>Открывает устройство (на нужной частоте) и запускает поток подачи.</summary>
    public bool Start(int rate)
    {
        try
        {
            if (_open && rate != SampleRate) { StopPump(); Dispose(); }
            SampleRate = rate;
            Open();
        }
        catch (Exception)
        {
            return false;
        }
        Resume();
        if (_pump is null)
        {
            _pumpCts = new CancellationTokenSource();
            var token = _pumpCts.Token;
            _pump = new Thread(() => Pump(token)) { IsBackground = true, Name = "walkman-waveout" };
            _pump.Start();
        }
        return true;
    }

    private void StopPump()
    {
        _pumpCts?.Cancel();
        if (_pump is not null && _pump != Thread.CurrentThread) _pump.Join(500);
        _pump = null;
        _pumpCts = null;
    }

    /// <summary>Подбрасывает готовые буферы; вызывать из отдельного потока.</summary>
    public void Pump(CancellationToken token)
    {
        if (!_open || Fill is null) return;
        var floats = new float[BufferFrames * Channels];

        while (!token.IsCancellationRequested && _open)
        {
            if (_paused)
            {
                Thread.Sleep(10);
                continue;
            }

            int idx = FindFreeBuffer();
            if (idx < 0)
            {
                Misses++;
                Thread.Sleep(2);
                continue;
            }

            int frames;
            try
            {
                frames = Fill(floats, BufferFrames);
            }
            catch (Exception ex)
            {
                // обработка блока упала — сообщаем и выходим, чтобы не сыпать мусором в драйвер
                PumpError = $"{ex.GetType().Name}: {ex.Message}";
                break;
            }
            if (frames <= 0) break;

            var data = _buffers[idx];
            int n = frames * Channels;
            for (int i = 0; i < n; i++)
            {
                float v = Math.Clamp(floats[i], -1f, 1f);
                short s = (short)MathF.Round(v * 32767f);
                data[2 * i] = (byte)(s & 0xFF);
                data[2 * i + 1] = (byte)((s >> 8) & 0xFF);
            }

            var hdr = Marshal.PtrToStructure<WaveHeader>(_headers[idx]);
            int bytes = frames * BytesPerFrame;
            // ВАЖНО: драйвер читает память по hdr.lpData, а сэмплы мы готовим в управляемом
            // массиве data — их обязательно надо скопировать в этот блок, иначе в эфир
            // уходит незаполненная память (слышен только треск).
            Marshal.Copy(data, 0, hdr.lpData, bytes);
            hdr.dwBufferLength = (uint)bytes;
            hdr.dwFlags &= ~WhdrDone;             // снять WHDR_DONE перед новой записью
            Marshal.StructureToPtr(hdr, _headers[idx], false);

            // самопроверка: читаем обратно первые 32 байта и сверяем с тем, что положили
            var check = new byte[32];
            Marshal.Copy(hdr.lpData, check, 0, Math.Min(32, bytes));
            for (int i = 0; i < Math.Min(32, bytes); i++)
            {
                if (check[i] != data[i]) { PumpError = "содержимое буфера не совпало с источником"; break; }
            }

            int rc = waveOutWrite(_handle, _headers[idx], Marshal.SizeOf<WaveHeader>());
            LastWriteError = rc;
            Writes++;
            if (rc != 0)
            {
                // драйвер не принял буфер — помечаем свободным, иначе поток встанет навсегда
                _queued[idx] = false;
                PumpError = $"waveOutWrite: {rc}";
                Thread.Sleep(5);
            }
        }
    }

    private int FindFreeBuffer()
    {
        for (int i = 0; i < BufferCount; i++)
        {
            int idx = (_next + i) % BufferCount;
            // свободен, если ещё ни разу не отдавали драйверу либо драйвер уже отыграл его (WHDR_DONE)
            if (!_queued[idx])
            {
                _next = (idx + 1) % BufferCount;
                _queued[idx] = true;
                return idx;
            }
            var hdr = Marshal.PtrToStructure<WaveHeader>(_headers[idx]);
            if ((hdr.dwFlags & WhdrDone) != 0)   // драйвер отыграл буфер
            {
                _next = (idx + 1) % BufferCount;
                return idx;
            }
        }
        return -1;
    }

    public void Pause()
    {
        if (!_open) return;
        _paused = true;
        waveOutPause(_handle);
    }

    public void Resume()
    {
        if (!_open) return;
        _paused = false;
        waveOutRestart(_handle);
    }

    public void Silence()
    {
        StopPump();
        if (!_open) return;
        waveOutReset(_handle);
        Array.Clear(_queued);
        _next = 0;
        _paused = false;                 // иначе после Stop() следующий Pump будет вечно спать
        _ = WhdrInQueue;
    }

    public void Dispose()
    {
        StopPump();
        if (!_open) return;
        try
        {
            waveOutReset(_handle);
            for (int i = 0; i < BufferCount; i++)
            {
                waveOutUnprepareHeader(_handle, _headers[i], Marshal.SizeOf<WaveHeader>());
                var hdr = Marshal.PtrToStructure<WaveHeader>(_headers[i]);
                Marshal.FreeHGlobal(hdr.lpData);
                Marshal.FreeHGlobal(_headers[i]);
            }
            waveOutClose(_handle);
        }
        catch (Exception) { }
        _open = false;
    }
}
