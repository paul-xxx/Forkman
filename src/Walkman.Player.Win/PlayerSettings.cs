namespace Walkman.Player.Win;

/// <summary>Настройки плеера (хранятся в session.json вместе с сессией).</summary>
public sealed class PlayerSettings
{
    /// <summary>Открывать последний трек на том месте, где остановились.</summary>
    public bool ResumePosition { get; set; } = true;

    /// <summary>Сразу играть при запуске (иначе — пауза на сохранённом месте).</summary>
    public bool AutoPlay { get; set; }

    /// <summary>Открывать окно там же и того же размера, что при закрытии.</summary>
    public bool RememberWindow { get; set; } = true;

    /// <summary>Показывать текущий трек в профиле Discord (Rich Presence).</summary>
    public bool DiscordPresence { get; set; } = true;

    /// <summary>Application ID приложения в Discord Developer Portal (там же картинки walkman/play/pause).</summary>
    public string DiscordAppId { get; set; } = "";

    /// <summary>Искать обложку для Discord в iTunes/Deezer (туда уходят исполнитель и альбом).</summary>
    public bool DiscordCovers { get; set; } = true;

    /// <summary>Вывод звука: обычный (как у всех программ) или прямой на карту (WASAPI эксклюзив).</summary>
    public OutputMode OutputMode { get; set; } = OutputMode.Shared;

    /// <summary>Устройство вывода (ID из Windows; пусто — системное по умолчанию).</summary>
    public string OutputDevice { get; set; } = "";

    /// <summary>Язык интерфейса (код из <see cref="Loc.Languages"/>; пусто — как в системе).</summary>
    public string Language { get; set; } = "";
}
