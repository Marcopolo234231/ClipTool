using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ClipTool.Core;
using ClipTool.Services;

namespace ClipTool;

public partial class App : Application
{
    public static AppController Ctl { get; private set; } = null!;
    public static bool IsExiting { get; private set; }

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private TrayIcon? _tray;
    private MainWindow? _main;
    private OverlayWindow? _overlay;

    private const string MutexName = "ClipTool_Marc_SingleInstance";
    private const string RestartArg = "--restart";
    private const string ShowEventName = "ClipTool_Marc_ShowWindow";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Nur einmal starten. Läuft ClipTool schon, wird einfach das offene Fenster gezeigt.
        _mutex = new Mutex(true, MutexName, out bool firstInstance);
        // Neustart: Die alte App ist noch am Schliessen, kurz auf sie warten
        bool restarted = e.Args.Contains(RestartArg);
        if (!firstInstance && restarted)
        {
            try { firstInstance = _mutex.WaitOne(TimeSpan.FromSeconds(20)); }
            catch (AbandonedMutexException) { firstInstance = true; }
        }
        if (!firstInstance)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var waiter = new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(ShowMainWindow);
        }) { IsBackground = true };
        waiter.Start();

        DispatcherUnhandledException += OnUnhandledException;

        // Selbst-Update: wenn der Projektordner neuer ist als die App → neu bauen und neu starten
        if (AppSettings.Load().AutoUpdateFromSource && Updater.TryStartUpdate(e.Args))
        {
            try { _mutex?.ReleaseMutex(); } catch { }
            _mutex = null;
            Shutdown();
            return;
        }

        bool firstRun = !File.Exists(AppPaths.SettingsFile);
        Ctl = new AppController();
        ApplyTheme(Ctl.Settings.Profile);
        AppBranding.Apply(Ctl.Settings.Profile);

        // Verknüpfungen mit eigenem Namen nachführen (z.B. wenn die exe verschoben wurde)
        var profile = Ctl.Settings.Profile;
        if (profile.StartMenuShortcut || profile.DesktopShortcut || profile.ShortcutName.Length > 0)
        {
            var before = profile.ShortcutName;
            AppShortcuts.Sync(profile);
            if (before != profile.ShortcutName) Ctl.Settings.Save();
        }

        // Erster Start auf diesem PC: fragen, ob OBS hier automatisch gestartet werden soll
        // (z.B. auf dem Laptop nein, auf dem Gaming-PC ja)
        if (firstRun)
        {
            var hasObs = ObsLauncher.FindObs(null) != null;
            var answer = Dialog.Show(
                (hasObs ? "OBS wurde auf diesem PC gefunden.\n\n" : "OBS wurde auf diesem PC nicht gefunden.\n\n") +
                "Soll ClipTool auf diesem PC OBS automatisch öffnen und den Replay-Puffer starten?\n\n" +
                "Das kannst du später in den Einstellungen jederzeit ändern.",
                "ClipTool – Willkommen", MessageBoxButton.YesNo, MessageBoxImage.Question,
                hasObs ? MessageBoxResult.Yes : MessageBoxResult.No);
            bool yes = answer == MessageBoxResult.Yes;
            Ctl.Settings.StartObsOnLaunch = yes;
            Ctl.Settings.StartReplayBufferOnLaunch = yes;
            Ctl.Settings.Save();
        }

        _tray = new TrayIcon(this);
        AppBranding.Changed += () => _tray?.ApplyBranding();
        Ctl.PropertyChanged += (_, _) =>
            _tray?.SetStatus(Ctl.RecordActive ? "Aufnahme läuft"
                : Ctl.ReplayActive ? "Replay läuft" : Ctl.ObsStatus);

        bool minimized = !restarted && (e.Args.Contains("--minimized") || Ctl.Settings.StartMinimized);
        _main = new MainWindow();
        if (!minimized) _main.Show();
        else _tray.ShowInfo(AppBranding.Name + " läuft", AppBranding.Name + " läuft im Hintergrund. Doppelklick auf das Symbol zum Öffnen.");

        if (e.Args.Contains("--updated"))
            _tray.ShowInfo("ClipTool aktualisiert", $"Du hast jetzt Version {GitHubUpdater.CurrentVersion}.");

        // Nach dem Start in Ruhe: FFmpeg prüfen und nach Updates suchen
        _ = StartupChecksAsync();

        if (e.Args.Contains("--update-failed"))
            Dialog.Show("Das Update konnte nicht gebaut werden, darum läuft noch die alte Version.\n\n" +
                            "Schick Claude den Fehlertext aus dem schwarzen Fenster. Beim nächsten Start wird es wieder versucht.",
                "ClipTool – Update", MessageBoxButton.OK, MessageBoxImage.Warning);

        _ = Ctl.StartAsync();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Write("Unerwarteter Fehler: " + e.Exception);
        Dialog.Show(e.Exception.Message + "\n\nDetails stehen in:\n" + AppPaths.LogFile,
            "ClipTool – Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    public void ShowMainWindow()
    {
        _main ??= new MainWindow();
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public void ShowOverlay(string title, string subtitle, OverlayIcon icon = OverlayIcon.Saved)
    {
        if (!Ctl.Settings.ShowOverlay) return;
        _overlay ??= new OverlayWindow();
        _overlay.ShowMessage(title, subtitle, Ctl.Settings.OverlaySeconds, icon);
    }

    public void ShowTrayInfo(string title, string text) => _tray?.ShowInfo(title, text);

    private async Task StartupChecksAsync()
    {
        try
        {
            await Task.Delay(1500);
            AskInstallFfmpegOnce();
            await Task.Delay(1500);
            if (Ctl.Settings.CheckForUpdates) await CheckForUpdateAsync(manual: false);
        }
        catch (Exception ex) { Log.Write("Start-Prüfung: " + ex.Message); }
    }

    // ================= FFmpeg =================

    private void AskInstallFfmpegOnce()
    {
        if (Ctl.FFmpeg.IsAvailable || Ctl.Settings.FfmpegPromptShown) return;
        Ctl.Settings.FfmpegPromptShown = true;
        Ctl.Settings.Save();
        var r = Dialog.Show(
            "FFmpeg fehlt noch. Ohne FFmpeg gibt es keine Vorschaubilder und der Editor und der Export gehen nicht.\n\n" +
            "Soll ClipTool FFmpeg jetzt mit winget installieren? Es geht ein schwarzes Fenster auf, " +
            "dort musst du eventuell noch mit J bestätigen.\n\n(Geht später auch in den Einstellungen unter „Ordner“.)",
            "ClipTool – FFmpeg", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r == MessageBoxResult.Yes) InstallFfmpeg();
    }

    public static void InstallFfmpeg()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                "/c title FFmpeg installieren & winget install -e --id Gyan.FFmpeg & echo. & " +
                "echo Fertig. Falls ClipTool FFmpeg noch nicht findet: ClipTool einmal beenden und neu starten. & pause")
            { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dialog.Show("winget konnte nicht gestartet werden: " + ex.Message +
                            "\n\nDu kannst FFmpeg auch selbst von https://www.gyan.dev/ffmpeg/builds/ holen.", "FFmpeg");
        }
    }

    // ================= Updates von GitHub =================

    private bool _checkingUpdate;

    public async Task CheckForUpdateAsync(bool manual)
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        try
        {
            var current = GitHubUpdater.CurrentVersion;
            var rel = await GitHubUpdater.GetLatestAsync();
            if (rel == null || rel.Version <= current)
            {
                if (manual) Dialog.Show($"Du hast schon die neueste Version ({current}).", "ClipTool – Updates");
                return;
            }
            if (!manual && Ctl.Settings.SkippedVersion == rel.Version.ToString()) return;

            var notes = rel.Notes.Trim();
            if (notes.Length > 700) notes = notes[..700] + " …";
            var r = Dialog.Show(
                $"ClipTool {rel.Version} ist da (du hast {current}).\n\n{notes}\n\n" +
                "Ja = jetzt updaten (ClipTool startet danach neu)\nNein = diese Version überspringen\nAbbrechen = später erinnern",
                "ClipTool – Update", MessageBoxButton.YesNoCancel, MessageBoxImage.Information);

            if (r == MessageBoxResult.No)
            {
                Ctl.Settings.SkippedVersion = rel.Version.ToString();
                Ctl.Settings.Save();
                return;
            }
            if (r != MessageBoxResult.Yes) return;

            ShowTrayInfo("Update wird geladen", $"ClipTool {rel.Version} wird heruntergeladen …");
            try
            {
                await GitHubUpdater.DownloadAndInstallAsync(rel, null);
            }
            catch (Exception ex)
            {
                // Hier hat man "Ja" gedrückt, also immer sagen, warum es nicht geklappt hat
                Log.Write("Update-Installation: " + ex.Message);
                Dialog.Show("Das Update konnte nicht installiert werden:\n" + ex.Message, "ClipTool – Update",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            ExitApp();
        }
        catch (Exception ex)
        {
            Log.Write("Update-Suche: " + ex.Message);
            if (manual) Dialog.Show("Konnte nicht nach Updates suchen:\n" + ex.Message, "ClipTool – Updates",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _checkingUpdate = false; }
    }

    /// <summary>
    /// Öffnet den Clip als Tab im Hauptfenster (oder zeigt den Tab, wenn er schon offen ist).
    /// activate=false: im Hintergrund, ohne dem Spiel den Fokus zu klauen.
    /// </summary>
    public void OpenEditor(string path, bool activate = true)
    {
        if (!File.Exists(path))
        {
            if (Ctl.Library.GetMeta(path)?.Offloaded == true)
                Dialog.Show("Dieser Clip liegt nur noch bei Google, und Google Drive ist gerade nicht erreichbar.\n\n" +
                            "Starte Google Drive für den PC und prüf, ob du angemeldet und online bist.", "Clip öffnen",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _main ??= new MainWindow();
        // Nicht dazwischenfunken, wenn man gerade selbst im Hauptfenster arbeitet
        _main.OpenClip(Ctl.Library.CreateInfo(path), select: activate || !_main.IsActive);
        if (activate) ShowMainWindow();
        else if (!_main.IsVisible)
        {
            _main.ShowActivated = false;
            _main.Show();
            _main.ShowActivated = true;
        }
    }

    /// <summary>Schliesst den Tab von diesem Clip, damit die Datei frei ist. false = war nicht offen oder exportiert gerade.</summary>
    public bool CloseEditor(string path) => _main?.CloseClip(path) == true;

    /// <summary>Hat der Clip einen offenen Tab?</summary>
    public bool IsClipOpen(string path) => _main?.IsClipOpen(path) == true;

    /// <summary>Wird gerade ein Clip im Editor gezeigt?</summary>
    public bool IsEditorVisible => _main is { IsVisible: true, ActiveEditor: not null };

    /// <summary>ClipTool schliessen und gleich wieder öffnen. OBS läuft dabei weiter, auch eine Aufnahme.</summary>
    public void RestartApp()
    {
        if (_quitting) return;
        if (_main?.IsExporting == true || Windows.OfType<MergeWindow>().Any(w => w.IsBusy))
        {
            Dialog.Show("Es läuft noch ein Export. Warte, bis er fertig ist, und starte dann neu.", "Neu starten",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_main?.HasOpenClips == true &&
            Dialog.Show("Im Editor sind noch Clips offen. Nicht exportierte Änderungen gehen beim Neustart verloren.\n\nTrotzdem neu starten?",
                "Neu starten", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Pfad zur App unbekannt");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--no-update " + RestartArg) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Write("Neustart: " + ex.Message);
            Dialog.Show("Neu starten ging nicht: " + ex.Message, "Neu starten", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Log.Write("Neustart");
        ExitApp(restarting: true);
    }

    private bool _quitting;

    /// <summary>ClipTool ganz beenden (Tray → Beenden). Schliesst auf Wunsch auch OBS, aber nie ungefragt eine Aufnahme.</summary>
    public async void QuitApp()
    {
        if (_quitting || IsExiting) return;
        _quitting = true;
        try
        {
            if (Ctl.Settings.CloseObsOnExit && ObsLauncher.IsRunning())
            {
                var (recording, streaming) = await Ctl.GetObsOutputsAsync();
                var answer = MessageBoxResult.Yes;
                if (recording || streaming)
                {
                    var what = recording && streaming ? "eine Aufnahme und ein Stream" : recording ? "eine Aufnahme" : "ein Stream";
                    answer = Dialog.Show(
                        $"In OBS läuft noch {what}.\n\n" +
                        $"Ja = {(recording ? "stoppen, Aufnahme speichern" : "stoppen")} und OBS schliessen\n" +
                        "Nein = nur ClipTool beenden, OBS läuft weiter\nAbbrechen = nichts beenden",
                        "ClipTool – Beenden", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
                }
                if (answer == MessageBoxResult.Cancel) return;
                if (answer == MessageBoxResult.Yes && await Ctl.CloseObsAsync() is { } problem)
                    Dialog.Show("OBS bleibt offen:\n" + problem, "ClipTool – Beenden", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            // Unklar, was in OBS läuft → lieber offen lassen
            Log.Write("Beenden mit OBS: " + ex.Message);
        }
        finally { _quitting = false; }
        ExitApp();
    }

    public void ExitApp(bool restarting = false)
    {
        IsExiting = true;
        Ctl.Shutdown(keepReplay: restarting);
        _tray?.Dispose();
        _tray = null;
        foreach (var w in Windows.Cast<Window>().ToList()) w.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }

    /// <summary>
    /// Setzt Farbschema und Akzentfarbe für die ganze App (Anpassen → Design). Die Farben werden als
    /// Ressourcen ersetzt, alles mit DynamicResource ändert sich sofort, ohne Neustart.
    /// </summary>
    public static void ApplyTheme(UserProfile profile)
    {
        var t = ThemePalette.Create(profile);
        static Color ToColor(Rgb x) => Color.FromRgb(x.R, x.G, x.B);
        static void SetBrush(string key, Rgb x)
        {
            var b = new SolidColorBrush(ToColor(x));
            b.Freeze();
            Current.Resources[key] = b;
        }
        SetBrush("BgBrush", t.Bg);
        SetBrush("PanelBrush", t.Panel);
        SetBrush("CardBrush", t.Card);
        SetBrush("CardHoverBrush", t.CardHover);
        SetBrush("LineBrush", t.Line);
        SetBrush("MenuBrush", t.Menu);
        SetBrush("TextBrush", t.Text);
        SetBrush("SubTextBrush", t.SubText);
        SetBrush("ScrollBrush", t.Scroll);
        SetBrush("KnobBrush", t.Knob);
        SetBrush("DangerBrush", t.Danger);
        SetBrush("DangerSoftBrush", t.DangerSoft);
        SetBrush("DangerLineBrush", t.DangerLine);
        SetBrush("SuccessBrush", t.Success);
        SetBrush("WarnBrush", t.Warn);
        SetBrush("AccentBrush", t.Accent);
        SetBrush("OnAccentBrush", t.OnAccent);

        var c = ToColor(t.Accent);
        // Verlauf: Akzentfarbe → etwas hellere, leicht verschobene Farbe
        var c2 = Color.FromRgb((byte)Math.Min(255, c.R * 0.75 + 40), (byte)Math.Min(255, c.G * 0.85 + 50), (byte)Math.Min(255, c.B * 0.9 + 30));
        var grad = new LinearGradientBrush(c, c2, new Point(0, 0), new Point(1, 1));
        grad.Freeze();
        Current.Resources["AccentGradient"] = grad;

        // Leichtes Leuchten oben rechts im Hauptfenster
        var glow = new RadialGradientBrush
        {
            Center = new Point(0.95, 0), GradientOrigin = new Point(0.95, 0), RadiusX = 0.8, RadiusY = 0.9,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x2A, c.R, c.G, c.B), 0),
                new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 1),
            },
        };
        glow.Freeze();
        Current.Resources["AccentGlowBrush"] = glow;
    }
}
