using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Media;
using Android.Media.Session;
using Android.OS;
using Hoditman.Droid.Ui;

namespace Hoditman.Droid.Core;

/// <summary>
/// Управление вне приложения: MediaSession (шторка, экран блокировки, кнопки гарнитуры,
/// Bluetooth-пульты) и медиа-уведомление с ◀◀ / ▶ / ▶▶ и полосой перемотки.
/// Плюс аудиофокус (звонок / видео — пауза) и отключение наушников (пауза, как у Hoditman).
/// </summary>
public static class MediaControl
{
    public const string ChannelId = "playback";
    public const int NotificationId = 1;
    public const string ActionToggle = "org.hoditman.player.TOGGLE";
    public const string ActionNext = "org.hoditman.player.NEXT";
    public const string ActionPrev = "org.hoditman.player.PREV";
    public const string ActionClose = "org.hoditman.player.CLOSE";

    private static readonly PlayerHub Hub = PlayerHub.Instance;
    private static Context _ctx = null!;
    private static MediaSession? _session;
    private static Handler _main = null!;
    private static bool _updatePosted;
    private static AudioManager? _audio;
    private static AudioFocusRequestClass? _focusRequest;
    private static bool _hasFocus;
    private static bool _resumeOnFocusGain;
    private static NoisyReceiver? _noisy;
    private static string? _artPath;
    private static Bitmap? _art;

    public static MediaSession? Session => _session;

    public static void Init(Context context)
    {
        if (_session is not null) return;
        _ctx = context.ApplicationContext ?? context;
        _main = new Handler(Looper.MainLooper!);
        _audio = (AudioManager?)_ctx.GetSystemService(Context.AudioService);

        var channel = new NotificationChannel(ChannelId, Tr.S(Resource.String.notif_channel), NotificationImportance.Low)
        {
            Description = Tr.S(Resource.String.notif_channel_desc)
        };
        channel.SetShowBadge(false);
        ((NotificationManager?)_ctx.GetSystemService(Context.NotificationService))?.CreateNotificationChannel(channel);

        _session = new MediaSession(_ctx, "HODITMAN");
        _session.SetCallback(new Callback());
        _session.SetSessionActivity(OpenAppIntent());
        _session.Active = true;

        Hub.TrackChanged += (_, _) => Schedule();
        Hub.StateChanged += (_, _) => Schedule();
        Hub.Seeked += (_, _) => Schedule();
        Schedule();
    }

    /// <summary>Язык сменился: имя канала уведомлений и подписи кнопок — на новом языке.</summary>
    public static void Relocalize()
    {
        if (_session is null) return;
        var channel = new NotificationChannel(ChannelId, Tr.S(Resource.String.notif_channel), NotificationImportance.Low)
        {
            Description = Tr.S(Resource.String.notif_channel_desc)
        };
        channel.SetShowBadge(false);
        ((NotificationManager?)_ctx.GetSystemService(Context.NotificationService))?.CreateNotificationChannel(channel);
        Schedule();
    }

    // ── обновление сессии и уведомления (в главном потоке, не чаще раза за кадр) ──
    private static void Schedule()
    {
        if (_updatePosted) return;
        _updatePosted = true;
        _main.Post(() =>
        {
            _updatePosted = false;
            try { Update(); }
            catch (Exception ex) { Files.Log("media control: " + ex); }
        });
    }

    private static void Update()
    {
        if (_session is null) return;
        var track = Hub.Current;
        bool playing = Hub.IsPlaying;

        if (playing) RequestFocus();
        UpdateNoisy(playing);
        StayAwake(playing);
        KeepWifi(playing && Hub.Engine.Radio is not null);

        long actions = PlaybackState.ActionPlay | PlaybackState.ActionPause | PlaybackState.ActionPlayPause
                     | PlaybackState.ActionSkipToNext | PlaybackState.ActionSkipToPrevious
                     | (Hub.Engine.Radio is null ? PlaybackState.ActionSeekTo : 0) | PlaybackState.ActionStop;
        var state = new PlaybackState.Builder()
            .SetActions(actions)!
            .SetState(track is null ? PlaybackStateCode.None : playing ? PlaybackStateCode.Playing : PlaybackStateCode.Paused,
                      (long)(Hub.Position * 1000), playing ? 1f : 0f, SystemClock.ElapsedRealtime())!
            .Build();
        _session.SetPlaybackState(state);

        if (track is null)
        {
            PlaybackService.Instance?.Hide();
            return;
        }

        string title = Hub.TagTitle.Length > 0 ? Hub.TagTitle : track.FileTitle;
        string artist = Hub.TagArtist.Length > 0 ? Hub.TagArtist : track.Artist;
        string album = Hub.TagAlbum.Length > 0 ? Hub.TagAlbum : track.Album;
        string? artPath = Hub.CoverPath ?? track.Cover;
        if (artPath != _artPath)
        {
            _artPath = artPath;
            _art = Images.Load(artPath, 512);
        }
        var meta = new MediaMetadata.Builder()
            .PutString(MediaMetadata.MetadataKeyTitle, title)!
            .PutString(MediaMetadata.MetadataKeyArtist, artist)!
            .PutString(MediaMetadata.MetadataKeyAlbum, album)!
            .PutLong(MediaMetadata.MetadataKeyDuration, Hub.Engine.Radio is null ? (long)(Hub.Duration * 1000) : -1)!;
        if (_art is not null) meta.PutBitmap(MediaMetadata.MetadataKeyAlbumArt, _art);
        _session.SetMetadata(meta.Build());

        var notification = BuildNotification(title, artist, playing);
        if (playing)
        {
            if (PlaybackService.Instance is { } service) service.Show(notification, foreground: true);
            else
            {
                PlaybackService.Pending = notification;
                try { _ctx.StartForegroundService(new Intent(_ctx, typeof(PlaybackService))); }
                catch (Exception ex) { Files.Log("start service: " + ex.Message); }
            }
        }
        else
        {
            PlaybackService.Instance?.Show(notification, foreground: false);
        }
    }

    private static Notification BuildNotification(string title, string artist, bool playing)
    {
        var builder = new Notification.Builder(_ctx, ChannelId)
            .SetSmallIcon(Android.Resource.Drawable.IcMediaPlay)!
            .SetContentTitle(title)!
            .SetContentText(artist)!
            .SetContentIntent(OpenAppIntent())!
            .SetDeleteIntent(ServiceIntent(ActionClose))!
            .SetVisibility(NotificationVisibility.Public)!
            .SetOnlyAlertOnce(true)!
            .SetShowWhen(false)!
            .SetOngoing(playing)!
            .SetCategory(Notification.CategoryTransport)!;
        if (_art is not null) builder.SetLargeIcon(_art);

        builder.AddAction(new Notification.Action.Builder(
            Android.Graphics.Drawables.Icon.CreateWithResource(_ctx, Android.Resource.Drawable.IcMediaPrevious),
            Tr.S(Resource.String.notif_prev), ServiceIntent(ActionPrev)).Build());
        builder.AddAction(new Notification.Action.Builder(
            Android.Graphics.Drawables.Icon.CreateWithResource(_ctx, playing ? Android.Resource.Drawable.IcMediaPause
                                                                            : Android.Resource.Drawable.IcMediaPlay),
            playing ? Tr.S(Resource.String.notif_pause) : Tr.S(Resource.String.notif_play), ServiceIntent(ActionToggle)).Build());
        builder.AddAction(new Notification.Action.Builder(
            Android.Graphics.Drawables.Icon.CreateWithResource(_ctx, Android.Resource.Drawable.IcMediaNext),
            Tr.S(Resource.String.notif_next), ServiceIntent(ActionNext)).Build());

        var style = new Notification.MediaStyle();
        style.SetMediaSession(_session!.SessionToken);
        style.SetShowActionsInCompactView(0, 1, 2);
        builder.SetStyle(style);
        return builder.Build()!;
    }

    private static PendingIntent OpenAppIntent()
    {
        var intent = new Intent(_ctx, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ReorderToFront);
        return PendingIntent.GetActivity(_ctx, 0, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }

    private static PendingIntent ServiceIntent(string action)
    {
        var intent = new Intent(_ctx, typeof(PlaybackService)).SetAction(action);
        return PendingIntent.GetService(_ctx, action.GetHashCode() & 0xFFFF, intent,
                                        PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }

    /// <summary>Кнопки уведомления (приходят в сервис).</summary>
    public static void HandleAction(string? action)
    {
        switch (action)
        {
            case ActionToggle: Hub.TogglePlay(); break;
            case ActionNext: Hub.Next(); break;
            case ActionPrev: Hub.Previous(); break;
            case ActionClose:
                if (!Hub.IsPlaying) PlaybackService.Instance?.Hide();
                break;
        }
    }

    // ── аудиофокус: звонок, голосовое сообщение, видео ─────────────────────────
    private static void RequestFocus()
    {
#if TESTBUILD
        if (TestHooks.Silent) return;
#endif
        if (_hasFocus || _audio is null) return;
        _focusRequest ??= new AudioFocusRequestClass.Builder(AudioFocus.Gain)
            .SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Media)!
                .SetContentType(AudioContentType.Music)!
                .Build()!)!
            .SetOnAudioFocusChangeListener(new FocusListener(), _main)!
            .Build();
        _hasFocus = _audio.RequestAudioFocus(_focusRequest!) == AudioFocusRequest.Granted;
    }

    private sealed class FocusListener : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
    {
        public void OnAudioFocusChange(AudioFocus focusChange)
        {
            switch (focusChange)
            {
                case AudioFocus.Loss:
                    _hasFocus = false;
                    _resumeOnFocusGain = false;
                    Hub.Pause();
                    break;
                case AudioFocus.LossTransient:
                case AudioFocus.LossTransientCanDuck:
                    // короткая потеря (звонок, навигатор): пауза и продолжение после
                    _resumeOnFocusGain = Hub.IsPlaying;
                    Hub.Pause();
                    break;
                case AudioFocus.Gain:
                    _hasFocus = true;
                    if (_resumeOnFocusGain) Hub.Play();
                    _resumeOnFocusGain = false;
                    break;
            }
        }
    }

    // ── пока играет, процессор не засыпает ─────────────────────────────────────
    private static PowerManager.WakeLock? _awake;

    /// <summary>Без этого при погасшем экране система усыпляла процессор между блоками, и звук заикался.</summary>
    private static void StayAwake(bool on)
    {
        if (_awake is null)
        {
            if (!on) return;
            _awake = ((PowerManager?)_ctx.GetSystemService(Context.PowerService))?.NewWakeLock(WakeLockFlags.Partial, "hoditman:playback");
            _awake?.SetReferenceCounted(false);
        }
        if (_awake is null || _awake.IsHeld == on) return;
        if (on) _awake.Acquire();
        else _awake.Release();
    }

    private static Android.Net.Wifi.WifiManager.WifiLock? _wifi;

    /// <summary>Поток: при погасшем экране Wi-Fi не переходит в экономный режим.</summary>
    private static void KeepWifi(bool on)
    {
        if (_wifi is null)
        {
            if (!on) return;
            _wifi = ((Android.Net.Wifi.WifiManager?)_ctx.GetSystemService(Context.WifiService))?.CreateWifiLock(Android.Net.WifiMode.FullHighPerf, "hoditman:stream");
            _wifi?.SetReferenceCounted(false);
        }
        if (_wifi is null || _wifi.IsHeld == on) return;
        if (on) _wifi.Acquire();
        else _wifi.Release();
    }

    // ── наушники отключили — пауза ─────────────────────────────────────────────
    private static void UpdateNoisy(bool playing)
    {
        if (playing && _noisy is null)
        {
            _noisy = new NoisyReceiver();
            var filter = new IntentFilter(AudioManager.ActionAudioBecomingNoisy);
            if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
                _ctx.RegisterReceiver(_noisy, filter, ReceiverFlags.NotExported);
            else
                _ctx.RegisterReceiver(_noisy, filter);
        }
        else if (!playing && _noisy is not null)
        {
            try { _ctx.UnregisterReceiver(_noisy); } catch (Exception) { }
            _noisy = null;
        }
    }

    private sealed class NoisyReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action == AudioManager.ActionAudioBecomingNoisy) Hub.Pause();
        }
    }

    // ── команды сессии: шторка, экран блокировки, гарнитура, часы ──────────────
    private sealed class Callback : MediaSession.Callback
    {
        public override void OnPlay() => Hub.Play();
        public override void OnPause() => Hub.Pause();
        public override void OnSkipToNext() => Hub.Next();
        public override void OnSkipToPrevious() => Hub.Previous();
        public override void OnSeekTo(long pos) => Hub.Seek(pos / 1000.0);
        public override void OnStop() => Hub.Pause();
    }
}

/// <summary>
/// Фоновый сервис воспроизведения: пока музыка играет, держит процесс живым (foreground,
/// тип mediaPlayback) и показывает медиа-уведомление. На паузе уведомление остаётся, но его можно смахнуть.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public sealed class PlaybackService : Service
{
    public static PlaybackService? Instance { get; private set; }
    /// <summary>Уведомление, готовое к показу сразу при старте (startForeground обязан прийти за 5 с).</summary>
    public static Notification? Pending { get; set; }

    private bool _foreground;

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        Instance = this;
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        // сначала foreground — иначе система убьёт сервис, запущенный через startForegroundService
        if (Pending is { } pending)
        {
            Show(pending, foreground: true);
            Pending = null;
        }
        if (intent?.Action is { } action) MediaControl.HandleAction(action);
        return StartCommandResult.NotSticky;
    }

    public void Show(Notification notification, bool foreground)
    {
        if (foreground)
        {
            StartForeground(MediaControl.NotificationId, notification, ForegroundService.TypeMediaPlayback);
            _foreground = true;
        }
        else
        {
            if (_foreground)
            {
                StopForeground(StopForegroundFlags.Detach);
                _foreground = false;
            }
            ((NotificationManager?)GetSystemService(NotificationService))?.Notify(MediaControl.NotificationId, notification);
        }
    }

    public void Hide()
    {
        StopForeground(StopForegroundFlags.Remove);
        _foreground = false;
        ((NotificationManager?)GetSystemService(NotificationService))?.Cancel(MediaControl.NotificationId);
        StopSelf();
    }

    public override void OnTaskRemoved(Intent? rootIntent)
    {
        // приложение смахнули из недавних: если музыка на паузе — уходим полностью
        if (!PlayerHub.Instance.IsPlaying) Hide();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        Instance = null;
        PlayerHub.Instance.SaveSession();
        base.OnDestroy();
    }
}
