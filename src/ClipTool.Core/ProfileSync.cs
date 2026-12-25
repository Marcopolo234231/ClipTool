using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClipTool.Core;

/// <summary>Ein Wert (als JSON-Text) und wann er zuletzt von Hand geändert wurde.</summary>
public record SyncValue(string Json, DateTime ChangedAt);

/// <summary>Ein Spiel wurde aus dem Recap gelöscht: bis und mit diesem Tag soll es auf allen PCs weg sein.</summary>
public record GameRemoval(string Name, string Day, DateTime At);

/// <summary>Was ein PC in den Drive-Ordner schreibt. Jeder PC schreibt nur seine eigene Datei.</summary>
public class DeviceFile
{
    public const int CurrentFormat = 1;

    public int Format { get; set; } = CurrentFormat;
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    /// <summary>Seit wann dieser PC mitmacht (UTC). Bei nie geänderten Werten gilt der PC, der zuerst da war.</summary>
    public DateTime JoinedAt { get; set; }
    public DateTime SavedAt { get; set; }
    public Dictionary<string, SyncValue> Values { get; set; } = new();
    /// <summary>Gelöschte Spiele, die in Stats schon berücksichtigt sind.</summary>
    public List<GameRemoval> Removals { get; set; } = new();
    /// <summary>Nur was auf diesem PC gezählt wurde.</summary>
    public Dictionary<string, DayStats> Stats { get; set; } = new();
}

/// <summary>
/// Gleicht Profil, Einstellungen und Spielzeit zwischen mehreren PCs ab, über einen Ordner in Google Drive.
/// Weil jeder PC nur seine eigene Datei schreibt, kann nie einer den anderen überschreiben:
/// Bei den Einstellungen gilt pro Wert die letzte Änderung, Spielzeiten und Clips werden zusammengezählt.
/// </summary>
public class ProfileSync
{
    private class State
    {
        public string DeviceId { get; set; } = "";
        public bool Active { get; set; }
        public DateTime JoinedAt { get; set; }
        /// <summary>Stand vom letzten Abgleich. Weicht eine Einstellung davon ab, wurde sie hier geändert.</summary>
        public Dictionary<string, SyncValue> Values { get; set; } = new();
        public List<GameRemoval> Removals { get; set; } = new();
        /// <summary>Letzter bekannter Stand der anderen PCs, damit der Recap auch ohne Internet stimmt.</summary>
        public Dictionary<string, DeviceFile> Others { get; set; } = new();
    }

    /// <summary>So oft wird die Spielzeit höchstens hochgeladen. Einstellungen gehen sofort.</summary>
    internal static readonly TimeSpan StatsInterval = TimeSpan.FromMinutes(10);
    /// <summary>Zeitstempel für Werte, die seit dem Einschalten niemand geändert hat.</summary>
    private static readonly DateTime Untouched = DateTime.UnixEpoch;

    private readonly string _stateFile;
    private readonly string _dataDir;
    private readonly string _deviceName;
    private readonly StatsService _stats;
    private readonly Func<DateTime> _utcNow;
    private readonly SemaphoreSlim _running = new(1, 1);
    private readonly State _state;
    private string _savedState;

    public ProfileSync(StatsService stats, string? dataDir = null, string? deviceName = null, Func<DateTime>? utcNow = null)
    {
        _stats = stats;
        _dataDir = dataDir ?? AppPaths.DataDir;
        _stateFile = Path.Combine(_dataDir, "abgleich.json");
        _deviceName = deviceName ?? Environment.MachineName;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _state = JsonStore.Load<State>(_stateFile);
        _savedState = JsonSerializer.Serialize(_state);
        if (_state.Active) ShowOthers();
    }

    public static string FolderIn(string myDrive) => Path.Combine(myDrive, "ClipTool-Profil");
    private static string ImageFolder(string folder) => Path.Combine(folder, "Bilder");
    private string OwnPath(string folder) => Path.Combine(folder, $"pc-{_state.DeviceId}.json");

    private void SaveState()
    {
        var json = JsonSerializer.Serialize(_state);
        if (json == _savedState) return;
        JsonStore.Save(_stateFile, _state);
        _savedState = json;
    }

    /// <summary>Abgleich ausgeschaltet: Die Werte bleiben, wie sie sind, der Recap zeigt wieder nur diesen PC.</summary>
    public void Leave()
    {
        lock (_state)
        {
            if (!_state.Active) return;
            _state.Active = false;
            _state.Values.Clear();
            _state.Others.Clear();
            _stats.SetOthers(Array.Empty<Dictionary<string, DayStats>>());
            SaveState();
        }
    }

    /// <summary>Spiel aus dem Recap löschen, beim Abgleich auch auf den anderen PCs.</summary>
    public void RemoveGame(string name)
    {
        lock (_state)
        {
            _stats.RemoveGame(name);
            // Hat dieser PC noch nie abgeglichen, gibt es niemanden, dem man es sagen müsste
            if (_state.DeviceId == "") return;
            var now = _utcNow();
            _state.Removals.Add(new GameRemoval(name, StatsService.Key(now.ToLocalTime()), now));
            if (_state.Active) ShowOthers();
            SaveState();
        }
    }

    private bool _keepMine;

    /// <summary>Beim nächsten Einschalten gelten die Einstellungen von diesem PC statt die im Ordner.</summary>
    public void KeepMineOnJoin() => _keepMine = true;

    /// <summary>Liegt im Ordner schon ein Profil (auch ein früheres von diesem PC)? Gibt das neueste zurück.</summary>
    public (string DeviceName, string ProfileName, DateTime SavedAt)? FindExisting(string folder)
    {
        var f = ReadAll(folder).MaxBy(x => x.SavedAt);
        if (f == null) return null;
        var name = "";
        try { name = JsonSerializer.Deserialize<string>(f.Values.GetValueOrDefault("Profile.Name")?.Json ?? "\"\"") ?? ""; }
        catch (JsonException) { }
        return (f.DeviceName, name, f.SavedAt);
    }

    private static List<DeviceFile> ReadAll(string folder)
    {
        var result = new List<DeviceFile>();
        if (!Directory.Exists(folder)) return result;
        // Auch „pc-… (1).json“, falls Google Drive einmal eine zweite Kopie anlegt
        foreach (var path in Directory.EnumerateFiles(folder, "pc-*.json"))
        {
            try
            {
                if (ReadFile(path) is { } f) result.Add(f);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Profil-Abgleich: {Path.GetFileName(path)} ist gerade nicht lesbar: {ex.Message}");
            }
        }
        return result;
    }

    /// <summary>null = gibt es nicht, ist kaputt oder kommt von einer neueren ClipTool-Version.</summary>
    private static DeviceFile? ReadFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var f = JsonSerializer.Deserialize<DeviceFile>(File.ReadAllText(path), JsonStore.Options);
            if (f == null || string.IsNullOrEmpty(f.DeviceId) || f.Format != DeviceFile.CurrentFormat) return null;
            f.Values ??= new();
            f.Removals ??= new();
            f.Stats = StatsService.Clean(f.Stats);
            return f;
        }
        catch (JsonException ex)
        {
            Log.Write($"Profil-Abgleich: {Path.GetFileName(path)} ist kaputt: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Ein Durchgang: eigene Änderungen merken, andere PCs lesen, Neueres übernehmen, eigene Datei schreiben.
    /// </summary>
    /// <param name="folder">Ordner in Google Drive, null = gerade nicht erreichbar.</param>
    /// <param name="current">Die Einstellungen von jetzt (SyncedSettings.Read).</param>
    /// <param name="apply">Übernimmt neue Werte und speichert sie. null = nur schreiben, nichts übernehmen (beim Beenden).</param>
    /// <returns>Text für die Einstellungen, null = es läuft schon ein Durchgang oder der Abgleich wurde ausgeschaltet.</returns>
    public async Task<string?> RunAsync(string? folder, IReadOnlyDictionary<string, string> current,
        Func<IReadOnlyDictionary<string, string>, Task>? apply)
    {
        if (!await _running.WaitAsync(0)) return null;
        try
        {
            string ownId;
            lock (_state)
            {
                NoteLocalChanges(current);
                ownId = _state.DeviceId;
            }
            if (folder == null)
                return "Google Drive ist gerade nicht erreichbar. Läuft das Programm und bist du angemeldet?";
            Directory.CreateDirectory(folder);

            // Eigene Datei nicht lesbar (nicht: kaputt) → abbrechen statt überschreiben
            var ownPath = OwnPath(folder);
            var own = ReadFile(ownPath);
            var files = ReadAll(folder);

            var next = new Dictionary<string, SyncValue>();
            lock (_state)
            {
                if (!_state.Active) return null;
                MergeStats(files, ownId);
                foreach (var key in SyncedSettings.Keys) next[key] = Newest(key, files);
            }

            var changes = next.Where(kv => kv.Value.Json != current[kv.Key]).ToDictionary(kv => kv.Key, kv => kv.Value.Json);
            foreach (var key in changes.Keys.ToList())
            {
                // Bild noch nicht da (lädt vielleicht erst hoch) → beim nächsten Durchgang wieder
                if (apply != null && (!SyncedSettings.ImageKeys.Contains(key) || FetchImage(folder, changes[key]))) continue;
                next[key] = _state.Values[key];
                changes.Remove(key);
            }
            // Zuerst übernehmen, dann merken: Bricht es dazwischen ab, wird der Wert einfach nochmals übernommen
            if (changes.Count > 0)
            {
                Log.Write("Profil-Abgleich: übernommen: " + string.Join(", ", changes.Keys));
                await apply!(changes);
            }

            DeviceFile mine;
            string devices;
            lock (_state)
            {
                if (!_state.Active) return null;
                _state.Values = next;
                SaveState();
                mine = new DeviceFile
                {
                    DeviceId = ownId, DeviceName = _deviceName, JoinedAt = _state.JoinedAt, SavedAt = _utcNow(),
                    Values = new(next), Removals = _state.Removals.ToList(), Stats = _stats.Snapshot(),
                };
                devices = Describe();
            }
            if (NeedsWrite(own, mine, force: apply == null))
            {
                foreach (var key in SyncedSettings.ImageKeys) UploadImage(folder, next[key].Json);
                // Direkt überschreiben statt ersetzen, sonst sammelt Google Drive im Papierkorb alte Dateien
                File.WriteAllText(ownPath, JsonSerializer.Serialize(mine, JsonStore.Options));
            }
            return $"Zuletzt abgeglichen um {_utcNow().ToLocalTime():HH:mm}. {devices}";
        }
        finally { _running.Release(); }
    }

    /// <summary>Beim ersten Mal mitmachen, danach selbst geänderte Einstellungen mit der Zeit versehen.</summary>
    private void NoteLocalChanges(IReadOnlyDictionary<string, string> current)
    {
        var now = _utcNow();
        // Frisch dabei → gilt nicht als Änderung, sonst würde ein neuer PC mit leerem Profil alle anderen überschreiben
        var firstTime = _keepMine ? now : Untouched;
        if (!_state.Active)
        {
            _state.Active = true;
            _state.JoinedAt = now;
            _state.Values.Clear();
            if (_state.DeviceId == "") _state.DeviceId = Guid.NewGuid().ToString("N");
        }
        foreach (var key in SyncedSettings.Keys)
        {
            if (!_state.Values.TryGetValue(key, out var known)) _state.Values[key] = new SyncValue(current[key], firstTime);
            else if (known.Json != current[key])
            {
                // Auch bei falsch gehender Uhr neuer als der Wert, den man vor sich hatte
                var at = now > known.ChangedAt ? now : known.ChangedAt.AddMilliseconds(1);
                _state.Values[key] = new SyncValue(current[key], at);
            }
        }
        _keepMine = false;
        SaveState();
    }

    private SyncValue Newest(string key, List<DeviceFile> files)
    {
        var best = _state.Values[key];
        var joined = _state.JoinedAt;
        foreach (var f in files)
        {
            if (!f.Values.TryGetValue(key, out var v) || v == null) continue;
            if (v.ChangedAt < best.ChangedAt || (v.ChangedAt == best.ChangedAt && f.JoinedAt >= joined)) continue;
            if (SyncedSettings.Normalize(key, v.Json) is not { } json) continue;
            best = new SyncValue(json, v.ChangedAt);
            joined = f.JoinedAt;
        }
        return best;
    }

    // ---------- Spielzeit ----------

    private static bool Same(GameRemoval a, GameRemoval b) => a.At == b.At && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    private void MergeStats(List<DeviceFile> files, string ownId)
    {
        foreach (var f in files.Where(f => f.DeviceId != ownId))
            if (!_state.Others.TryGetValue(f.DeviceId, out var known) || f.SavedAt >= known.SavedAt) _state.Others[f.DeviceId] = f;

        foreach (var r in files.SelectMany(f => f.Removals).Where(r => r is { Name: not null, Day: not null }))
        {
            if (_state.Removals.Any(x => Same(x, r))) continue;
            _state.Removals.Add(r);
            _stats.RemoveGame(r.Name, r.Day);
        }
        // Weiss Google Drive von diesem PC mehr als er selbst (z.B. stats.json verloren), das Fehlende zurückholen
        foreach (var f in files.Where(f => f.DeviceId == ownId)) _stats.Restore(WithoutRemoved(f));
        ShowOthers();
    }

    /// <summary>Spielzeit eines PCs ohne die Spiele, die inzwischen gelöscht wurden und die er noch nicht entfernt hat.</summary>
    private Dictionary<string, DayStats> WithoutRemoved(DeviceFile f)
    {
        var days = StatsService.Copy(f.Stats);
        foreach (var r in _state.Removals.Where(r => !f.Removals.Any(x => Same(x, r))))
            StatsService.RemoveGame(days, r.Name, r.Day);
        return days;
    }

    private void ShowOthers() => _stats.SetOthers(_state.Others.Values.Select(WithoutRemoved).ToList());

    private static bool NeedsWrite(DeviceFile? own, DeviceFile mine, bool force)
    {
        static string Settings(DeviceFile f) => JsonSerializer.Serialize(new
        {
            f.DeviceName, f.JoinedAt, Values = f.Values.OrderBy(x => x.Key, StringComparer.Ordinal), f.Removals,
        });
        if (own == null || Settings(own) != Settings(mine)) return true;
        if (!force && (mine.SavedAt - own.SavedAt).Duration() < StatsInterval) return false;
        return JsonSerializer.Serialize(own.Stats) != JsonSerializer.Serialize(mine.Stats);
    }

    // ---------- Bilder ----------

    /// <summary>Der Name kommt aus einer fremden Datei, darum nur einfache PNG-Namen, nie ein Pfad.</summary>
    private static string? ImageName(string json)
    {
        var name = JsonSerializer.Deserialize<string>(json) ?? "";
        return Regex.IsMatch(name, @"^[A-Za-z0-9_-]{1,80}\.png\z") ? name : null;
    }

    private bool FetchImage(string folder, string json)
    {
        if (json == "\"\"") return true; // Bild entfernt
        if (ImageName(json) is not { } name) return false;
        try { return CopyIfMissing(Path.Combine(ImageFolder(folder), name), Path.Combine(_dataDir, name)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Profil-Abgleich: Bild {name} ging nicht: {ex.Message}");
            return false;
        }
    }

    private void UploadImage(string folder, string json)
    {
        if (ImageName(json) is not { } name) return;
        Directory.CreateDirectory(ImageFolder(folder));
        CopyIfMissing(Path.Combine(_dataDir, name), Path.Combine(ImageFolder(folder), name));
    }

    private static bool CopyIfMissing(string from, string to)
    {
        if (File.Exists(to)) return true;
        if (!File.Exists(from)) return false;
        // Erst fertig kopieren, dann umbenennen, damit nie ein halbes Bild daliegt
        File.Copy(from, to + ".tmp", true);
        File.Move(to + ".tmp", to, true);
        return true;
    }

    private string Describe()
    {
        if (_state.Others.Count == 0) return "Noch kein anderer PC dabei.";
        return "Andere PCs: " + string.Join(", ", _state.Others.Values.OrderByDescending(o => o.SavedAt)
            .Select(o => $"{o.DeviceName} (zuletzt {o.SavedAt.ToLocalTime():dd.MM. HH:mm})")) + ".";
    }
}
