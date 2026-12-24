using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Hoditman.Core.Streams;

namespace Hoditman.PC;

/// <summary>
/// Одно соединение с потоком на ПК. Обычное радио качает ядро (оно же вынимает названия песен) и отдаёт
/// ffmpeg только сжатый звук; HLS и RTSP ffmpeg открывает сам.
/// </summary>
internal sealed class FfmpegRadio : ILiveSound
{
    private readonly RadioConnection _link;
    private readonly Process _process;
    private readonly CancellationTokenRegistration _stop;
    private readonly byte[] _bytes = new byte[2048 * 8];
    private int _carry;
    private volatile string? _fault;

    public int Rate { get; }
    public bool Finite => _link.Finite;

    public FfmpegRadio(LiveRadio radio, CancellationToken stop)
    {
        Rate = radio.Rate;
        _link = RadioConnection.Open(radio.Url, radio.SetSong, stop);
        try
        {
            radio.Describe(_link.Name, _link.Codec, _link.Kbps);
            var info = new ProcessStartInfo
            {
                FileName = FFTools.Ffmpeg, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            void Add(params string[] args) { foreach (string a in args) info.ArgumentList.Add(a); }
            Add("-hide_banner", "-loglevel", "error", "-probesize", "128k", "-analyzeduration", "1500000");
            // плейлист приходит из сети: читать по нему файлы с диска нельзя
            if (_link.Kind != RadioConnection.Form.Audio) Add("-protocol_whitelist", "http,https,tcp,tls,crypto,rtsp,rtp,udp,httpproxy");
            if (_link.Kind == RadioConnection.Form.Rtsp) Add("-rtsp_transport", "tcp");
            Add("-i", _link.Kind == RadioConnection.Form.Audio ? "pipe:0" : _link.Url, "-vn", "-ac", "2", "-ar", Rate.ToString(System.Globalization.CultureInfo.InvariantCulture), "-f", "f32le", "-c:a", "pcm_f32le", "-");
            _process = Process.Start(info) ?? throw new IOException(Loc.T("ffmpeg_not_started"));
            _process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _fault ??= e.Data; };
            _process.BeginErrorReadLine();
            _stop = stop.Register(Kill);
            if (_link.Body is { } body) new Thread(() => Pump(body)) { IsBackground = true, Name = "hoditman-radio-in" }.Start();
            else _process.StandardInput.Close();
        }
        catch { _link.Dispose(); throw; }
    }

    private void Pump(Stream body)
    {
        var part = new byte[8192];
        try
        {
            var to = _process.StandardInput.BaseStream;
            int n;
            while ((n = body.Read(part, 0, part.Length)) > 0) { to.Write(part, 0, n); to.Flush(); }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or System.Net.Sockets.SocketException) { }
        try { _process.StandardInput.Close(); } catch (Exception) { }          // ffmpeg отдаст остаток и выйдет
    }

    public int Read(float[] buffer, int frames)
    {
        int want = Math.Min(_bytes.Length, frames * 8);
        while (true)
        {
            int n = _process.StandardOutput.BaseStream.Read(_bytes, _carry, want - _carry);
            if (n <= 0) return _fault is { } why && !Finite ? throw new IOException("ffmpeg: " + why) : 0;
            int total = _carry + n, whole = total / 8;
            _carry = total - whole * 8;
            if (whole == 0) continue;
            Buffer.BlockCopy(_bytes, 0, buffer, 0, whole * 8);
            if (_carry > 0) Buffer.BlockCopy(_bytes, whole * 8, _bytes, 0, _carry);
            return whole;
        }
    }

    private void Kill() { try { if (!_process.HasExited) _process.Kill(); } catch (Exception) { } }

    public void Dispose()
    {
        _stop.Dispose();
        Kill();
        _link.Dispose();
        _process.Dispose();
    }
}
