namespace Hoditman.PC;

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

    /// <summary>Application ID приложения в Discord Developer Portal (там же картинки hoditman/play/pause).</summary>
    public string DiscordAppId { get; set; } = "";

    /// <summary>Искать обложку для Discord в iTunes/Deezer (туда уходят исполнитель и альбом).</summary>
    public bool DiscordCovers { get; set; } = true;

    /// <summary>Вывод звука: обычный (как у всех программ) или прямой на карту (WASAPI эксклюзив).</summary>
    public OutputMode OutputMode { get; set; } = OutputMode.Shared;

    /// <summary>Устройство вывода (ID из Windows; пусто — системное по умолчанию).</summary>
    public string OutputDevice { get; set; } = "";

    /// <summary>Что между треками: пауза, стык без пауз или сведение.</summary>
    public Hoditman.Core.Sound.JoinMode Join { get; set; } = Hoditman.Core.Sound.JoinMode.Gapless;

    /// <summary>Длина сведения, секунд.</summary>
    public int CrossfadeSeconds { get; set; } = 5;

    /// <summary>При сведении соседние треки одного альбома стыковать без пауз, а не сводить.</summary>
    public bool AlbumsGapless { get; set; } = true;

    /// <summary>Эксперимент: потряс обложку или кассету мышью — плёнку зажевало.</summary>
    public bool ShakeChews { get; set; }

    /// <summary>Эксперимент: катушку можно придержать мышью, плёнка от этого может порваться.</summary>
    public bool ReelTouch { get; set; }

    /// <summary>Пользователь разрешил потокам выходить в сеть.</summary>
    public bool Network { get; set; }

    /// <summary>Чьи кассеты показывать; какую из серии — решает качество файла.</summary>
    public Hoditman.Core.Cassette.CassetteMaker CassetteMaker { get; set; }

    /// <summary>Одна кассета для всех файлов: имя картинки; пусто — по качеству файла.</summary>
    public string PinnedCassette { get; set; } = "";

    /// <summary>Цвет акцента: ключ из <see cref="Hoditman.Core.Library.AccentTheme"/>.</summary>
    public string Accent { get; set; } = "gold";

    /// <summary>Язык интерфейса (код из <see cref="Loc.Languages"/>; пусто — как в системе).</summary>
    public string Language { get; set; } = "";
}
