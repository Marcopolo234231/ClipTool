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

/// <summary>Zählt Zeiten und Clips pro Tag und Spiel für den Recap (stats.json, nur lokal).</summary>
public class StatsService
{
    private readonly object _lock = new();
    private Dictionary<string, DayStats> _days;
    private DateTime _lastSave = DateTime.Now;

    public StatsService()
    {
        _days = new Dictionary<string, DayStats>(JsonStore.Load<Dictionary<string, DayStats>>(AppPaths.StatsFile));
        foreach (var k in _days.Keys.ToList())
            _days[k].Games = new Dictionary<string, GameDayStats>(_days[k].Games ?? new(), StringComparer.OrdinalIgnoreCase);
    }

    private static string Key(DateTime d) => d.ToString("yyyy-MM-dd");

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
    public void RemoveGame(string name)
    {
        lock (_lock)
        {
            foreach (var day in _days.Values) day.Games.Remove(name);
            SaveInternal();
        }
    }

    public void Save()
    {
        lock (_lock) SaveInternal();
    }

    private void SaveInternal()
    {
        JsonStore.Save(AppPaths.StatsFile, _days);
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
            var exes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, g) in _days.Values.SelectMany(x => x.Games))
                if (!string.IsNullOrEmpty(g.Exe)) exes[name] = g.Exe;
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
            {
                if (!_days.TryGetValue(Key(d), out var day)) continue;
                if (day.AppSeconds > 0) result.ActiveDays++;
                result.AppSeconds += day.AppSeconds;
                result.BufferSeconds += day.BufferSeconds;
                bool played = false;
                foreach (var (name, g) in day.Games)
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
            var first = _days.Keys.OrderBy(k => k).FirstOrDefault();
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
