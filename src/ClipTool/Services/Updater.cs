using System.Diagnostics;
using System.Reflection;
using System.Text;
using ClipTool.Core;

namespace ClipTool.Services;

/// <summary>
/// Selbst-Update: Beim Start schaut ClipTool, ob im Projektordner (src) neuere Dateien liegen als die gebaute App.
/// Wenn ja, wird ein kleines Skript gestartet, das wartet bis ClipTool zu ist, neu baut und ClipTool wieder startet.
/// </summary>
public static class Updater
{
    /// <summary>Projektordner, aus dem diese App gebaut wurde (wird beim Bauen eingetragen).</summary>
    public static string? SourceRoot => IsOfficialRelease ? null : Metadata("SourceRoot");

    /// <summary>
    /// true bei Releases von GitHub. Die bauen nie selbst etwas neu, auch wenn ein Ordner mit Quellcode
    /// am eingetragenen Pfad liegt (sonst könnte jemand dort Code ablegen, der beim Start ausgeführt wird).
    /// </summary>
    public static bool IsOfficialRelease => Metadata("OfficialRelease") == "true";

    private static string? Metadata(string key) =>
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value;

    /// <summary>Gibt true zurück, wenn ein Update gestartet wurde. Dann muss sich ClipTool sofort beenden.</summary>
    public static bool TryStartUpdate(string[] args)
    {
        try
        {
            if (IsOfficialRelease) return false;
            if (args.Contains("--update-failed") || args.Contains("--no-update")) return false;

            var exeDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            // Beim Entwickeln (bin\Debug usw.) nichts machen, nur in der gebauten App
            if (exeDir.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                return false;

            var root = SourceRoot;
            if (string.IsNullOrEmpty(root)) return false;
            var srcDir = Path.Combine(root, "src");
            var csproj = Path.Combine(srcDir, "ClipTool", "ClipTool.csproj");
            if (!File.Exists(csproj)) return false; // Projektordner verschoben oder gelöscht

            // Zeitpunkt vom letzten Bauen: build.stamp (wird nach jedem Bauen neu geschrieben) oder die DLL
            var builtAt = File.GetLastWriteTimeUtc(Path.Combine(exeDir, "ClipTool.dll"));
            var stamp = Path.Combine(exeDir, "build.stamp");
            if (File.Exists(stamp) && File.GetLastWriteTimeUtc(stamp) > builtAt) builtAt = File.GetLastWriteTimeUtc(stamp);
            var newest = NewestSourceFile(srcDir);
            if (newest <= builtAt.AddSeconds(2)) return false;

            if (!DotnetAvailable())
            {
                Log.Write("Update: Es gibt Änderungen, aber dotnet wurde nicht gefunden.");
                return false;
            }

            Log.Write($"Update: Quellcode neuer ({newest:u}) als App ({builtAt:u}), baue neu.");
            StartUpdateScript(csproj, exeDir, args);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Update-Prüfung: " + ex.Message);
            return false;
        }
    }

    private static DateTime NewestSourceFile(string srcDir)
    {
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}bin{sep}", StringComparison.OrdinalIgnoreCase) &&
                        !f.Contains($"{sep}obj{sep}", StringComparison.OrdinalIgnoreCase))
            .Select(File.GetLastWriteTimeUtc)
            .DefaultIfEmpty(DateTime.MinValue)
            .Max();
    }

    private static bool DotnetAvailable()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { if (File.Exists(Path.Combine(dir.Trim('"'), "dotnet.exe"))) return true; } catch { }
        }
        return File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"));
    }

    private static void StartUpdateScript(string csproj, string appDir, string[] args)
    {
        var pid = Environment.ProcessId;
        var exe = Path.Combine(appDir, "ClipTool.exe");
        var restartArgs = string.Join(" ", args.Where(a => a.StartsWith("--")).Select(a => $"\"{a}\""));

        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine("title ClipTool wird aktualisiert");
        sb.AppendLine("echo ClipTool wird aktualisiert, einen Moment ...");
        sb.AppendLine("echo.");
        // Warten, bis die alte ClipTool.exe zu ist (sonst kann sie nicht ersetzt werden)
        sb.AppendLine(":warten");
        sb.AppendLine($"tasklist /FI \"PID eq {pid}\" | find \"{pid}\" >nul && (timeout /t 1 /nobreak >nul & goto warten)");
        sb.AppendLine($"dotnet publish \"{csproj}\" -c Release -r win-x64 --self-contained false -o \"{appDir}\" --nologo");
        sb.AppendLine("if errorlevel 1 (");
        sb.AppendLine("  echo.");
        sb.AppendLine("  echo ============================================================");
        sb.AppendLine("  echo  Das Update ging nicht. Schick den Text oben an Claude.");
        sb.AppendLine("  echo  Nach einem Tastendruck startet die alte Version wieder.");
        sb.AppendLine("  echo ============================================================");
        sb.AppendLine("  pause");
        sb.AppendLine($"  start \"\" \"{exe}\" --update-failed {restartArgs}");
        sb.AppendLine("  exit /b 1");
        sb.AppendLine(")");
        sb.AppendLine($"echo gebaut > \"{Path.Combine(appDir, "build.stamp")}\"");
        sb.AppendLine($"start \"\" \"{exe}\" --no-update {restartArgs}");
        sb.AppendLine("exit /b 0");

        var script = Path.Combine(Path.GetTempPath(), "ClipTool_Update.cmd");
        // cmd liest .cmd-Dateien am besten als UTF-8 ohne BOM (wegen chcp 65001)
        File.WriteAllText(script, sb.ToString().Replace("\n", "\r\n").Replace("\r\r\n", "\r\n"), new UTF8Encoding(false));

        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Normal,
        });
    }
}
