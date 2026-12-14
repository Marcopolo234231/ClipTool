using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipTool.Core;

/// <summary>
/// Alle Orte, an denen ClipTool Daten ablegt. Alles bleibt lokal auf dem PC.
/// </summary>
public static class AppPaths
{
    /// <summary>
    /// Nur für die Tests: Ist CLIPTOOL_TEST_ROOT gesetzt, landet alles in diesem Ordner
    /// statt in %AppData%, damit die Tests nie echte Clip-Infos oder Statistiken anfassen.
    /// </summary>
    private static readonly string? TestRoot = Environment.GetEnvironmentVariable("CLIPTOOL_TEST_ROOT");

    /// <summary>%AppData%\ClipTool – Einstellungen, Clip-Infos, Statistik, Profilbild</summary>
    public static string DataDir { get; } = Ensure(TestRoot != null ? Path.Combine(TestRoot, "data") : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClipTool"));

    /// <summary>%LocalAppData%\ClipTool\cache – Vorschaubilder und Ton-Zwischendateien</summary>
    public static string CacheDir { get; } = Ensure(TestRoot != null ? Path.Combine(TestRoot, "cache") : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipTool", "cache"));

    public static string ThumbDir { get; } = Ensure(Path.Combine(CacheDir, "thumbs"));
    public static string AudioCacheDir { get; } = Ensure(Path.Combine(CacheDir, "audio"));

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string ClipsFile => Path.Combine(DataDir, "clips.json");
    public static string StatsFile => Path.Combine(DataDir, "stats.json");
    public static string LogFile => Path.Combine(DataDir, "log.txt");

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}

/// <summary>Kleiner Helfer zum Laden/Speichern von JSON-Dateien.</summary>
public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly object FileLock = new();

    public static T Load<T>(string file) where T : new()
    {
        try
        {
            if (File.Exists(file))
            {
                var json = File.ReadAllText(file);
                return JsonSerializer.Deserialize<T>(json, Options) ?? new T();
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Konnte {Path.GetFileName(file)} nicht lesen: {ex.Message}");
            // Kaputte Datei sichern, damit nichts verloren geht
            try { File.Copy(file, file + ".kaputt", true); } catch { }
        }
        return new T();
    }

    public static void Save<T>(string file, T data)
    {
        lock (FileLock)
        {
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, Options));
            File.Move(tmp, file, true);
        }
    }
}

/// <summary>Einfaches Log in %AppData%\ClipTool\log.txt (hilft beim Fehlersuchen).</summary>
public static class Log
{
    private static readonly object Lock = new();

    public static void Write(string message)
    {
        try
        {
            lock (Lock)
            {
                var file = AppPaths.LogFile;
                if (File.Exists(file) && new FileInfo(file).Length > 2_000_000)
                    File.Move(file, file + ".alt", true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
