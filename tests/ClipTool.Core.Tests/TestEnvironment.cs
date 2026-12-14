using System.Runtime.CompilerServices;
using ClipTool.Core;

// Library- und Stats-Tests teilen sich clips.json/stats.json → nacheinander laufen lassen.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ClipTool.Core.Tests;

/// <summary>
/// Sorgt dafür, dass ClipTool während der Tests nur in einen Temp-Ordner schreibt
/// und nie die echten Daten in %AppData%\ClipTool anfasst.
/// </summary>
internal static class TestEnvironment
{
    public static string Root { get; private set; } = "";

    [ModuleInitializer]
    internal static void Init()
    {
        Root = Path.Combine(Path.GetTempPath(), "ClipToolTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Environment.SetEnvironmentVariable("CLIPTOOL_TEST_ROOT", Root);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(Root, true); } catch { }
        };
    }

    /// <summary>Löscht die gespeicherten JSON-Dateien, damit jeder Test leer anfängt.</summary>
    public static void ResetData()
    {
        // Sicherheitsnetz: nur löschen, wenn wir wirklich im Temp-Ordner sind
        if (!AppPaths.DataDir.StartsWith(Root, StringComparison.Ordinal))
            throw new InvalidOperationException($"AppPaths zeigt nicht auf den Test-Ordner: {AppPaths.DataDir}");
        foreach (var f in Directory.EnumerateFiles(AppPaths.DataDir)) File.Delete(f);
    }

    /// <summary>Neuer leerer Ordner für Videodateien.</summary>
    public static string NewFolder()
    {
        var dir = Path.Combine(Root, "clips_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string CreateFile(string dir, string name, int bytes = 10, DateTime? lastWrite = null)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, new byte[bytes]);
        if (lastWrite != null) File.SetLastWriteTime(path, lastWrite.Value);
        return path;
    }
}
