using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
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

    /// <summary>
    /// Stoppt Aufnahme, Stream und Replay-Puffer, wartet, bis OBS fertig geschrieben hat, und bittet OBS dann,
    /// sich zu schliessen. Ohne Verbindung wird nichts gestoppt, dann fragt OBS selbst nach, falls noch etwas läuft.
    /// Wirft eine ObsException, wenn sich etwas nicht stoppen lässt. OBS bleibt dann offen.
    /// </summary>
    public static async Task<bool> StopAndRequestCloseAsync(ObsWebSocketClient obs)
    {
        if (obs.IsConnected)
        {
            await StopOutputAsync(async () => (await obs.GetRecordStatusAsync()).Active, obs.StopRecordAsync, "Die Aufnahme");
            await StopOutputAsync(obs.GetStreamActiveAsync, obs.StopStreamAsync, "Der Stream");
            bool replay = false;
            try { replay = await obs.GetReplayBufferActiveAsync(); }
            catch (ObsException) { } // Replay-Puffer ist in OBS nicht eingerichtet
            if (replay) await StopOutputAsync(obs.GetReplayBufferActiveAsync, obs.StopReplayBufferAsync, "Der Replay-Puffer");
        }
        // Wichtig: Mit offener WebSocket-Verbindung verschwindet nur das Fenster, der OBS-Prozess bleibt hängen
        obs.Close();
        return RequestClose();
    }

    private static async Task StopOutputAsync(Func<Task<bool>> isActive, Func<Task> stop, string name)
    {
        if (!await isActive()) return;
        try { await stop(); }
        catch (ObsException ex) when (ex.Code == 501) { } // hat inzwischen selbst gestoppt
        var until = DateTime.UtcNow.AddSeconds(30);
        while (await isActive())
        {
            if (DateTime.UtcNow >= until) throw new ObsException(name + " liess sich nicht stoppen.");
            await Task.Delay(200);
        }
        // Die Meldung „gestoppt“ mit dem Dateipfad soll noch ankommen, bevor die Verbindung zugeht
        await Task.Delay(300);
    }

    /// <summary>
    /// Bittet OBS, sich normal zu schliessen, wie beim Klick auf das X (nie hart beenden: OBS speichert dabei
    /// seine Einstellungen und fragt selbst nach, falls noch etwas läuft). Geht auch, wenn OBS im Tray versteckt ist.
    /// false = kein OBS-Fenster gefunden oder OBS nimmt nichts an (z.B. weil es als Administrator läuft).
    /// </summary>
    public static bool RequestClose()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName("obs64")) using (p) pids.Add((uint)p.Id);

        bool sent = false;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (!pids.Contains(pid)) return true;
            var title = new StringBuilder(256);
            var cls = new StringBuilder(256);
            GetWindowText(hwnd, title, title.Capacity);
            GetClassName(hwnd, cls, cls.Capacity);
            if (IsMainWindow(title.ToString(), cls.ToString()) && PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
                sent = true;
            return true;
        }, IntPtr.Zero);
        return sent;
    }

    /// <summary>
    /// OBS hat viele Fenster, auch unsichtbare. Das Hauptfenster ist ein Qt-Fenster und heisst
    /// "OBS 31.0.0 - Profil: … - Szenen: …" (im Studio-Modus "OBS Studio 31.0.0 - …").
    /// </summary>
    internal static bool IsMainWindow(string title, string windowClass) =>
        windowClass.StartsWith("Qt", StringComparison.Ordinal) && windowClass.Contains("QWindow", StringComparison.Ordinal) &&
        title.StartsWith("OBS ", StringComparison.Ordinal) && title.Contains(" - ", StringComparison.Ordinal);

    /// <summary>Wartet, bis OBS zu ist. false = nach der Zeit immer noch offen.</summary>
    public static async Task<bool> WaitForExitAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (IsRunning())
        {
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(200);
        }
        return true;
    }

    private const uint WM_CLOSE = 0x0010;
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
