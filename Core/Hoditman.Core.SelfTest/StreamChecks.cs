using System.Net;
using System.Net.Sockets;
using System.Text;
using Hoditman.Core.Audio;
using Hoditman.Core.Cassette;
using Hoditman.Core.Sound;
using Hoditman.Core.Streams;

/// <summary>Потоки: всё на своём компьютере, наружу не ходит.</summary>
internal static class StreamChecks
{
    private const string Song = "Кино - Группа крови";

    private static byte[] Mp3(int frames)
    {
        var all = new byte[417 * frames];
        for (int i = 0; i < frames; i++) new byte[] { 0xFF, 0xFB, 0x90, 0x00 }.CopyTo(all, i * 417);
        return all;
    }

    /// <summary>Сервер на 127.0.0.1: первая строка запроса → байты ответа.</summary>
    private static TcpListener Serve(Func<string, byte[]> answer, Action<string, NetworkStream>? talk = null)
    {
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await server.AcceptTcpClientAsync(); } catch (Exception) { return; }
                _ = Task.Run(() =>
                {
                    try
                    {
                        using (client)
                        {
                            var net = client.GetStream();
                            while (true)
                            {
                                var ask = new StringBuilder();
                                while (!ask.ToString().EndsWith("\r\n\r\n")) { int b = net.ReadByte(); if (b < 0) return; ask.Append((char)b); }
                                if (talk is null) { net.Write(answer(ask.ToString())); return; }
                                talk(ask.ToString(), net);
                            }
                        }
                    }
                    catch (Exception) { }
                });
            }
        });
        return server;
    }

    private static int Count(IPacketSource packets)
    {
        int n = 0;
        while (packets.Next() is not null) n++;
        return n;
    }

    public static void Run(Action<string, bool, string> check)
    {
        check("ссылка: что ссылка, а что нет", RadioLink.Clean(" radio.example.com:8000/live ") == "http://radio.example.com:8000/live" && RadioLink.Clean("rtsp://a.b/c") is not null
            && RadioLink.Clean("file:///c:/x.mp3") is null && RadioLink.Clean("просто слова") is null && !RadioLink.Is(@"D:\music\a.mp3"), "");
        var from = new Uri("http://h.test/dir/list.pls");
        check("плейлисты: PLS, M3U, XSPF", RadioLink.Playlist("[playlist]\nFile1=http://a.test/1\nFile2=two", from).SequenceEqual(new[] { "http://a.test/1", "http://h.test/dir/two" })
            && RadioLink.Playlist("#EXTM3U\n#EXTINF:-1,x\nhttp://a.test/1\nfile:///etc/passwd\n", from).SequenceEqual(new[] { "http://a.test/1" })
            && RadioLink.Playlist("<?xml?><location>http://a.test/1?a=1&amp;b=2</location>", from).SequenceEqual(new[] { "http://a.test/1?a=1&b=2" }), "");
        check("относительные ссылки: /путь, //сервер, имя", RadioLink.Join(from, "/live")?.AbsoluteUri == "http://h.test/live" && RadioLink.Join(from, "//b.test/x")?.AbsoluteUri == "http://b.test/x"
            && RadioLink.Join(from, "seg1.ts?a=1")?.AbsoluteUri == "http://h.test/dir/seg1.ts?a=1" && RadioLink.Join(from, "https://c.test/")?.AbsoluteUri == "https://c.test/", "");
        var old = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
        check("названия песен: UTF-8, Windows-1251, апостроф", RadioLink.Decode(old.GetBytes(Song)) == Song && RadioLink.Decode(Encoding.UTF8.GetBytes(Song)) == Song
            && RadioLink.Decode(Encoding.Latin1.GetBytes("Beyoncé - Déjà Vu")) == "Beyoncé - Déjà Vu" && RadioLink.IcyTitle("StreamTitle='Guns N' Roses - Don't Cry';StreamUrl='';") == "Guns N' Roses - Don't Cry"
            && RadioLink.Split("A - B - C") == ("A", "B - C"), "");

        // радио старого образца: «ICY 200 OK», название внутри звука, ссылка через плейлист и перенаправление
        var sound = Mp3(120);
        var icy = new MemoryStream();
        icy.Write(Encoding.ASCII.GetBytes("ICY 200 OK\r\nicy-name:Test FM\r\nicy-br:128\r\nicy-metaint:1000\r\ncontent-type:audio/mpeg\r\n\r\n"));
        var title = new byte[64];
        old.GetBytes($"StreamTitle='{Song}';").CopyTo(title, 0);
        for (int at = 0; at < sound.Length; at += 1000)
        {
            int n = Math.Min(1000, sound.Length - at);
            icy.Write(sound, at, n);
            if (n < 1000) break;
            if (at == 3000) { icy.WriteByte(4); icy.Write(title); } else icy.WriteByte(0);
        }
        int port = 0;
        var server = Serve(ask => ask.StartsWith("GET /list") ? Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: audio/x-mpegurl\r\nTransfer-Encoding: chunked\r\n\r\n8\r\n#EXTM3U\n\r\n5\r\n/hop\n\r\n0\r\n\r\n")
            : ask.StartsWith("GET /hop") ? Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: /live\r\n\r\n")
            : ask.StartsWith("GET /evil") ? Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: file:///c:/windows/win.ini\r\n\r\n")
            : ask.StartsWith("GET /page") ? Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\n\r\n<html>") : icy.ToArray());
        port = ((IPEndPoint)server.LocalEndpoint).Port;
        string heard = "";
        using (var link = RadioConnection.Open($"http://127.0.0.1:{port}/list", s => heard = s, default))
        {
            var packets = link.Packets(_ => { }, default);
            int n = Count(packets);
            check("радио: плейлист → перенаправление → ICY, название вынуто, звук цел", n == 120 && heard == Song && link.Name == "Test FM" && link.Kbps == 128 && packets.Format is { Rate: 44100, Channels: 2, Codec: "MP3" }, $"{n} кадров, «{heard}»");
        }
        bool Refused(string path) { try { RadioConnection.Open($"http://127.0.0.1:{port}/{path}", _ => { }, default).Dispose(); return false; } catch (IOException) { return true; } }
        check("радио: страница сайта и подмена на файл не проходят", Refused("page") && Refused("evil"), "");
        server.Stop();

        // RTSP: AAC, один кадр разрезан надвое
        var rtsp = Serve(_ => Array.Empty<byte>(), (ask, net) =>
        {
            string Reply(string head, string body = "") => $"RTSP/1.0 200 OK\r\nCSeq: 1\r\n{head}{(body.Length > 0 ? $"Content-Length: {body.Length}\r\n" : "")}\r\n{body}";
            void Send(string s) => net.Write(Encoding.ASCII.GetBytes(s));
            if (ask.StartsWith("DESCRIBE")) Send(Reply("", "v=0\r\nm=video 0 RTP/AVP 96\r\na=control:v\r\nm=audio 0 RTP/AVP 97\r\na=rtpmap:97 MPEG4-GENERIC/44100/2\r\na=fmtp:97 sizelength=13;indexlength=3;indexdeltalength=3;config=1210\r\na=control:track2\r\n"));
            else if (ask.StartsWith("SETUP")) Send(ask.Contains("/track2 ") ? Reply("Session: 77;timeout=60\r\n") : "RTSP/1.0 404 no\r\n\r\n");
            else if (!ask.StartsWith("PLAY")) Send(Reply(""));
            else
            {
                Send(Reply(""));
                void Rtp(bool last, byte[] body) { net.Write(new byte[] { (byte)'$', 0, (byte)((body.Length + 12) >> 8), (byte)(body.Length + 12), 0x80, (byte)(97 | (last ? 128 : 0)), 0, 1, 0, 0, 0, 0, 0, 0, 0, 0 }); net.Write(body); }
                Rtp(true, new byte[] { 0, 32, 0, 3 << 3, 0, 2 << 3, 1, 2, 3, 4, 5 });
                Rtp(false, new byte[] { 0, 16, 0, 5 << 3, 9, 9, 9 });
                Rtp(true, new byte[] { 0, 16, 0, 5 << 3, 9, 9 });
                net.Socket.Shutdown(SocketShutdown.Both);
            }
        });
        using (var link = RadioConnection.Open($"rtsp://127.0.0.1:{((IPEndPoint)rtsp.LocalEndpoint).Port}/x", _ => { }, default))
        using (var packets = link.Packets(_ => { }, default))
        {
            var sizes = new List<int>();
            while (packets.Next() is { } p) sizes.Add(p.Count);
            check("RTSP: кадры AAC собраны, разрезанный склеен", sizes.SequenceEqual(new[] { 3, 2, 5 }) && packets.Format is { Codec: "AAC", Rate: 44100 }, string.Join(",", sizes));
        }
        rtsp.Stop();
        check("HLS: из качеств берётся лучшее без видео", HlsVariant("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=1x1\nv\n#EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=9,BANDWIDTH=64000\na\n#EXT-X-STREAM-INF:BANDWIDTH=128000\nb\n") == "http://h.test/dir/b", "");

        // запас: обрыв связи, тишина вместо ожидания, продолжение
        int opened = 0;
        using (var radio = new LiveRadio("http://x.test", 8000, (_, _) => new Fake(Interlocked.Increment(ref opened) == 1 ? 32_000 : 4_000_000)))
        {
            var part = new float[800 * 2];
            bool always = true, silentFirst = false;
            double loud = 0;
            for (int i = 0; i < 100; i++)
            {
                int n = radio.Read(part, 0, 800);
                always &= n > 0;
                if (i == 0) silentFirst = part.All(v => v == 0);
                if (part.Take(n * 2).Any(v => v != 0)) loud += n / 8000.0;
                Thread.Sleep(12);
            }
            check("эфир: звуковой поток не ждёт сеть, после обрыва подключается сам", always && silentFirst && opened >= 2 && loud > 4, $"соединений {opened}, звука {loud:F1} с");
        }
        int tries = 0;
        using (var dead = new LiveRadio("http://x.test", 8000, (_, _) => { tries++; throw new IOException("нет"); }))
        {
            bool quiet = tries == 0 && dead.State == LiveState.Idle;
            var part = new float[200];
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (dead.Read(part, 0, 100) > 0 && clock.ElapsedMilliseconds < 5000) Thread.Sleep(20);
            check("эфир: без прослушивания не подключается, мёртвая станция — честная ошибка", quiet && tries == 3 && dead.State == LiveState.Failed, $"попыток {tries}");
        }

        // ускоренный ход и возврат
        var wind = new FastWind();
        long source = 0;
        int Ramp(float[] b, int frames) { for (int i = 0; i < frames; i++) b[i * 2] = b[i * 2 + 1] = source++; return frames; }
        var block = new float[1000 * 2];
        wind.Read(block, 1000, 48_000, Ramp);
        bool straight = block[0] == 0 && block[1998] == 999;
        wind.On = true;
        for (int i = 0; i < 48; i++) wind.Read(block, 1000, 48_000, Ramp);
        long fast = source;
        float last = block[1998];
        wind.On = false;
        bool order = true;
        for (int i = 0; i < 96; i++) { int n = wind.Read(block, 1000, 48_000, Ramp); for (int k = 0; k < n; k++) { order &= block[k * 2] > last; last = block[k * 2]; } }
        check("ускорение: быстрее в 2–3 раза, назад без дыр и повторов", straight && fast is > 100_000 and < 140_000 && order && wind.Speed == 1 && block[1998] - block[0] == 999, $"{fast} кадров за секунду");

        // винты и развал
        bool all = true;
        foreach (var kind in Enum.GetValues<CassetteKind>())
        {
            var screws = new Screws();
            var places = Screws.Places(kind).Reverse().ToArray();
            for (int i = 0; i < places.Length; i++) all &= screws.Tap(kind, places[i].X + 20, places[i].Y - 20, i * 1000) == (i == places.Length - 1);
            all &= screws.Tap(kind, 360, 900, 0) is null;
            foreach (bool side in new[] { false, true })
                for (double t = 0; t <= Wreck.Length; t += 0.02)
                {
                    var (r1, r2) = OpenReels.Packs(kind, 0.3);
                    var (a, b) = Wreck.Reels(t, side, r1, r2);
                    all &= a.X + r1 < 722 && b.X + r2 < 722 && a.Y + r1 < 1262 && b.Y + r2 < 1262;
                }
        }
        check("винты: любой порядок, катушки не вылетают за дно", all, "");
        var wear = new TrackWear();
        wear.Begin("песня", 200);
        wear.SetApart(true);
        var chew = new TapeChew { Allowed = false };
        chew.Configure(48_000);
        wear.Approach(chew, 0, 1);
        float l = 1, r = 1;
        for (int i = 0; i < 48_000; i++) { l = r = 1; chew.Process(ref l, ref r); }
        bool mute = l == 0 && wear.Apart && wear.IsApart("песня");
        wear.SetApart(false);
        wear.Approach(chew, 1, 2);
        for (int i = 0; i < 48_000; i++) { l = r = 1; chew.Process(ref l, ref r); }
        check("разобранная молчит даже в Direct, собранная играет", mute && Math.Abs(l - 1) < 1e-3 && !wear.Apart, $"{l:F3}");
        var live = new TapeChew { Unbreakable = true };
        live.Configure(8000);
        live.Hold(1);
        for (int i = 0; i < 80_000; i++) { l = r = 0.5f; live.Process(ref l, ref r); }
        check("эфир: плёнку не порвать, сколько ни держи", !live.Cut && live.Speed < 1.01, "");

        // настоящие файлы от ffmpeg, если их подготовили
        if (Environment.GetEnvironmentVariable("HODITMAN_STREAMS") is not { } folder) return;
        foreach (string file in Directory.GetFiles(folder).Where(f => !f.EndsWith(".txt")).OrderBy(f => f))
        {
            string name = "";
            using var data = File.OpenRead(file);
            using var packets = PacketSource.Detect(data, s => name = s);
            int n = Count(packets), want = int.Parse(File.ReadAllText(file + ".txt"));
            check("файл ffmpeg: " + Path.GetFileName(file), Math.Abs(n - want) <= 2, $"{n} из {want}, {packets.Format?.Codec} {packets.Format?.Rate}, «{name}»");
        }
    }

    private static string? HlsVariant(string text) => HlsProbe.Best(text, new Uri("http://h.test/dir/list.m3u8"));

    private sealed class Fake : ILiveSound
    {
        private int _left;
        public Fake(int frames) => _left = frames;
        public int Rate => 8000;
        public bool Finite => false;
        public int Read(float[] buffer, int frames)
        {
            int n = Math.Min(frames, _left);
            _left -= n;
            Array.Fill(buffer, 0.5f, 0, n * 2);
            return n;
        }
        public void Dispose() { }
    }
}
