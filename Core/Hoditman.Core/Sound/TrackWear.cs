using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Hoditman.Core.Sound;

/// <summary>
/// «Износ трека»: сколько раз каждый трек слушали. Прослушивание засчитывается, когда реально
/// сыграна половина трека (у длинных — 4 минуты); перемотка не в счёт. Считает только при
/// включённой функции. Счётчики лежат в файле рядом с настройками и никуда не отправляются.
/// </summary>
public sealed class TrackWear
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private Dictionary<string, int> _plays = new(StringComparer.Ordinal);
    private string? _file;
    private string _key = "";
    private double _need = double.MaxValue, _heard;
    private bool _counted;
    private Task _saving = Task.CompletedTask;

    public bool Enabled { get; set; }

    /// <summary>Ключ трека: исполнитель и название — так счёт переживает перенос файла.</summary>
    public static string KeyOf(string? artist, string? title, string fallback)
    {
        string a = (artist ?? "").Trim().ToLowerInvariant(), t = (title ?? "").Trim().ToLowerInvariant();
        return t.Length > 0 ? a + "|" + t : Path.GetFileNameWithoutExtension(fallback).Trim().ToLowerInvariant();
    }

    public void Load(string file)
    {
        lock (_gate)
        {
            _file = file;
            try
            {
                if (File.Exists(file)
                    && JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(file)) is { } saved)
                    _plays = new Dictionary<string, int>(saved, StringComparer.Ordinal);
            }
            catch (Exception) { }          // файл повреждён — начинаем счёт заново
        }
    }

    public string CurrentKey { get { lock (_gate) return _key; } }

    /// <summary>Сколько раз слушали текущий трек.</summary>
    public int Plays { get { lock (_gate) return _plays.TryGetValue(_key, out int n) ? n : 0; } }

    /// <summary>Открыт трек (в том числе тот же самый заново — на повторе).</summary>
    public void Begin(string key, double duration)
    {
        lock (_gate)
        {
            _key = key;
            _heard = 0;
            _counted = key.Length == 0 || duration <= 0;
            _need = Math.Min(duration * 0.5, 240);
        }
    }

    /// <summary>Сыграно ещё <paramref name="seconds"/>; true — прослушивание только что засчитано.</summary>
    public bool Advance(double seconds)
    {
        if (!Enabled) return false;
        lock (_gate)
        {
            if (_counted) return false;
            _heard += seconds;
            if (_heard < _need) return false;
            _counted = true;
            _plays[_key] = (_plays.TryGetValue(_key, out int n) ? n : 0) + 1;
            Save();
            return true;
        }
    }

    /// <summary>«Новая кассета»: счёт текущего трека — с нуля.</summary>
    public void Renew()
    {
        lock (_gate)
        {
            if (_plays.Remove(_key)) Save();
        }
    }

    /// <summary>Запись в фоне, по очереди: звуковой поток диск не ждёт.</summary>
    private void Save()
    {
        if (_file is not { } file) return;
        string text = JsonSerializer.Serialize(_plays, Json);
        _saving = _saving.ContinueWith(_ =>
        {
            try
            {
                File.WriteAllText(file + ".tmp", text);
                File.Move(file + ".tmp", file, overwrite: true);
            }
            catch (Exception) { }
        }, TaskScheduler.Default);
    }

    /// <summary>Дождаться записи (выход из плеера, тесты).</summary>
    public void Flush()
    {
        Task saving;
        lock (_gate) saving = _saving;
        try { saving.Wait(2000); } catch (Exception) { }
    }
}
