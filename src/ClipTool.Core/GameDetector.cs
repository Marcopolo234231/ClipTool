using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ClipTool.Core;

public record DetectedGame(string Exe, string Name, string? ExePath);

/// <summary>
/// Schaut, welches Programm gerade im Vordergrund ist, und entscheidet, ob es ein Spiel ist.
/// Regeln: "Nie"-Liste → kein Spiel; "Immer"-Liste → Spiel; bekannte Nicht-Spiele und Windows-Programme → kein Spiel;
/// Vollbild oder Spiele-Ordner (Steam, Epic, Riot, Roblox, Xbox) → Spiel.
/// Ein normal maximiertes Fenster (mit Titelleiste/Rahmen) zählt nicht als Vollbild.
/// </summary>
public class GameDetector
{
    private readonly Func<AppSettings> _settings;

    private static readonly HashSet<string> NonGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "obs64.exe", "obs32.exe", "ClipTool.exe", "dotnet.exe",
        "brave.exe", "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "opera_gx.exe", "vivaldi.exe",
        "Discord.exe", "Spotify.exe", "Teams.exe", "ms-teams.exe", "Zoom.exe", "WhatsApp.exe",
        "Code.exe", "devenv.exe", "rider64.exe", "idea64.exe", "pycharm64.exe", "studio64.exe",
        "ApplicationFrameHost.exe", "TextInputHost.exe", "SearchHost.exe", "StartMenuExperienceHost.exe",
        "ShellExperienceHost.exe", "LockApp.exe", "SystemSettings.exe", "Taskmgr.exe", "mmc.exe",
        "vlc.exe", "mpc-hc64.exe", "Photos.exe", "Microsoft.Media.Player.exe",
        "steam.exe", "steamwebhelper.exe", "EpicGamesLauncher.exe", "RiotClientServices.exe", "Battle.net.exe",
        "WINWORD.EXE", "EXCEL.EXE", "POWERPNT.EXE", "ONENOTE.EXE", "OUTLOOK.EXE", "olk.exe",
        "Claude.exe", "notepad.exe", "WindowsTerminal.exe", "cmd.exe", "powershell.exe", "pwsh.exe",
        // Screenshot-Programme legen beim Ausschneiden ein Vollbild über den Bildschirm
        "SnippingTool.exe", "ScreenClippingHost.exe", "ScreenSketch.exe", "ShareX.exe", "Greenshot.exe",
        "Lightshot.exe", "Snagit32.exe", "SnagitEditor.exe", "PowerToys.exe", "PowerToys.ScreenRuler.exe",
        // Videoplayer im Vollbild sind keine Spiele
        "mpv.exe", "PotPlayerMini64.exe", "Video.UI.exe", "wmplayer.exe", "msedgewebview2.exe",
        // Chat-Programme (WhatsApp aus dem Store heisst "WhatsApp.Root.exe")
        "WhatsApp.Root.exe", "Telegram.exe", "Signal.exe", "Slack.exe", "Skype.exe", "Element.exe",
        "Threema.exe", "Messenger.exe", "TeamSpeak.exe", "ts3client_win64.exe", "Guilded.exe",
        "DiscordPTB.exe", "DiscordCanary.exe", "Vesktop.exe",
        // Weitere Browser, Mail und Store-Apps
        "arc.exe", "thorium.exe", "librewolf.exe", "waterfox.exe", "thunderbird.exe", "HxOutlook.exe",
        "WinStore.App.exe", "XboxPcApp.exe", "GamingServices.exe", "CalculatorApp.exe", "Notepad++.exe",
        "SpotifyWidgetProvider.exe", "Netflix.exe", "PrimeVideo.exe", "DisneyPlus.exe", "AppleMusic.exe",
        "obs-browser-page.exe", "Medal.exe", "NVIDIA Share.exe", "NVIDIA app.exe", "Overwolf.exe",
        // Remotedesktop, Fernwartung und virtuelle Maschinen laufen oft randlos im Vollbild
        // (Parsec und Moonlight fehlen absichtlich: darüber wird gespielt)
        "mstsc.exe", "msrdc.exe", "msrdcw.exe", "Windows365.exe", "RDCMan.exe", "mRemoteNG.exe",
        "wfica32.exe", "CDViewer.exe", "vmware-view.exe", "TeamViewer.exe", "AnyDesk.exe", "RustDesk.exe",
        "vncviewer.exe", "tvnviewer.exe", "vmconnect.exe", "vmware.exe", "vmplayer.exe", "VirtualBoxVM.exe",
    };

    /// <summary>Steht das Programm auf der eingebauten Liste der Nicht-Spiele?</summary>
    public static bool IsKnownNonGame(string? exe) => !string.IsNullOrEmpty(exe) && NonGames.Contains(exe);

    /// <summary>Gilt das Programm als "kein Spiel" (eingebaute Liste oder "Zählt nie als Spiel")?</summary>
    /// <remarks>Gleiche Reihenfolge wie beim Erkennen: "Nie" vor "Immer" vor der eingebauten Liste.</remarks>
    public static bool IsExcluded(string? exe, AppSettings s)
    {
        if (string.IsNullOrEmpty(exe)) return false;
        if (s.NeverGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) return true;
        if (s.AlwaysGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) return false;
        return IsKnownNonGame(exe);
    }

    /// <summary>Programme aus dem Windows-Ordner (z.B. Remotedesktop, Bildschirmschoner) sind nie Spiele.</summary>
    public static bool IsInWindowsFolder(string? exePath, string windowsDir)
        => !string.IsNullOrEmpty(exePath) && !string.IsNullOrEmpty(windowsDir) &&
           exePath.StartsWith(windowsDir.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Nur über die Vollbild-Regel erkannte Programme zählen erst, wenn sie so lange am Stück im Vordergrund waren.
    /// So zählt ein kurzes Vollbild (z.B. ein Overlay) nicht als Spiel.
    /// </summary>
    private static readonly TimeSpan FullscreenMinTime = TimeSpan.FromSeconds(8);
    private string? _fullscreenCandidate;
    private DateTime _fullscreenSince;

    private static readonly string[] GameFolderHints =
    {
        @"\steamapps\common\", @"\Epic Games\", @"\Riot Games\", @"\Roblox\", @"\XboxGames\",
        @"\Ubisoft Game Launcher\games\", @"\EA Games\", @"\GOG Galaxy\Games\", @"\Battle.net\",
    };

    private DetectedGame? _lastGame;
    private DateTime _lastGameSeen;

    public GameDetector(Func<AppSettings> settings) => _settings = settings;

    /// <summary>Das zuletzt erkannte Spiel, wenn es höchstens maxAge her ist.</summary>
    public DetectedGame? GetRecentGame(TimeSpan maxAge)
        => _lastGame != null && DateTime.Now - _lastGameSeen <= maxAge ? _lastGame : null;

    /// <summary>Prüft das Vordergrund-Fenster. Gibt das Spiel zurück oder null.</summary>
    public DetectedGame? Detect()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == Environment.ProcessId) return null;

            var exePath = GetProcessPath(pid);
            string exe;
            if (exePath != null) exe = Path.GetFileName(exePath);
            else
            {
                using var proc = Process.GetProcessById((int)pid);
                exe = proc.ProcessName + ".exe";
            }

            var s = _settings();
            bool isGame;
            bool byFullscreenOnly = false;
            if (s.NeverGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) isGame = false;
            else if (s.AlwaysGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) isGame = true;
            else if (NonGames.Contains(exe)) isGame = false;
            else if (IsInWindowsFolder(exePath, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) isGame = false;
            else if (exePath != null && GameFolderHints.Any(h => exePath.Contains(h, StringComparison.OrdinalIgnoreCase))) isGame = true;
            else isGame = byFullscreenOnly = IsFullscreen(hwnd);

            // Vollbild-Regel: erst nach ein paar Sekunden am Stück als Spiel zählen
            if (byFullscreenOnly)
            {
                if (!string.Equals(_fullscreenCandidate, exe, StringComparison.OrdinalIgnoreCase))
                {
                    _fullscreenCandidate = exe;
                    _fullscreenSince = DateTime.Now;
                }
                if (DateTime.Now - _fullscreenSince < FullscreenMinTime) return null;
            }
            else _fullscreenCandidate = null;

            if (!isGame) return null;

            var game = new DetectedGame(exe, GetGameName(exe, exePath, hwnd, s), exePath);
            _lastGame = game;
            _lastGameSeen = DateTime.Now;
            return game;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Schöner Name fürs Spiel: eigener Name → Dateibeschreibung → Fenstertitel → exe.</summary>
    public static string GetGameName(string exe, string? exePath, IntPtr hwnd, AppSettings s)
    {
        if (s.GameNames.TryGetValue(exe, out var custom) && !string.IsNullOrWhiteSpace(custom))
            return custom;

        if (exePath != null)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                foreach (var candidate in new[] { info.FileDescription, info.ProductName })
                {
                    if (string.IsNullOrWhiteSpace(candidate)) continue;
                    var c = candidate.Trim();
                    var lower = c.ToLowerInvariant();
                    // Unbrauchbare Beschreibungen überspringen (z.B. Java bei Minecraft)
                    if (lower.Contains("binary") || lower.Contains("java") || lower.Contains("launcher") ||
                        lower.Contains("unreal engine") || lower.Contains("unity") || lower.Length < 2)
                        continue;
                    return c;
                }
            }
            catch { }
        }

        if (hwnd != IntPtr.Zero)
        {
            var title = GetWindowTitle(hwnd);
            if (!string.IsNullOrWhiteSpace(title))
            {
                var cut = title.Split(new[] { " - ", " | ", " — " }, StringSplitOptions.None)[0].Trim();
                if (cut.Length is > 1 and < 50) return cut;
            }
        }

        return Path.GetFileNameWithoutExtension(exe);
    }

    private static bool IsFullscreen(IntPtr hwnd)
    {
        // Ein normal maximiertes Fenster mit Rahmen (z.B. WhatsApp, Browser) ist kein Spiel.
        // Bei automatisch ausgeblendeter Taskleiste bedeckt so ein Fenster sonst den ganzen Monitor.
        if (IsZoomed(hwnd))
        {
            var style = GetWindowLong(hwnd, -16 /* GWL_STYLE */);
            if (LooksLikeNormalMaximizedWindow(style)) return false;
        }
        if (!GetWindowRect(hwnd, out var r)) return false;
        var mon = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;
        // Das Fenster bedeckt den ganzen Monitor (randloses Vollbild oder echtes Vollbild)
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top &&
               r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    /// <summary>
    /// Maximiertes Fenster mit Titelleiste oder veränderbarem Rahmen = normales Programm.
    /// Spiele im (randlosen) Vollbild haben beides nicht.
    /// </summary>
    public static bool LooksLikeNormalMaximizedWindow(uint style)
    {
        const uint WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000;
        return (style & WS_CAPTION) == WS_CAPTION || (style & WS_THICKFRAME) != 0;
    }

    private static string? GetProcessPath(uint pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // ---------- Windows-API ----------
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern uint GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder exeName, ref int size);
}
