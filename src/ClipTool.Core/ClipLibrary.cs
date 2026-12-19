using System.Security.Cryptography;
using System.Text;

namespace ClipTool.Core;

/// <summary>Zusatz-Infos zu einem Clip, die nicht in der Videodatei stehen (z.B. welches Spiel).</summary>
public class ClipMeta
{
    public string Game { get; set; } = "";
    public string Exe { get; set; } = "";
    public DateTime SavedAt { get; set; }
    public double Duration { get; set; }
    public int AudioTracks { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Damit wir merken, wenn die Datei ersetzt wurde.</summary>
    public long FileSize { get; set; }
    /// <summary>Eigener Name (nach dem Umbenennen). Leer = Spielname anzeigen.</summary>
    public string Title { get; set; } = "";
    public bool Favorite { get; set; }
    /// <summary>Sammlungen, in denen der Clip ist (ein Clip kann in mehreren sein).</summary>
    public List<string> Collections { get; set; } = new();
    /// <summary>Spurnamen zum Zeitpunkt der Aufnahme (aus OBS).</summary>
    public List<string> TrackNames { get; set; } = new();
}

public class ClipInfo
{
    public required string Path { get; init; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public DateTime Date { get; set; }
    public long Size { get; set; }
    public string Game { get; set; } = "Unbekannt";
    public string Title { get; set; } = "";
    public bool Favorite { get; set; }
    public List<string> Collections { get; set; } = new();
    public List<string> TrackNames { get; set; } = new();
    public double Duration { get; set; }
    public int AudioTracks { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string ThumbnailPath => ClipLibrary.ThumbPathFor(Path, Size);
    /// <summary>Was als Überschrift angezeigt wird: eigener Name oder Spiel.</summary>
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Game : Title;
}

/// <summary>Verwaltet die Liste der Clips, die Zusatz-Infos (clips.json) und die Sammlungen (collections.json).</summary>
public class ClipLibrary
{
    private static readonly string[] VideoExtensions = { ".mp4", ".mkv", ".mov" };
    private readonly object _lock = new();
    private readonly Dictionary<string, ClipMeta> _meta;
    private List<string> _collections;

    private static string CollectionsFile => System.IO.Path.Combine(AppPaths.DataDir, "collections.json");

    public ClipLibrary()
    {
        _meta = new Dictionary<string, ClipMeta>(
            JsonStore.Load<Dictionary<string, ClipMeta>>(AppPaths.ClipsFile), StringComparer.OrdinalIgnoreCase);
        foreach (var m in _meta.Values) { m.Collections ??= new(); m.TrackNames ??= new(); }
        _collections = JsonStore.Load<List<string>>(CollectionsFile);
    }

    public static string ThumbPathFor(string videoPath, long size)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(videoPath.ToLowerInvariant() + "|" + size)));
        return System.IO.Path.Combine(AppPaths.ThumbDir, hash[..16] + ".jpg");
    }

    public ClipMeta? GetMeta(string path)
    {
        lock (_lock) return _meta.TryGetValue(path, out var m) ? m : null;
    }

    public void SetMeta(string path, ClipMeta meta)
    {
        lock (_lock)
        {
            _meta[path] = meta;
            Save();
        }
    }

    public void RemoveMeta(string path)
    {
        lock (_lock)
        {
            if (_meta.Remove(path)) Save();
        }
    }

    /// <summary>Zusatz-Infos (Spiel, Titel, Favorit …) mitnehmen, wenn ein Clip einen neuen Pfad bekommt.</summary>
    public void MoveMeta(string oldPath, string newPath)
    {
        if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return;
        lock (_lock)
        {
            if (_meta.Remove(oldPath, out var m))
            {
                _meta[newPath] = m;
                Save();
            }
        }
    }

    private ClipMeta GetOrCreate(ClipInfo clip)
    {
        if (!_meta.TryGetValue(clip.Path, out var m))
        {
            m = new ClipMeta
            {
                SavedAt = clip.Date,
                Game = clip.Game == "Unbekannt" ? "" : clip.Game,
                FileSize = clip.Size,
                Duration = clip.Duration,
                AudioTracks = clip.AudioTracks,
                Width = clip.Width,
                Height = clip.Height,
            };
            _meta[clip.Path] = m;
        }
        return m;
    }

    private void Save() => JsonStore.Save(AppPaths.ClipsFile, _meta);

    // ================= Liste =================

    /// <summary>Unterordner im Clip-Ordner, die nie als Spiel-Ordner gelten (dort liegen Exporte und Bilder).</summary>
    public static readonly string[] ReservedFolders = { "Exportiert", "Screenshots" };

    private static bool IsVideo(string file)
        => VideoExtensions.Contains(System.IO.Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)
           // Zwischendatei von „Original ersetzen“, solange der Editor noch daran schreibt
           && !System.IO.Path.GetFileName(file).Contains(".cliptool-neu.", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Liest alle Videos im Ordner und in den Spiel-Unterordnern (eine Ebene tief).
    /// "Exportiert", "Screenshots" und die Ordner in skipFolders werden ausgelassen,
    /// damit Exporte nicht doppelt auftauchen.
    /// </summary>
    public List<ClipInfo> Scan(string folder, IEnumerable<string>? skipFolders = null)
    {
        var list = new List<ClipInfo>();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return list;

        var skip = (skipFolders ?? Enumerable.Empty<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => System.IO.Path.GetFullPath(f).TrimEnd('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var dirs = new List<string> { folder };
        foreach (var sub in Directory.EnumerateDirectories(folder))
        {
            var name = System.IO.Path.GetFileName(sub);
            if (ReservedFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            if (name.StartsWith('.')) continue;
            if (skip.Contains(System.IO.Path.GetFullPath(sub).TrimEnd('\\', '/'))) continue;
            dirs.Add(sub);
        }

        foreach (var dir in dirs)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                    if (IsVideo(file)) list.Add(CreateInfo(file));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list.OrderByDescending(c => c.Date).ToList();
    }

    // ================= Ordner pro Spiel =================

    /// <summary>Name vom Unterordner für ein Spiel. Leer = kein Spiel bekannt, Clip bleibt wo er ist.</summary>
    public static string GameFolderName(string game)
    {
        var name = SanitizeFileName(game ?? "");
        if (name == "" || name.Equals("Unbekannt", StringComparison.OrdinalIgnoreCase)) return "";
        if (ReservedFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) name += " (Spiel)";
        return name;
    }

    /// <summary>
    /// Verschiebt einen Clip in den Unterordner seines Spiels (root\Spiel\datei.mp4) und nimmt
    /// Zusatz-Infos und Vorschaubild mit. Gibt den neuen Pfad zurück (oder den alten, wenn nichts zu tun war).
    /// Wirft IOException, wenn die Datei noch benutzt wird.
    /// </summary>
    public string MoveToGameFolder(string path, string root)
    {
        var meta = GetMeta(path);
        var folderName = GameFolderName(meta?.Game ?? "");
        if (folderName == "" || !File.Exists(path)) return path;

        var targetDir = System.IO.Path.Combine(root, folderName);
        var currentDir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) ?? "";
        if (string.Equals(System.IO.Path.GetFullPath(targetDir).TrimEnd('\\', '/'), currentDir.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase))
            return path;

        Directory.CreateDirectory(targetDir);
        var baseName = System.IO.Path.GetFileNameWithoutExtension(path);
        var ext = System.IO.Path.GetExtension(path);
        var newPath = System.IO.Path.Combine(targetDir, baseName + ext);
        for (int i = 2; File.Exists(newPath); i++)
            newPath = System.IO.Path.Combine(targetDir, $"{baseName} ({i}){ext}");

        long size = new FileInfo(path).Length;
        File.Move(path, newPath);

        lock (_lock)
        {
            if (_meta.Remove(path, out var m))
            {
                _meta[newPath] = m;
                Save();
            }
        }

        try
        {
            var oldThumb = ThumbPathFor(path, size);
            var newThumb = ThumbPathFor(newPath, size);
            if (File.Exists(oldThumb) && !File.Exists(newThumb)) File.Move(oldThumb, newThumb);
        }
        catch { }

        return newPath;
    }

    /// <summary>
    /// Sortiert alle Clips, die direkt im Clip-Ordner liegen und ein bekanntes Spiel haben, in Spiel-Ordner.
    /// Gibt zurück, wie viele verschoben wurden und bei wie vielen es nicht ging (z.B. gerade offen).
    /// </summary>
    public (int Moved, int Failed) SortIntoGameFolders(string root)
    {
        int moved = 0, failed = 0;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return (0, 0);
        foreach (var file in Directory.EnumerateFiles(root).Where(IsVideo).ToList())
        {
            if (GameFolderName(GetMeta(file)?.Game ?? "") == "") continue;
            try
            {
                if (!string.Equals(MoveToGameFolder(file, root), file, StringComparison.OrdinalIgnoreCase)) moved++;
            }
            catch (IOException) { failed++; }
            catch (UnauthorizedAccessException) { failed++; }
        }
        return (moved, failed);
    }

    /// <summary>Baut die Infos für eine einzelne Datei.</summary>
    public ClipInfo CreateInfo(string file)
    {
        var fi = new FileInfo(file);
        var clip = new ClipInfo { Path = fi.FullName, Size = fi.Exists ? fi.Length : 0, Date = fi.LastWriteTime };
        var meta = GetMeta(fi.FullName);
        if (meta != null)
        {
            if (!string.IsNullOrEmpty(meta.Game)) clip.Game = meta.Game;
            if (meta.SavedAt != default) clip.Date = meta.SavedAt;
            clip.Title = meta.Title ?? "";
            clip.Favorite = meta.Favorite;
            clip.Collections = new List<string>(meta.Collections ?? new());
            clip.TrackNames = new List<string>(meta.TrackNames ?? new());
            if (meta.FileSize == clip.Size)
            {
                clip.Duration = meta.Duration;
                clip.AudioTracks = meta.AudioTracks;
                clip.Width = meta.Width;
                clip.Height = meta.Height;
            }
        }
        return clip;
    }

    /// <summary>
    /// Holt fehlende Infos (Länge, Spuren) mit ffprobe und erstellt das Vorschaubild, falls es fehlt.
    /// </summary>
    public async Task EnsureDetailsAsync(ClipInfo clip, FFmpegService ff, CancellationToken ct = default)
    {
        var meta = GetMeta(clip.Path);
        if (meta == null || meta.FileSize != clip.Size || meta.Duration <= 0)
        {
            var probe = await ff.ProbeAsync(clip.Path, ct);
            lock (_lock)
            {
                meta = GetOrCreate(clip);
                meta.Duration = probe.Duration;
                meta.AudioTracks = probe.AudioTrackCount;
                meta.Width = probe.Width;
                meta.Height = probe.Height;
                meta.FileSize = clip.Size;
                Save();
            }
        }
        clip.Duration = meta.Duration;
        clip.AudioTracks = meta.AudioTracks;
        clip.Width = meta.Width;
        clip.Height = meta.Height;

        if (!File.Exists(clip.ThumbnailPath))
        {
            // Bild aus ca. der Mitte vom Clip
            var at = clip.Duration > 2 ? clip.Duration / 2 : 0;
            await ff.CreateThumbnailAsync(clip.Path, clip.ThumbnailPath, at, ct);
        }
    }

    /// <summary>Sucht in den gespeicherten Clips, zu welcher exe ein Spielname gehört.</summary>
    public string? ExeForGame(string game)
    {
        lock (_lock)
            return _meta.Values.FirstOrDefault(m => m.Game == game && !string.IsNullOrEmpty(m.Exe))?.Exe;
    }

    // ================= Umbenennen / Favorit =================

    /// <summary>
    /// Benennt die Datei um (z.B. "Ace in Ranked.mp4"). Gibt den neuen Pfad zurück.
    /// Wirft eine Exception, wenn der Name ungültig ist oder die Datei gerade benutzt wird.
    /// </summary>
    public string Rename(ClipInfo clip, string newTitle)
    {
        var title = SanitizeFileName(newTitle);
        if (title == "") throw new ArgumentException("Der Name ist leer oder enthält nur ungültige Zeichen.");

        var dir = System.IO.Path.GetDirectoryName(clip.Path)!;
        var ext = System.IO.Path.GetExtension(clip.Path);
        var newPath = System.IO.Path.Combine(dir, title + ext);
        if (string.Equals(newPath, clip.Path, StringComparison.OrdinalIgnoreCase) && clip.Path != newPath)
        {
            // Nur Gross/Kleinschreibung geändert → über Zwischennamen umbenennen
            var tmp = clip.Path + ".umbenennen";
            File.Move(clip.Path, tmp);
            File.Move(tmp, newPath);
        }
        else if (!string.Equals(newPath, clip.Path, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(newPath)) throw new IOException($"Es gibt schon einen Clip mit dem Namen „{title}“.");
            File.Move(clip.Path, newPath);
        }

        lock (_lock)
        {
            var meta = GetOrCreate(clip);
            _meta.Remove(clip.Path);
            meta.Title = newTitle.Trim();
            _meta[newPath] = meta;
            Save();
        }

        // Vorschaubild mitnehmen, damit es nicht neu erstellt werden muss
        try
        {
            var oldThumb = clip.ThumbnailPath;
            var newThumb = ThumbPathFor(newPath, clip.Size);
            if (File.Exists(oldThumb) && !File.Exists(newThumb)) File.Move(oldThumb, newThumb);
        }
        catch { }

        return newPath;
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToHashSet();
        var sb = new StringBuilder();
        foreach (var ch in name.Trim())
            sb.Append(invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch);
        return sb.ToString().Trim().TrimEnd('.').Trim();
    }

    public void SetFavorite(ClipInfo clip, bool favorite)
    {
        lock (_lock)
        {
            GetOrCreate(clip).Favorite = favorite;
            Save();
        }
        clip.Favorite = favorite;
    }

    // ================= Sammlungen =================

    public IReadOnlyList<string> Collections
    {
        get { lock (_lock) return _collections.ToList(); }
    }

    public void AddCollection(string name)
    {
        name = name.Trim();
        if (name == "") return;
        lock (_lock)
        {
            if (_collections.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
            _collections.Add(name);
            JsonStore.Save(CollectionsFile, _collections);
        }
    }

    public void RenameCollection(string oldName, string newName)
    {
        newName = newName.Trim();
        if (newName == "" || oldName == newName) return;
        lock (_lock)
        {
            var i = _collections.FindIndex(c => c == oldName);
            if (i < 0) return;
            if (_collections.Contains(newName, StringComparer.OrdinalIgnoreCase) &&
                !string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Die Sammlung „{newName}“ gibt es schon.");
            _collections[i] = newName;
            foreach (var m in _meta.Values)
                for (int k = 0; k < m.Collections.Count; k++)
                    if (m.Collections[k] == oldName) m.Collections[k] = newName;
            JsonStore.Save(CollectionsFile, _collections);
            Save();
        }
    }

    /// <summary>Löscht nur die Sammlung, nicht die Clips.</summary>
    public void DeleteCollection(string name)
    {
        lock (_lock)
        {
            _collections.Remove(name);
            foreach (var m in _meta.Values) m.Collections.Remove(name);
            JsonStore.Save(CollectionsFile, _collections);
            Save();
        }
    }

    public void SetInCollection(ClipInfo clip, string collection, bool inside)
    {
        lock (_lock)
        {
            var meta = GetOrCreate(clip);
            meta.Collections.Remove(collection);
            if (inside) meta.Collections.Add(collection);
            clip.Collections = new List<string>(meta.Collections);
            Save();
        }
    }

    /// <summary>Löscht alte Ton-Zwischendateien vom Editor (älter als 2 Tage).</summary>
    public static void CleanupAudioCache()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(AppPaths.AudioCacheDir))
                if (Directory.GetLastWriteTime(dir) < DateTime.Now.AddDays(-2))
                    Directory.Delete(dir, true);
        }
        catch { }
    }
}
