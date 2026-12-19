using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace Walkman.Player.Win;

/// <summary>
/// Discord Rich Presence через локальный канал Discord (\\.\pipe\discord-ipc-N), без сторонних
/// библиотек: рукопожатие (op 0) и команда SET_ACTIVITY (op 1). Статус «Слушает»: название
/// трека, исполнитель, альбом, полоса времени; картинки — ключи ассетов приложения Discord
/// (загружаются в Developer Portal: <see cref="LargeImageKey"/>, play, pause).
/// Работает в фоновом потоке: Discord не запущен — тихо переподключается раз в 15 с;
/// обновления не чаще раза в 2 с (лимит Discord — 5 за 20 с), промежуточные склеиваются.
/// </summary>
public sealed class DiscordPresence : IDisposable
{
    public const string LargeImageKey = "walkman";

    /// <summary>Приложение «WALKMAN» в Discord Developer Portal (используется, если в настройках поле пустое).</summary>
    public const string DefaultAppId = "1569775309522473101";

    public static string EffectiveAppId(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? DefaultAppId : configured.Trim();

    /// <summary>Что сейчас играет (null — ничего не показывать).</summary>
    public sealed record NowPlaying(string Title, string Artist, string Album, string Format,
                                    bool Playing, double Position, double Duration,
                                    string? CoverUrl = null);

    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly string _pipePrefix;
    private volatile bool _stop;

    private string _appId = "";
    private bool _enabled;
    private NowPlaying? _want;
    private int _version, _sentVersion = -1;

    /// <summary>Состояние для настроек: «подключено», «Discord не запущен» и т. п.</summary>
    public string Status { get; private set; } = Loc.T("discord_off");
    public event Action<string>? StatusChanged;

    /// <param name="pipePrefix">Имя канала без номера; автотест подставляет свой.</param>
    public DiscordPresence(string pipePrefix = "discord-ipc-")
    {
        _pipePrefix = pipePrefix;
        _thread = new Thread(Run) { IsBackground = true, Name = "Discord RPC" };
        _thread.Start();
    }

    public void Configure(bool enabled, string? appId)
    {
        lock (_gate)
        {
            appId = (appId ?? "").Trim();
            if (enabled == _enabled && appId == _appId) return;
            _enabled = enabled;
            _appId = appId;
            _version++;
        }
        _wake.Set();
    }

    /// <summary>
    /// Вызывается часто (таймер интерфейса): отправка только при смене трека, паузе/игре или
    /// перемотке (позиция разошлась с ожидаемой больше чем на 2 с).
    /// </summary>
    public void Update(NowPlaying? now)
    {
        lock (_gate)
        {
            if (!Changed(_want, now)) return;
            _want = now;
            _wantAt = Environment.TickCount64;
            _version++;
        }
        _wake.Set();
    }

    private long _wantAt;

    private bool Changed(NowPlaying? a, NowPlaying? b)
    {
        if (a is null || b is null) return !(a is null && b is null);
        if (a.Title != b.Title || a.Artist != b.Artist || a.Album != b.Album || a.Playing != b.Playing || a.CoverUrl != b.CoverUrl ||
            Math.Abs(a.Duration - b.Duration) > 0.5) return true;
        if (!b.Playing) return Math.Abs(a.Position - b.Position) > 2;
        double expected = a.Position + (Environment.TickCount64 - _wantAt) / 1000.0;
        return Math.Abs(expected - b.Position) > 2;
    }

    private void SetStatus(string s)
    {
        if (Status == s) return;
        Status = s;
        StatusChanged?.Invoke(s);
    }

    // ─── фоновый поток ────────────────────────────────────────────────────
    private NamedPipeClientStream? _pipe;
    private string _connectedId = "";
    private long _lastSend = -10_000, _nextConnect;

    private void Run()
    {
        while (!_stop)
        {
            int wait = Timeout.Infinite;
            try { wait = Step(); }
            catch (Exception) { Drop(); wait = 15_000; SetStatus(Loc.T("discord_not_running")); }
            _wake.WaitOne(wait);
        }
        try { if (_pipe is { IsConnected: true }) Send(null); } catch (Exception) { }
        Drop();
    }

    /// <returns>Через сколько мс проснуться снова (или бесконечно).</returns>
    private int Step()
    {
        bool enabled; string id; NowPlaying? want; int version;
        lock (_gate) { enabled = _enabled; id = _appId; want = _want; version = _version; }

        if (!enabled || id.Length == 0)
        {
            if (_pipe is { IsConnected: true }) { try { Send(null); } catch (Exception) { } }
            Drop();
            SetStatus(Loc.T(!enabled ? "discord_off" : "discord_need_id"));
            _sentVersion = -1;
            return Timeout.Infinite;
        }

        if (_pipe is not { IsConnected: true } || _connectedId != id)
        {
            Drop();
            long now = Environment.TickCount64;
            if (now < _nextConnect) return (int)(_nextConnect - now);
            if (!Connect(id)) { _nextConnect = now + 15_000; SetStatus(Loc.T("discord_not_running")); return 15_000; }
            _sentVersion = -1;
        }

        if (version == _sentVersion) return Timeout.Infinite;
        long since = Environment.TickCount64 - _lastSend;
        if (since < 2000) return (int)(2000 - since);
        Send(want);
        _sentVersion = version;
        _lastSend = Environment.TickCount64;
        return Timeout.Infinite;
    }

    private bool Connect(string id)
    {
        for (int i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", _pipePrefix + i, PipeDirection.InOut, PipeOptions.None);
            try { pipe.Connect(150); }
            catch (Exception) { pipe.Dispose(); continue; }
            try
            {
                Write(pipe, 0, new JsonObject { ["v"] = 1, ["client_id"] = id });
                var (op, reply) = Read(pipe);
                if (op != 1 || reply?["evt"]?.GetValue<string>() != "READY")
                {
                    string msg = reply?["message"]?.GetValue<string>() ?? reply?["data"]?["message"]?.GetValue<string>() ?? "";
                    pipe.Dispose();
                    SetStatus(Loc.T("discord_refused") + (msg.Length > 0 ? ": " + msg : ""));
                    return false;
                }
                _pipe = pipe;
                _connectedId = id;
                string user = reply["data"]?["user"]?["username"]?.GetValue<string>() ?? "";
                SetStatus(Loc.T("discord_connected") + (user.Length > 0 ? " — " + user : ""));
                return true;
            }
            catch (Exception) { pipe.Dispose(); }
        }
        return false;
    }

    private void Send(NowPlaying? now)
    {
        if (_pipe is null) return;
        var args = new JsonObject { ["pid"] = Environment.ProcessId, ["activity"] = Activity(now) };
        Write(_pipe, 1, new JsonObject { ["cmd"] = "SET_ACTIVITY", ["args"] = args, ["nonce"] = Guid.NewGuid().ToString() });
        var (op, reply) = Read(_pipe);
        if (op == 2) throw new IOException(Loc.T("discord_closed"));
        if (reply?["evt"]?.GetValue<string>() == "ERROR")
            SetStatus(Loc.F("discord_error", reply["data"]?["message"]?.GetValue<string>() ?? "?"));
    }

    /// <summary>Тело активности (null — убрать статус).</summary>
    public static JsonNode? Activity(NowPlaying? now)
    {
        if (now is null) return null;
        var assets = new JsonObject
        {
            // обложка из сети (https), иначе логотип WALKMAN
            ["large_image"] = now.CoverUrl is { Length: > 0 } cover ? cover : LargeImageKey,
            ["large_text"] = Clip(now.Album.Length > 0 ? now.Album : "Walkman Player"),
            ["small_image"] = now.Playing ? "play" : "pause",
            ["small_text"] = Clip(!now.Playing ? Loc.T("discord_paused") : now.Format.Length > 0 ? now.Format : Loc.T("discord_playing"))
        };
        var activity = new JsonObject
        {
            ["type"] = 2,                                   // «Слушает»
            ["details"] = Clip(now.Title),
            ["state"] = Clip(now.Artist.Length > 0 ? now.Artist : Loc.T("unknown_artist")),
            ["assets"] = assets,
            ["instance"] = false
        };
        if (now.Playing && now.Duration > 0)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long start = nowMs - (long)(now.Position * 1000);
            activity["timestamps"] = new JsonObject { ["start"] = start, ["end"] = start + (long)(now.Duration * 1000) };
        }
        return activity;
    }

    /// <summary>Discord: строки 2…128 символов.</summary>
    private static string Clip(string s)
    {
        s = s.Trim();
        if (s.Length > 128) s = s[..127] + "…";
        return s.Length < 2 ? s.PadRight(2, ' ') : s;
    }

    // ─── кадр: [op u32 LE][len u32 LE][JSON UTF-8] ────────────────────────
    private static void Write(Stream s, int op, JsonNode body)
    {
        byte[] json = Encoding.UTF8.GetBytes(body.ToJsonString());
        var frame = new byte[8 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), json.Length);
        json.CopyTo(frame, 8);
        s.Write(frame);
        s.Flush();
    }

    private static (int Op, JsonNode? Body) Read(Stream s)
    {
        var head = new byte[8];
        s.ReadExactly(head);
        int op = BinaryPrimitives.ReadInt32LittleEndian(head);
        int len = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
        if (len < 0 || len > 1 << 20) throw new IOException(Loc.T("discord_bad_frame"));
        var body = new byte[len];
        s.ReadExactly(body);
        return (op, JsonNode.Parse(body));
    }

    private void Drop()
    {
        try { _pipe?.Dispose(); } catch (Exception) { }
        _pipe = null;
        _connectedId = "";
    }

    /// <summary>
    /// Автотест: поддельный «Discord» на своём канале; проверяет рукопожатие, SET_ACTIVITY,
    /// склейку частых обновлений, паузу, очистку статуса при выключении.
    /// </summary>
    public static string SelfTest()
    {
        var log = new StringBuilder();
        void Check(bool ok, string what) => log.AppendLine((ok ? "[ok] " : "[ОШИБКА] ") + what);
        string prefix = "walkman-discord-test-" + Environment.ProcessId + "-";
        var frames = new System.Collections.Concurrent.BlockingCollection<(int, JsonNode?)>();
        var server = new Thread(() =>
        {
            try
            {
                using var pipe = new NamedPipeServerStream(prefix + "0", PipeDirection.InOut, 1);
                pipe.WaitForConnection();
                while (true)
                {
                    var (op, body) = Read(pipe);
                    frames.Add((op, body));
                    var reply = op == 0
                        ? new JsonObject { ["cmd"] = "DISPATCH", ["evt"] = "READY",
                                           ["data"] = new JsonObject { ["user"] = new JsonObject { ["username"] = "tester" } } }
                        : new JsonObject { ["cmd"] = "SET_ACTIVITY", ["evt"] = null, ["nonce"] = body?["nonce"]?.GetValue<string>() };
                    Write(pipe, 1, reply);
                }
            }
            catch (Exception) { frames.CompleteAdding(); }
        }) { IsBackground = true };
        server.Start();

        (int Op, JsonNode? Body) Next()
        {
            return frames.TryTake(out var f, 8000) ? f : (-1, null);
        }

        using (var d = new DiscordPresence(prefix))
        {
            d.Configure(true, "123456789012345678");
            d.Update(new NowPlaying("Love Song", "Artist", "Album Alpha", "FLAC 96 кГц / 24 бит", true, 30, 200));
            var hello = Next();
            Check(hello.Op == 0 && hello.Body?["client_id"]?.GetValue<string>() == "123456789012345678" &&
                  hello.Body?["v"]?.GetValue<int>() == 1, "рукопожатие: op 0, v 1, client_id");
            var set = Next();
            var act = set.Body?["args"]?["activity"];
            Check(set.Op == 1 && set.Body?["cmd"]?.GetValue<string>() == "SET_ACTIVITY" &&
                  set.Body?["args"]?["pid"]?.GetValue<int>() == Environment.ProcessId, "SET_ACTIVITY с pid процесса");
            Check(act?["type"]?.GetValue<int>() == 2 && act?["details"]?.GetValue<string>() == "Love Song" &&
                  act?["state"]?.GetValue<string>() == "Artist", "«Слушает»: название и исполнитель");
            Check(act?["assets"]?["large_image"]?.GetValue<string>() == LargeImageKey &&
                  act?["assets"]?["large_text"]?.GetValue<string>() == "Album Alpha" &&
                  act?["assets"]?["small_image"]?.GetValue<string>() == "play", "картинки: walkman + play, подпись — альбом");
            long start = act?["timestamps"]?["start"]?.GetValue<long>() ?? 0, end = act?["timestamps"]?["end"]?.GetValue<long>() ?? 0;
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Check(Math.Abs(nowMs - 30_000 - start) < 3000 && end - start == 200_000, $"полоса времени: начало −30 с, длина 200 с ({end - start} мс)");
            Check(d.Status.StartsWith(Loc.T("discord_connected")), "состояние: " + d.Status);
            var withCover = Activity(new NowPlaying("T", "A", "Al", "", true, 0, 10, "https://img/cover.jpg"));
            Check(withCover?["assets"]?["large_image"]?.GetValue<string>() == "https://img/cover.jpg", "обложка по ссылке → large_image");

            // та же позиция по ходу игры — не отправляется; пачка смен — склеивается в одну
            d.Update(new NowPlaying("Love Song", "Artist", "Album Alpha", "FLAC", true, 30.1, 200));
            for (int i = 0; i < 5; i++) d.Update(new NowPlaying("Track " + i, "B", "", "", true, 0, 100));
            var merged = Next();
            Check(merged.Body?["args"]?["activity"]?["details"]?.GetValue<string>() == "Track 4", "5 быстрых смен → одно обновление с последним треком");
            Check(!frames.TryTake(out _, 2500), "лишних отправок нет");

            d.Update(new NowPlaying("Track 4", "B", "", "", false, 12, 100));
            var paused = Next().Body?["args"]?["activity"];
            Check(paused?["assets"]?["small_image"]?.GetValue<string>() == "pause" && paused?["timestamps"] is null,
                  "пауза: значок pause, без полосы времени");

            d.Configure(false, "123456789012345678");
            var clear = Next();
            Check(clear.Body?["cmd"]?.GetValue<string>() == "SET_ACTIVITY" && clear.Body?["args"]?["activity"] is null,
                  "выключили — статус в Discord очищен");
            for (int i = 0; i < 40 && d.Status != Loc.T("discord_off"); i++) Thread.Sleep(50);
            Check(d.Status == Loc.T("discord_off"), "состояние: " + d.Status);
        }
        return log.ToString();
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(1500);
    }
}
