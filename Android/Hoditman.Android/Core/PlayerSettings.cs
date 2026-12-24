using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hoditman.Core.Sound;

namespace Hoditman.Droid.Core;

/// <summary>
/// Настройки плеера — аналог <c>PlayerSettings</c> Windows-версии. Пункты, которых на телефоне
/// физически нет (WASAPI-эксклюзив, выбор устройства Windows, ассоциация файлов в реестре,
/// Discord Rich Presence через IPC), заменены тем, что делает то же самое на Android.
/// </summary>
public sealed class PlayerSettings
{
    /// <summary>Открывать последний трек на том месте, где остановились.</summary>
    public bool ResumePosition { get; set; } = true;

    /// <summary>Сразу играть при запуске (иначе — пауза на сохранённом месте).</summary>
    public bool AutoPlay { get; set; }

    /// <summary>Что между треками: пауза, стык без пауз или сведение.</summary>
    public JoinMode Join { get; set; } = JoinMode.Gapless;

    /// <summary>Длина сведения, секунд.</summary>
    public int CrossfadeSeconds { get; set; } = 5;

    /// <summary>При сведении соседние треки одного альбома стыковать без пауз, а не сводить.</summary>
    public bool AlbumsGapless { get; set; } = true;

    /// <summary>Эксперимент: тряхнул телефон — плёнку зажевало.</summary>
    public bool ShakeChews { get; set; }

    /// <summary>Эксперимент: катушку можно придержать пальцем, плёнка от этого может порваться.</summary>
    public bool ReelTouch { get; set; }

    /// <summary>Пользователь разрешил потокам выходить в сеть. До этого плеер ни к чему не подключается.</summary>
    public bool Network { get; set; }

    /// <summary>Чьи кассеты показывать; какую из серии — решает качество файла.</summary>
    public Hoditman.Core.Cassette.CassetteMaker CassetteMaker { get; set; }

    /// <summary>Одна кассета для всех файлов: имя картинки; пусто — по качеству файла.</summary>
    public string PinnedCassette { get; set; } = "";

    /// <summary>Цвет акцента: ключ из <see cref="Hoditman.Core.Library.AccentTheme"/>.</summary>
    public string Accent { get; set; } = "gold";

    /// <summary>Показывать уведомление с управлением (иначе плеер живёт без foreground-сервиса).</summary>
    public bool Notification { get; set; } = true;

    /// <summary>Показывать экран кассеты вместо обложки при открытии.</summary>
    public bool StartOnCassette { get; set; }

    /// <summary>Уважать системную громкость (выкл — только своя громкость плеера).</summary>
    public bool UseSystemVolume { get; set; } = true;

    /// <summary>Качество вывода: «как в файле» или сведение в 48 кГц (как микшер Windows).</summary>
    public bool ForceWindowsRate { get; set; }

    /// <summary>Читать теги в фоне при сканировании библиотеки.</summary>
    public bool ScanTags { get; set; } = true;

    /// <summary>Свои пресеты эквалайзера: у Custom 1 и Custom 2 — отдельные 10 полос, сохраняются между запусками.</summary>
    public int[] EqCustom1 { get; set; } = new int[10];
    public int[] EqCustom2 { get; set; } = new int[10];
}

public enum RepeatMode { Off, All, One }

/// <summary>Состояние между запусками: очередь, трек, позиция, громкость, настройки, звук.</summary>
public sealed class SessionState
{
    public List<string> LibraryFolders { get; set; } = new();     // деревья SAF и виртуальные корни
    public List<string> ExcludedFolders { get; set; } = new();
    /// <summary>Папки, скрытые из библиотеки (вместе со всем, что внутри). Файлы не трогаются.</summary>
    public List<string> HiddenFolders { get; set; } = new();
    public List<string> Queue { get; set; } = new();              // URI треков по порядку
    public string? Track { get; set; }
    public double Position { get; set; }
    public string Repeat { get; set; } = "Off";
    public bool Shuffle { get; set; }
    public List<string> Favorites { get; set; } = new();
    public List<Hoditman.Core.Streams.RadioStation> Streams { get; set; } = new();
    /// <summary>Свой порядок треков в альбомах: ключ альбома → адреса.</summary>
    public Dictionary<string, List<string>> AlbumOrders { get; set; } = new();
    public double Volume { get; set; } = 95;
    public bool Muted { get; set; }
    public bool CassetteScreen { get; set; }
    public PlayerSettings? Settings { get; set; }
    public SoundSettings? Sound { get; set; }
}

public static class SessionStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string LastError { get; private set; } = "";
    private static readonly object SaveLock = new();

    public static SessionState? Load()
    {
        try
        {
            if (!File.Exists(Files.SessionPath)) return null;
            string text = File.ReadAllText(Files.SessionPath);
            return JsonSerializer.Deserialize<SessionState>(Hoditman.Core.Sound.SoundSettings.Upgrade(text), Json);
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            Files.Log("session load: " + LastError);
            return null;
        }
    }

    public static bool Save(SessionState state)
    {
        try
        {
            string json = JsonSerializer.Serialize(state, Json);
            // сохранение зовут и UI, и фоновые потоки: без блокировки два вызова делят один .tmp,
            // первый его переносит, второй падает с FileNotFoundException
            lock (SaveLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Files.SessionPath)!);
                string tmp = Files.SessionPath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, Files.SessionPath, overwrite: true);
            }
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            Files.Log("session save: " + LastError);
            return false;
        }
    }
}
