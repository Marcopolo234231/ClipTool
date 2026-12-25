using System.Text.Json;

namespace ClipTool.Core;

public class GameDayStats
{
    /// <summary>Sekunden, in denen das Spiel im Vordergrund war, während ClipTool lief.</summary>
    public double PlaySeconds { get; set; }
    /// <summary>Sekunden davon mit laufendem Replay-Puffer (also "am Clippen").</summary>
    public double ClipReadySeconds { get; set; }
    public int Clips { get; set; }
    /// <summary>Programmname, z.B. "RobloxPlayerBeta.exe".</summary>
    public string Exe { get; set; } = "";
}

public class DayStats
{
    /// <summary>Wie lange ClipTool an dem Tag offen war.</summary>
    public double AppSeconds { get; set; }
    /// <summary>Wie lange der Replay-Puffer lief.</summary>
    public double BufferSeconds { get; set; }
    public Dictionary<string, GameDayStats> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public class RecapGame
{
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    public double PlaySeconds { get; set; }
    public double ClipReadySeconds { get; set; }
    public int Clips { get; set; }
}

public class RecapResult
{
    public double AppSeconds { get; set; }
    public double BufferSeconds { get; set; }
    public int Clips { get; set; }
    /// <summary>Tage, an denen ClipTool offen war.</summary>
    public int ActiveDays { get; set; }
    /// <summary>Tage, an denen wirklich gespielt wurde.</summary>
    public int PlayedDays { get; set; }
    /// <summary>Gespielte Zeit über alle Spiele (nicht, wie lange ClipTool offen war).</summary>
    public double PlaySeconds => Games.Sum(g => g.PlaySeconds);
    /// <summary>Gespielte Zeit mit laufendem Replay-Puffer.</summary>
    public double ClipReadySeconds => Games.Sum(g => g.ClipReadySeconds);
    public List<RecapGame> Games { get; set; } = new();
    public RecapGame? TopGame => Games.FirstOrDefault();
    public RecapGame? MostClipped => Games.Where(g => g.Clips > 0 && g.Name != StatsService.UnknownGame).OrderByDescending(g => g.Clips).FirstOrDefault();
}

/// <summary>Zählt Zeiten und Clips pro Tag und Spiel für den Recap (stats.json). Zeiten von anderen PCs kommen nur zum Anzeigen dazu.</summary>
public class StatsService
{
    private readonly object _lock = new();
    private Dictionary<string, DayStats> _days;
    /// <summary>Was auf den anderen PCs gezählt wurde. Wird nie in stats.json gespeichert, sonst käme es doppelt zurück.</summary>
    private IReadOnlyList<Dictionary<string, DayStats>> _others = Array.Empty<Dictionary<string, DayStats>>();
    private DateTime _lastSave = DateTime.Now;
    private readonly string _file;

    public StatsService(string? file = null)
    {
        _file = file ?? AppPaths.StatsFile;
        _days = Clean(JsonStore.Load<Dictionary<string, DayStats>>(_file));
    }

    /// <summary>Nach dem Laden: keine Lücken, und Spielnamen wieder ohne Gross/Klein-Unterschied.</summary>
    internal static Dictionary<string, DayStats> Clean(Dictionary<string, DayStats>? days)
    {
        var result = new Dictionary<string, DayStats>();
        foreach (var (key, day) in days ?? new())
        {
            if (day == null) continue;
            var games = new Dictionary<string, GameDayStats>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, g) in day.Games ?? new())
                if (g != null) games[name] = g;
            day.Games = games;
            result[key] = day;
        }
        return result;
    }

    internal static Dictionary<string, DayStats> Copy(Dictionary<string, DayStats> days)
        => Clean(JsonSerializer.Deserialize<Dictionary<string, DayStats>>(JsonSerializer.Serialize(days)));

    /// <summary>Kopie von dem, was auf diesem PC gezählt wurde.</summary>
    internal Dictionary<string, DayStats> Snapshot()
    {
        lock (_lock) return Copy(_days);
    }

    internal void SetOthers(IReadOnlyList<Dictionary<string, DayStats>> others)
    {
        lock (_lock) _others = others;
    }

    /// <summary>Holt aus einer Sicherung von diesem PC zurück, was hier fehlt. Es gilt immer der grössere Wert, nie die Summe.</summary>
    internal void Restore(Dictionary<string, DayStats> backup)
    {
        lock (_lock)
        {
            bool changed = false;
            double Max(double here, double there)
            {
                if (there <= here) return here;
                changed = true;
                return there;
            }
            foreach (var (key, b) in backup)
            {
                if (!_days.TryGetValue(key, out var day)) _days[key] = day = new DayStats();
                day.AppSeconds = Max(day.AppSeconds, b.AppSeconds);
                day.BufferSeconds = Max(day.BufferSeconds, b.BufferSeconds);
                foreach (var (name, bg) in b.Games)
                {
                    if (!day.Games.TryGetValue(name, out var g)) day.Games[name] = g = new GameDayStats();
                    g.PlaySeconds = Max(g.PlaySeconds, bg.PlaySeconds);
                    g.ClipReadySeconds = Max(g.ClipReadySeconds, bg.ClipReadySeconds);
                    g.Clips = (int)Max(g.Clips, bg.Clips);
                    if (g.Exe == "") g.Exe = bg.Exe ?? "";
                }
            }
            if (changed) SaveInternal();
        }
    }

    internal static string Key(DateTime d) => d.ToString("yyyy-MM-dd");

    private DayStats Today()
    {
        var key = Key(DateTime.Now);
        if (!_days.TryGetValue(key, out var day)) _days[key] = day = new DayStats();
        return day;
    }

    /// <summary>Wird regelmässig aufgerufen (z.B. alle 2 Sekunden).</summary>
    public void Tick(double seconds, string? game, bool bufferActive, string? exe = null)
    {
        lock (_lock)
        {
            var day = Today();
            day.AppSeconds += seconds;
            if (bufferActive) day.BufferSeconds += seconds;
            if (!string.IsNullOrEmpty(game))
            {
                if (!day.Games.TryGetValue(game, out var g)) day.Games[game] = g = new GameDayStats();
                g.PlaySeconds += seconds;
                if (bufferActive) g.ClipReadySeconds += seconds;
                if (!string.IsNullOrEmpty(exe)) g.Exe = exe;
            }
            if ((DateTime.Now - _lastSave).TotalSeconds > 60) SaveInternal();
        }
    }

    public void AddClip(string? game)
    {
        lock (_lock)
        {
            var day = Today();
            var name = string.IsNullOrEmpty(game) ? UnknownGame : game;
            if (!day.Games.TryGetValue(name, out var g)) day.Games[name] = g = new GameDayStats();
            g.Clips++;
            SaveInternal();
        }
    }

    /// <summary>Spiel komplett aus der Statistik löschen (z.B. wenn es falsch erkannt wurde).</summary>
    /// <param name="untilDay">Nur bis und mit diesem Tag (yyyy-MM-dd), null = alles.</param>
    public void RemoveGame(string name, string? untilDay = null)
    {
        lock (_lock)
        {
            RemoveGame(_days, name, untilDay);
            SaveInternal();
        }
    }

    internal static void RemoveGame(Dictionary<string, DayStats> days, string name, string? untilDay)
    {
        foreach (var (key, day) in days)
            if (untilDay == null || string.CompareOrdinal(key, untilDay) <= 0) day.Games.Remove(name);
    }

    public void Save()
    {
        lock (_lock) SaveInternal();
    }

    private void SaveInternal()
    {
        JsonStore.Save(_file, _days);
        _lastSave = DateTime.Now;
    }

    /// <summary>Zusammenfassung für einen Zeitraum (inklusive from und to).</summary>
    /// <param name="hideExe">Optional: Programme, die nicht als Spiel angezeigt werden sollen
    /// (z.B. falsch erkannte Apps wie WhatsApp). Ihre Zeit fällt weg, ihre Clips zählen weiter zum Total.</param>
    public RecapResult GetRecap(DateTime from, DateTime to, Func<string, bool>? hideExe = null)
    {
        lock (_lock)
        {
            var result = new RecapResult();
            var games = new Dictionary<string, RecapGame>(StringComparer.OrdinalIgnoreCase);
            // Tage, an denen nur geclippt wurde, haben kein Programm gespeichert → von den anderen Tagen nehmen
            var sources = _others.Prepend(_days).ToList();
            var exes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, g) in sources.SelectMany(s => s.Values).SelectMany(x => x.Games))
                if (!string.IsNullOrEmpty(g.Exe)) exes[name] = g.Exe;
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
            {
                var days = sources.Select(s => s.GetValueOrDefault(Key(d))).OfType<DayStats>().ToList();
                if (days.Any(x => x.AppSeconds > 0)) result.ActiveDays++;
                result.AppSeconds += days.Sum(x => x.AppSeconds);
                result.BufferSeconds += days.Sum(x => x.BufferSeconds);
                bool played = false;
                foreach (var (name, g) in days.SelectMany(x => x.Games))
                {
                    var exe = !string.IsNullOrEmpty(g.Exe) ? g.Exe : exes.GetValueOrDefault(name, "");
                    if (hideExe != null && exe != "" && hideExe(exe))
                    {
                        result.Clips += g.Clips;
                        continue;
                    }
                    if (!games.TryGetValue(name, out var rg)) games[name] = rg = new RecapGame { Name = name };
                    rg.PlaySeconds += g.PlaySeconds;
                    rg.ClipReadySeconds += g.ClipReadySeconds;
                    rg.Clips += g.Clips;
                    if (exe != "") rg.Exe = exe;
                    result.Clips += g.Clips;
                    if (g.PlaySeconds > 0) played = true;
                }
                if (played) result.PlayedDays++;
            }
            result.Games = games.Values
                .OrderByDescending(g => g.PlaySeconds)
                .ThenByDescending(g => g.Clips)
                .ToList();
            return result;
        }
    }

    /// <summary>Name für Clips, bei denen kein Spiel erkannt wurde.</summary>
    public const string UnknownGame = "Unbekannt";

    public DateTime FirstDay()
    {
        lock (_lock)
        {
            var first = _others.Prepend(_days).SelectMany(s => s.Keys).OrderBy(k => k).FirstOrDefault();
            return first != null && DateTime.TryParse(first, out var d) ? d : DateTime.Today;
        }
    }

    public static string FormatDuration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes:00} min";
        if (t.TotalMinutes >= 1) return $"{t.Minutes} min";
        return $"{t.Seconds} s";
    }
}
