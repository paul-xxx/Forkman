using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Hoditman.Core.Streams;

/// <summary>Поток только для чтения, у которого можно подсмотреть начало.</summary>
internal sealed class PeekStream : ReadOnlyStream
{
    private readonly Stream _inner;
    private readonly byte[] _buffer = new byte[16 * 1024];
    private int _at, _filled;

    public PeekStream(Stream inner) => _inner = inner;

    /// <summary>До <paramref name="count"/> байт вперёд, не забирая их.</summary>
    public ReadOnlySpan<byte> Peek(int count)
    {
        count = Math.Min(count, _buffer.Length);
        if (_at + count > _buffer.Length)
        {
            Buffer.BlockCopy(_buffer, _at, _buffer, 0, _filled - _at);
            _filled -= _at;
            _at = 0;
        }
        while (_filled - _at < count)
        {
            int n = _inner.Read(_buffer, _filled, _buffer.Length - _filled);
            if (n <= 0) break;
            _filled += n;
        }
        return _buffer.AsSpan(_at, Math.Min(count, _filled - _at));
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count == 0) return 0;
        if (_at == _filled)
        {
            _at = _filled = 0;
            if (count >= _buffer.Length) return _inner.Read(buffer, offset, count);
            _filled = Math.Max(0, _inner.Read(_buffer, 0, _buffer.Length));
        }
        int n = Math.Min(count, _filled - _at);
        Buffer.BlockCopy(_buffer, _at, buffer, offset, n);
        _at += n;
        return n;
    }

    public void Send(byte[] bytes) => _inner.Write(bytes, 0, bytes.Length);

    public bool Fill(byte[] buffer, int count)
    {
        for (int got = 0; got < count;)
        {
            int n = Read(buffer, got, count - got);
            if (n <= 0) return false;
            got += n;
        }
        return true;
    }

    public string? Line()
    {
        var line = new List<byte>();
        var one = new byte[1];
        while (Read(one, 0, 1) == 1)
        {
            if (one[0] == '\n') return RadioLink.Decode(line.ToArray()).TrimEnd('\r');
            if (line.Count > 16 * 1024) throw new IOException("слишком длинный заголовок");
            line.Add(one[0]);
        }
        return line.Count > 0 ? RadioLink.Decode(line.ToArray()) : null;
    }

    protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
}

internal abstract class ReadOnlyStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Соединение, которое закрывается по отмене даже посреди чтения.</summary>
internal static class Wire
{
    public static Stream Connect(Uri url, int port, bool secure, CancellationToken stop)
    {
        var client = new TcpClient();
        try
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                limit.CancelAfter(10_000);
                try { client.ConnectAsync(url.Host.Trim('[', ']'), port, limit.Token).AsTask().GetAwaiter().GetResult(); }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("сервер не отвечает"); }
            }
            client.NoDelay = true;
            client.ReceiveTimeout = client.SendTimeout = 15_000;
            Stream stream = new Owned(client, stop);
            if (!secure) return stream;
            var tls = new SslStream(stream);
            tls.AuthenticateAsClient(url.IdnHost);
            return tls;
        }
        catch { client.Dispose(); throw; }
    }

    private sealed class Owned : Stream
    {
        private readonly TcpClient _client;
        private readonly NetworkStream _net;
        private readonly CancellationTokenRegistration _stop;

        public Owned(TcpClient client, CancellationToken stop)
        {
            _client = client;
            _net = client.GetStream();
            _stop = stop.Register(client.Dispose);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _net.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _net.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _net.Write(buffer, offset, count);
        protected override void Dispose(bool disposing)
        {
            if (disposing) { _stop.Dispose(); _client.Dispose(); }
            base.Dispose(disposing);
        }
    }

    public static string? Basic(Uri url) => url.UserInfo.Length == 0 ? null
        : "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(url.UserInfo))) + "\r\n";
}

/// <summary>
/// Простой HTTP GET. Свой, потому что старые серверы Shoutcast отвечают «ICY 200 OK» — для обычных
/// библиотек это не HTTP, — а в сам звук вставляют названия песен.
/// </summary>
internal sealed class HttpReply : IDisposable
{
    public required Uri Url { get; init; }
    public required PeekStream Body { get; init; }
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string this[string name] => Headers.TryGetValue(name, out var v) ? v : "";
    /// <summary>Длина известна: это файл, а не эфир.</summary>
    public bool Finite { get; private init; }

    public static HttpReply Get(Uri url, CancellationToken stop, Action<string>? title = null)
    {
        for (int hop = 0; hop < 8; hop++)
        {
            bool secure = url.Scheme == Uri.UriSchemeHttps;
            var wire = new PeekStream(Wire.Connect(url, url.Port, secure, stop));
            try
            {
                string host = url.IdnHost.Contains(':') ? "[" + url.IdnHost + "]" : url.IdnHost;
                string ask = $"GET {url.PathAndQuery} HTTP/1.1\r\nHost: {host}{(url.IsDefaultPort ? "" : ":" + url.Port)}\r\n"
                           + "User-Agent: HODITMAN\r\nAccept: */*\r\nConnection: close\r\n" + (title is null ? "" : "Icy-MetaData: 1\r\n") + Wire.Basic(url) + "\r\n";
                wire.Send(Encoding.ASCII.GetBytes(ask));
                var status = (wire.Line() ?? throw new IOException("сервер закрыл соединение")).Split(' ', 3);
                if (status.Length < 2 || !(status[0] == "ICY" || status[0].StartsWith("HTTP/", StringComparison.Ordinal)) || !int.TryParse(status[1], out int code))
                    throw new IOException("сервер ответил не по HTTP");
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                while (wire.Line() is { Length: > 0 } line)
                {
                    int colon = line.IndexOf(':');
                    if (colon > 0 && headers.Count < 200) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                }
                if (code is 301 or 302 or 303 or 307 or 308 && headers.TryGetValue("Location", out var to))
                {
                    var next = RadioLink.Join(url, to) ?? throw new IOException("перенаправление не туда");
                    if (next.Scheme != Uri.UriSchemeHttp && next.Scheme != Uri.UriSchemeHttps) throw new IOException("перенаправление не туда");
                    url = next;
                    wire.Dispose();
                    continue;
                }
                if (code != 200) throw new IOException("HTTP " + code);

                Stream body = wire;
                bool chunked = headers.TryGetValue("Transfer-Encoding", out var transfer) && transfer.Contains("chunked", StringComparison.OrdinalIgnoreCase);
                long length = !chunked && headers.TryGetValue("Content-Length", out var size) && long.TryParse(size, out long bytes) ? bytes : -1;
                // Icecast иногда обещает огромную длину для бесконечного эфира
                bool finite = length is > 0 and < 2_000_000_000 && !headers.ContainsKey("icy-metaint") && !headers.ContainsKey("icy-name");
                if (chunked) body = new ChunkedBody(wire);
                else if (finite) body = new CutBody(wire, length);
                if (title is not null && headers.TryGetValue("icy-metaint", out var every) && int.TryParse(every, out int step) && step > 0)
                    body = new IcyBody(new PeekStream(body), step, title);
                var reply = new HttpReply { Url = url, Body = body as PeekStream ?? new PeekStream(body), Finite = finite };
                foreach (var (key, value) in headers) reply.Headers[key] = value;
                return reply;
            }
            catch { wire.Dispose(); throw; }
        }
        throw new IOException("слишком много перенаправлений");
    }

    public string Text(int limit = 512 * 1024)
    {
        var all = new MemoryStream();
        var part = new byte[8192];
        int n;
        while (all.Length < limit && (n = Body.Read(part, 0, part.Length)) > 0) all.Write(part, 0, n);
        return RadioLink.Decode(all.ToArray());
    }

    public void Dispose() => Body.Dispose();

    private sealed class ChunkedBody : ReadOnlyStream
    {
        private readonly PeekStream _in;
        private long _left;
        private bool _first = true, _done;
        public ChunkedBody(PeekStream inner) => _in = inner;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_done || count == 0) return 0;
            if (_left == 0)
            {
                if (!_first) _in.Line();
                _first = false;
                string size = (_in.Line() ?? "").Split(';')[0].Trim();
                if (!long.TryParse(size, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _left) || _left <= 0) { _done = true; return 0; }
            }
            int n = _in.Read(buffer, offset, (int)Math.Min(count, _left));
            _left -= n;
            return n;
        }

        protected override void Dispose(bool disposing) { if (disposing) _in.Dispose(); base.Dispose(disposing); }
    }

    private sealed class CutBody : ReadOnlyStream
    {
        private readonly Stream _in;
        private long _left;
        public CutBody(Stream inner, long length) => (_in, _left) = (inner, length);

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_left <= 0) return 0;
            int n = _in.Read(buffer, offset, (int)Math.Min(count, _left));
            _left -= n;
            return n;
        }

        protected override void Dispose(bool disposing) { if (disposing) _in.Dispose(); base.Dispose(disposing); }
    }
}

/// <summary>Через каждые N байт звука сервер вставляет блок с названием песни: блок вынимаем, звук отдаём.</summary>
internal sealed class IcyBody : ReadOnlyStream
{
    private readonly PeekStream _in;
    private readonly int _every;
    private readonly Action<string> _title;
    private readonly byte[] _block = new byte[255 * 16 + 1];
    private int _left;

    public IcyBody(PeekStream inner, int every, Action<string> title)
    {
        _in = inner;
        _every = _left = every;
        _title = title;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count == 0) return 0;
        if (_left == 0)
        {
            if (!_in.Fill(_block, 1)) return 0;
            int size = _block[0] * 16;
            if (size > 0)
            {
                if (!_in.Fill(_block, size)) return 0;
                if (RadioLink.IcyTitle(RadioLink.Decode(_block.AsSpan(0, size)).TrimEnd('\0')) is { } title) _title(title);
            }
            _left = _every;
        }
        int n = _in.Read(buffer, offset, Math.Min(count, _left));
        _left -= n;
        return n;
    }

    protected override void Dispose(bool disposing) { if (disposing) _in.Dispose(); base.Dispose(disposing); }
}
