using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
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

    // ─── зажёванные места ──────────────────────────────────────────────────
    /// <summary>Дефект плёнки: секунда трека и сила. Kind: null — зажевало, «cut» — порвана, «splice» — склейка.</summary>
    public sealed record Scar(double At, float Power, string? Kind = null);

    public const string Torn = "cut", Spliced = "splice";

    private const int MaxScars = 60;
    private Dictionary<string, List<Scar>> _scars = new(StringComparer.Ordinal);
    private Scar[] _here = Array.Empty<Scar>();          // у текущего трека; звуковой поток читает без блокировки

    /// <summary>Эксперимент «Тряхнул — плёнку зажевало» включён: старые места жуют, новые запоминаются.</summary>
    public bool ScarsEnabled { get; set; }
    /// <summary>Сколько мест зажёвано у текущего трека.</summary>
    public int ScarCount => Count(null);
    /// <summary>Сколько склеек у текущего трека.</summary>
    public int SpliceCount => Count(Spliced);
    /// <summary>Где порвана плёнка текущего трека (null — цела).</summary>
    public double? TornAt
    {
        get
        {
            foreach (var scar in Volatile.Read(ref _here)) if (scar.Kind == Torn) return scar.At;
            return null;
        }
    }

    private int Count(string? kind)
    {
        int n = 0;
        foreach (var scar in Volatile.Read(ref _here)) if (scar.Kind == kind) n++;
        return n;
    }

    /// <summary>Плёнка порвана, и это место уже позади: звука нет.</summary>
    public bool SilentAt(double seconds) => ScarsEnabled && TornAt is { } at && seconds >= at;

    /// <summary>Перед куском звука [from, to) секунд: зажёванное место цепляет снова, склейка проходит ямкой,
    /// за обрывом плёнки нет.</summary>
    public void Approach(TapeChew chew, double from, double to)
    {
        chew.Cut = SilentAt(to);
        chew.Apart = Apart;
        if (!ScarsEnabled) return;
        foreach (var scar in Volatile.Read(ref _here))
            if (scar.At >= from && scar.At < to)
            {
                if (scar.Kind == Spliced) chew.Splice();
                else if (scar.Kind is null) chew.Replay(scar.Power);
            }
    }

    /// <summary>После куска: если плёнку только что зажевало от встряски, место останется дефектом.</summary>
    public void Remember(TapeChew chew, double at)
    {
        if (chew.TakeSnapped() && ScarsEnabled) Tear(at);
        float power = chew.TakeBegun();
        if (power <= 0 || !ScarsEnabled) return;
        lock (_gate)
        {
            if (_key.Length == 0) return;
            if (!_scars.TryGetValue(_key, out var list)) _scars[_key] = list = new List<Scar>();
            int near = list.FindIndex(s => s.Kind is null && Math.Abs(s.At - at) < 1.5);
            // второй раз на том же месте — складка глубже; новое место — чуть мягче самого рывка
            if (near >= 0) list[near] = list[near] with { Power = Math.Min(1f, list[near].Power + 0.15f) };
            else if (list.Count < MaxScars) list.Add(new Scar(Math.Round(at, 2), (float)Math.Round(0.8 * power, 2)));
            Volatile.Write(ref _here, list.ToArray());
            SaveScars();
        }
    }

    /// <summary>Плёнка порвалась здесь. Обрыв у плёнки один: дальше него она не идёт.</summary>
    public void Tear(double at)
    {
        lock (_gate)
        {
            if (_key.Length == 0) return;
            if (!_scars.TryGetValue(_key, out var list)) _scars[_key] = list = new List<Scar>();
            list.RemoveAll(s => s.Kind == Torn);
            list.Add(new Scar(Math.Round(Math.Max(0, at), 2), 1, Torn));
            HistoryOf(_key).Tears++;
            Volatile.Write(ref _here, list.ToArray());
            SaveScars();
            SaveHistory();
        }
    }

    private const string Unscrewed = "apart";

    /// <summary>Кассета этого трека разобрана: пока не соберут, он не играет.</summary>
    public bool IsApart(string key) { lock (_gate) return key.Length > 0 && _scars.TryGetValue(key, out var list) && list.Exists(s => s.Kind == Unscrewed); }
    public bool Apart
    {
        get
        {
            foreach (var scar in Volatile.Read(ref _here)) if (scar.Kind == Unscrewed) return true;
            return false;
        }
    }

    public void SetApart(bool apart)
    {
        lock (_gate)
        {
            if (_key.Length == 0) return;
            if (!_scars.TryGetValue(_key, out var list)) _scars[_key] = list = new List<Scar>();
            list.RemoveAll(s => s.Kind == Unscrewed);
            if (apart) list.Add(new Scar(0, 1, Unscrewed));
            if (list.Count == 0) _scars.Remove(_key);
            Volatile.Write(ref _here, list.ToArray());
            SaveScars();
        }
    }

    /// <summary>«Склеить плёнку»: обрыв становится склейкой, звук снова идёт, на этом месте ямка.</summary>
    public bool Splice()
    {
        lock (_gate)
        {
            if (!_scars.TryGetValue(_key, out var list)) return false;
            int i = list.FindIndex(s => s.Kind == Torn);
            if (i < 0) return false;
            list[i] = list[i] with { Kind = Spliced, Power = 0.6f };
            Volatile.Write(ref _here, list.ToArray());
            SaveScars();
            return true;
        }
    }

    // ─── архив кассет ──────────────────────────────────────────────────────
    /// <summary>Снятая кассета трека: когда поставили и сняли, сколько слушали, сколько рвалась, её дефекты.</summary>
    public sealed record Tape(DateTime Since, DateTime Retired, int Plays, int Tears, List<Scar> Scars);

    /// <summary>История трека: обрывы текущей кассеты, сколько раз меняли, снятые кассеты (новые первыми).</summary>
    public sealed class History
    {
        public DateTime Since { get; set; } = DateTime.Now;
        public int Tears { get; set; }
        public int Changes { get; set; }
        public List<Tape> Old { get; set; } = new();
    }

    /// <summary>Строка архива: трек и всё про его плёнку.</summary>
    public sealed record Entry(string Key, int Plays, int Tears, int AllTears, int Changes, int Scars, int Splices, bool Torn, DateTime Since, IReadOnlyList<Tape> Old);

    private Dictionary<string, History> _history = new(StringComparer.Ordinal);
    private string? HistoryFile => _file is null ? null : Path.Combine(Path.GetDirectoryName(_file) ?? "", "tapes.json");

    private History HistoryOf(string key)
    {
        if (!_history.TryGetValue(key, out var h)) _history[key] = h = new History();
        return h;
    }

    /// <summary>Треки, у которых есть история плёнки: сначала те, что слушали больше.</summary>
    public List<Entry> Archive()
    {
        lock (_gate)
        {
            var keys = new HashSet<string>(_plays.Keys, StringComparer.Ordinal);
            keys.UnionWith(_scars.Where(s => s.Value.Count > 0).Select(s => s.Key));
            keys.UnionWith(_history.Where(h => h.Value.Old.Count > 0 || h.Value.Tears > 0 || h.Value.Changes > 0).Select(h => h.Key));
            return keys.Select(EntryOf).OrderByDescending(e => e.Plays + e.Old.Sum(o => o.Plays)).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
        }
    }

    private Entry EntryOf(string key)
    {
        int plays = _plays.TryGetValue(key, out int n) ? n : 0;
        var scars = _scars.TryGetValue(key, out var list) ? list : new List<Scar>();
        var h = _history.TryGetValue(key, out var found) ? found : new History();
        return new Entry(key, plays, h.Tears, h.Tears + h.Old.Sum(o => o.Tears), h.Changes, scars.Count(s => s.Kind is null),
            scars.Count(s => s.Kind == Spliced), scars.Any(s => s.Kind == Torn), h.Since, h.Old.ToList());
    }

    /// <summary>Кассета пустая: её не слушали и на ней нет следов.</summary>
    private bool Blank(string key)
        => !(_plays.TryGetValue(key, out int n) && n > 0) && !(_scars.TryGetValue(key, out var s) && s.Count > 0)
           && !(_history.TryGetValue(key, out var h) && h.Tears > 0);

    /// <summary>Снять текущую кассету трека в архив (пустую — просто выбросить).</summary>
    private void Retire(string key)
    {
        var h = HistoryOf(key);
        if (!Blank(key))
            h.Old.Insert(0, new Tape(h.Since, DateTime.Now, _plays.TryGetValue(key, out int n) ? n : 0, h.Tears,
                _scars.TryGetValue(key, out var s) ? s.ToList() : new List<Scar>()));
        _plays.Remove(key);
        _scars.Remove(key);
        h.Tears = 0;
        h.Since = DateTime.Now;
    }

    /// <summary>Вернуть в трек старую кассету: текущая уходит в архив, со старой возвращаются её счёт и дефекты.</summary>
    public bool Restore(string key, int index)
    {
        lock (_gate)
        {
            if (!_history.TryGetValue(key, out var h) || index < 0 || index >= h.Old.Count) return false;
            var tape = h.Old[index];
            h.Old.RemoveAt(index);
            Retire(key);
            if (tape.Plays > 0) _plays[key] = tape.Plays;
            if (tape.Scars.Count > 0) _scars[key] = tape.Scars.ToList();
            h.Tears = tape.Tears;
            h.Since = tape.Since;
            Changed(key);
            return true;
        }
    }

    /// <summary>Удалить трек из архива: ни счёта, ни дефектов, ни старых кассет.</summary>
    public void Forget(string key)
    {
        lock (_gate)
        {
            _plays.Remove(key);
            _scars.Remove(key);
            _history.Remove(key);
            Changed(key);
        }
    }

    private void Changed(string key)
    {
        if (key == _key) Volatile.Write(ref _here, _scars.TryGetValue(key, out var s) ? s.ToArray() : Array.Empty<Scar>());
        Save();
        SaveScars();
        SaveHistory();
    }

    private void SaveHistory() => Write(HistoryFile, JsonSerializer.Serialize(_history, Json));

    private string? ScarFile => _file is null ? null : Path.Combine(Path.GetDirectoryName(_file) ?? "", "chewed.json");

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
            try
            {
                if (ScarFile is { } scars && File.Exists(scars)
                    && JsonSerializer.Deserialize<Dictionary<string, List<Scar>>>(File.ReadAllText(scars)) is { } saved)
                    _scars = new Dictionary<string, List<Scar>>(saved, StringComparer.Ordinal);
            }
            catch (Exception) { }
            try
            {
                if (HistoryFile is { } tapes && File.Exists(tapes)
                    && JsonSerializer.Deserialize<Dictionary<string, History>>(File.ReadAllText(tapes)) is { } saved)
                    _history = new Dictionary<string, History>(saved, StringComparer.Ordinal);
            }
            catch (Exception) { }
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
            Volatile.Write(ref _here, _scars.TryGetValue(key, out var scars) ? scars.ToArray() : Array.Empty<Scar>());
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

    /// <summary>«Новая кассета»: счёт текущего трека — с нуля, ни зажёванных мест, ни обрыва, ни склеек.</summary>
    public void Renew()
    {
        lock (_gate)
        {
            if (_key.Length == 0) return;
            bool blank = Blank(_key);
            Retire(_key);
            if (!blank) HistoryOf(_key).Changes++;          // пустую кассету на пустую не меняют
            Changed(_key);
        }
    }

    /// <summary>Запись в фоне, по очереди: звуковой поток диск не ждёт.</summary>
    private void Save() => Write(_file, JsonSerializer.Serialize(_plays, Json));
    private void SaveScars() => Write(ScarFile, JsonSerializer.Serialize(_scars, Json));

    private void Write(string? file, string text)
    {
        if (file is null) return;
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
