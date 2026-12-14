using System.Diagnostics;
using Microsoft.Win32;

namespace ClipTool.Core;

/// <summary>Findet und startet OBS.</summary>
public static class ObsLauncher
{
    public static bool IsRunning()
    {
        try { return Process.GetProcessesByName("obs64").Length > 0; }
        catch { return false; }
    }

    /// <summary>Sucht obs64.exe: zuerst Einstellung, dann Registry, dann Standard-Ordner, dann Steam.</summary>
    public static string? FindObs(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            return configuredPath;

        var candidates = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\OBS Studio");
                if (key?.GetValue("") is string dir && !string.IsNullOrEmpty(dir))
                    candidates.Add(Path.Combine(dir, "bin", "64bit", "obs64.exe"));
            }
            catch { }
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        candidates.Add(Path.Combine(pf, "obs-studio", "bin", "64bit", "obs64.exe"));
        candidates.Add(Path.Combine(pf86, "Steam", "steamapps", "common", "OBS Studio", "bin", "64bit", "obs64.exe"));
        candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\OBS Studio\bin\64bit\obs64.exe");

        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Startet OBS minimiert im Tray mit laufendem Replay-Puffer.
    /// Wichtig: OBS muss aus seinem eigenen Ordner gestartet werden, sonst findet es seine Dateien nicht.
    /// </summary>
    public static void Start(string obsExe, bool startReplayBuffer)
    {
        var args = new List<string> { "--minimize-to-tray", "--disable-shutdown-check" };
        if (startReplayBuffer) args.Add("--startreplaybuffer");

        var psi = new ProcessStartInfo(obsExe)
        {
            WorkingDirectory = Path.GetDirectoryName(obsExe)!,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi);
        Log.Write("OBS gestartet: " + obsExe + " " + string.Join(' ', args));
    }
}
