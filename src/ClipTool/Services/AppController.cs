using System.Windows;
using System.Windows.Threading;
using ClipTool.Core;

namespace ClipTool.Services;

/// <summary>
/// Das "Gehirn" der App: verbindet OBS, Spielerkennung, Statistik und Bibliothek.
/// </summary>
public sealed class AppController : ObservableObject
{
    public AppSettings Settings { get; private set; }
    public ObsWebSocketClient Obs { get; } = new();
    public FFmpegService FFmpeg { get; }
    public ClipLibrary Library { get; } = new();
    public StatsService Stats { get; } = new();
    public GameDetector Games { get; }

    /// <summary>Ein neuer Clip wurde gespeichert (wird im UI-Thread ausgelöst).</summary>
    public event Action<string>? ClipSaved;
    /// <summary>Einstellungen oder Profil wurden geändert.</summary>
    public event Action? SettingsChanged;

    private readonly DispatcherTimer _tick;
    private HotkeyManager? _hotkeys;

    /// <summary>Fehlermeldung, falls der Screenshot-Hotkey nicht registriert werden konnte (sonst leer).</summary>
    private string _hotkeyStatus = "";
    public string HotkeyStatus { get => _hotkeyStatus; private set => Set(ref _hotkeyStatus, value); }
    private DateTime _lastTick = DateTime.Now;
    private bool _shuttingDown;
    private string? _obsRecordDir;
    private bool _startedReplayOnce;

    private bool _obsConnected;
    public bool ObsConnected { get => _obsConnected; private set => Set(ref _obsConnected, value); }

    private bool _replayActive;
    public bool ReplayActive { get => _replayActive; private set => Set(ref _replayActive, value); }

    private string _obsStatus = "Verbinde mit OBS …";
    public string ObsStatus { get => _obsStatus; private set => Set(ref _obsStatus, value); }

    private string? _currentGame;
    public string? CurrentGame { get => _currentGame; private set => Set(ref _currentGame, value); }

    public AppController()
    {
        Settings = AppSettings.Load();
        FFmpeg = new FFmpegService(() => Settings.FfmpegFolder);
        Games = new GameDetector(() => Settings);

        Obs.ReplaySaved += path => Ui(() => OnReplaySaved(path));
        Obs.ReplayBufferStateChanged += active => Ui(() => ReplayActive = active);
        Obs.Disconnected += () => Ui(() =>
        {
            ObsConnected = false;
            ReplayActive = false;
            ObsStatus = "OBS nicht verbunden";
        });

        // Alle 2 Sekunden: Spiel erkennen und Zeit zählen
        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _tick.Tick += (_, _) => OnTick();
        _tick.Start();

        ClipLibrary.CleanupAudioCache();
        ApplyHotkeys();
    }

    /// <summary>Hotkey kurz loslassen (z.B. während man in den Einstellungen eine neue Taste wählt).</summary>
    public void SuspendHotkeys() => _hotkeys?.Unregister();

    /// <summary>Screenshot-Hotkey (neu) registrieren.</summary>
    public void ApplyHotkeys()
    {
        try
        {
            _hotkeys ??= new HotkeyManager();
            var hk = Settings.ScreenshotHotkey;
            if (string.IsNullOrWhiteSpace(hk))
            {
                _hotkeys.Unregister();
                HotkeyStatus = "";
            }
            else if (_hotkeys.Register(hk, () => _ = TakeScreenshotAsync()))
            {
                HotkeyStatus = "";
            }
            else
            {
                HotkeyStatus = $"„{hk}“ konnte nicht belegt werden (wird schon von einem anderen Programm benutzt?).";
                Log.Write("Hotkey: " + HotkeyStatus);
            }
        }
        catch (Exception ex)
        {
            HotkeyStatus = "Hotkey-Fehler: " + ex.Message;
            Log.Write(HotkeyStatus);
        }
    }

    private static void Ui(Action a) => Application.Current?.Dispatcher.BeginInvoke(a);

    /// <summary>Ordner, in dem die Clips liegen.</summary>
    public string ClipFolder
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Settings.ClipFolder)) return Settings.ClipFolder;
            if (!string.IsNullOrWhiteSpace(_obsRecordDir)) return _obsRecordDir!;
            return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }
    }

    public string ExportFolder => !string.IsNullOrWhiteSpace(Settings.ExportFolder)
        ? Settings.ExportFolder
        : Path.Combine(ClipFolder, "Exportiert");

    // ================= Start / Verbindung =================

    public async Task StartAsync()
    {
        if (Settings.StartObsOnLaunch && !ObsLauncher.IsRunning())
        {
            var obs = ObsLauncher.FindObs(Settings.ObsPath);
            if (obs == null)
            {
                ObsStatus = "OBS nicht gefunden – Pfad in den Einstellungen eintragen";
            }
            else
            {
                try
                {
                    ObsLauncher.Start(obs, Settings.StartReplayBufferOnLaunch);
                    ObsStatus = "OBS wird gestartet …";
                }
                catch (Exception ex)
                {
                    ObsStatus = "OBS konnte nicht gestartet werden";
                    Log.Write("OBS Start Fehler: " + ex.Message);
                }
            }
        }

        // Dauerschleife: wenn nicht verbunden, alle 3 Sekunden neu versuchen
        while (!_shuttingDown)
        {
            if (!Obs.IsConnected) await TryConnectAsync();
            await Task.Delay(3000);
        }
    }

    private string? _lastConnectError;

    private async Task TryConnectAsync()
    {
        if (!ObsLauncher.IsRunning())
        {
            ObsStatus = "OBS ist nicht offen";
            return;
        }
        try
        {
            await Obs.ConnectAsync(Settings.WebSocketPort, Settings.WebSocketPassword);
            ObsConnected = true;
            _lastConnectError = null;
            var version = await Obs.GetObsVersionAsync();
            _obsRecordDir = await Obs.GetRecordDirectoryAsync();
            ObsStatus = $"OBS {version} verbunden";

            bool active = false;
            try { active = await Obs.GetReplayBufferActiveAsync(); }
            catch (ObsException ex) { ObsStatus = ex.Message; }

            if (!active && Settings.StartReplayBufferOnLaunch && !_startedReplayOnce)
            {
                try
                {
                    await Obs.StartReplayBufferAsync();
                    active = true;
                }
                catch (ObsException ex) when (ex.Code == 500) { active = true; }
                catch (ObsException ex) { ObsStatus = ex.Message; }
            }
            _startedReplayOnce = true;
            ReplayActive = active;
            await RefreshTrackNamesAsync();
            SettingsChanged?.Invoke(); // Clip-Ordner könnte sich geändert haben
        }
        catch (Exception ex)
        {
            ObsConnected = false;
            var msg = ex is ObsException ? ex.Message
                : "Warte auf OBS … (WebSocket muss in OBS aktiv sein: Werkzeuge → WebSocket-Servereinstellungen)";
            ObsStatus = msg;
            if (msg != _lastConnectError) Log.Write("OBS-Verbindung fehlgeschlagen: " + ex.Message);
            _lastConnectError = msg;
        }
    }

    /// <summary>
    /// Holt die Spurnamen aus OBS (wenn eingeschaltet) und speichert sie in den Einstellungen.
    /// Gibt die aktuellen Namen zurück.
    /// </summary>
    public async Task<List<string>?> RefreshTrackNamesAsync(bool force = false)
    {
        if ((!Settings.AutoTrackNamesFromObs && !force) || !Obs.IsConnected) return null;
        try
        {
            var names = await Obs.GetTrackNamesAsync();
            if (!names.SequenceEqual(Settings.TrackNames))
            {
                Settings.TrackNames = names;
                Settings.Save();
                Log.Write("Spurnamen aus OBS: " + string.Join(" | ", names));
                SettingsChanged?.Invoke();
            }
            return names;
        }
        catch (Exception ex)
        {
            Log.Write("Spurnamen aus OBS: " + ex.Message);
            return null;
        }
    }

    /// <summary>Verbindung neu aufbauen (z.B. nach geändertem Passwort).</summary>
    public async Task ReconnectAsync()
    {
        Obs.Close();
        ObsConnected = false;
        await TryConnectAsync();
    }

    // ================= Aktionen =================

    public async Task SaveClipAsync()
    {
        try { await Obs.SaveReplayBufferAsync(); }
        catch (Exception ex) { ShowError("Clip speichern ging nicht", ex.Message); }
    }

    public async Task ToggleReplayAsync()
    {
        try
        {
            if (ReplayActive) await Obs.StopReplayBufferAsync();
            else await Obs.StartReplayBufferAsync();
        }
        catch (Exception ex) { ShowError("Replay-Puffer", ex.Message); }
    }

    public string ScreenshotFolder => Path.Combine(ClipFolder, "Screenshots");

    /// <summary>Screenshot der aktuellen OBS-Szene als PNG im Unterordner "Screenshots".</summary>
    public async Task TakeScreenshotAsync()
    {
        if (!Obs.IsConnected)
        {
            ((App)Application.Current).ShowOverlay("Kein Screenshot", "OBS ist nicht verbunden");
            return;
        }
        try
        {
            Directory.CreateDirectory(ScreenshotFolder);
            var file = Path.Combine(ScreenshotFolder, $"Screenshot {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
            await Obs.SaveScreenshotAsync(file);
            var game = Games.Detect() ?? Games.GetRecentGame(TimeSpan.FromSeconds(30));
            if (Settings.PlaySoundOnSave) SoundPlayerHelper.PlayClipSound();
            ((App)Application.Current).ShowOverlay("Screenshot gespeichert", game?.Name ?? Path.GetFileName(file));
            Log.Write("Screenshot: " + file);
        }
        catch (Exception ex)
        {
            Log.Write("Screenshot: " + ex.Message);
            ((App)Application.Current).ShowOverlay("Screenshot ging nicht", ex.Message);
        }
    }

    /// <summary>
    /// Ganzen Clip fürs Discord-Limit verkleinern und in die Zwischenablage legen (aus der Bibliothek).
    /// Ton: Spur 1 (Gesamtmix), bzw. alle Spuren, falls Spur 1 nicht der Mix ist.
    /// </summary>
    public async Task<string> ExportForDiscordAsync(ClipInfo clip, IProgress<double>? progress = null)
    {
        var probe = await FFmpeg.ProbeAsync(clip.Path);
        var tracks = new List<ExportTrack>();
        for (int i = 0; i < probe.AudioTrackCount; i++)
        {
            bool muted = Settings.FirstTrackIsMix && probe.AudioTrackCount > 1 && i > 0;
            tracks.Add(new ExportTrack(i, Settings.GetTrackName(i), 100, muted));
        }
        var name = Path.GetFileNameWithoutExtension(clip.Path);
        var output = Path.Combine(ExportFolder, $"{name}_discord_{DateTime.Now:HHmmss}.mp4");
        await FFmpeg.ExportAsync(new ExportRequest
        {
            InputPath = clip.Path,
            OutputPath = output,
            Start = 0,
            End = probe.Duration,
            Tracks = tracks,
            TargetSizeMB = Settings.DiscordLimitMB,
        }, progress);
        ClipboardHelper.CopyFile(output);
        return output;
    }

    private static void ShowError(string title, string message)
        => Dialog.Show(message, "ClipTool – " + title, MessageBoxButton.OK, MessageBoxImage.Warning);

    // ================= Ereignisse =================

    private void OnTick()
    {
        var now = DateTime.Now;
        var dt = (now - _lastTick).TotalSeconds;
        _lastTick = now;
        if (dt <= 0 || dt > 30) dt = 2; // z.B. nach Standby nicht Stunden dazuzählen

        var game = Games.Detect();
        CurrentGame = game?.Name;
        Stats.Tick(dt, game?.Name, ReplayActive, game?.Exe);
    }

    private void OnReplaySaved(string path)
    {
        // Das Spiel, das zuletzt (bis 30 s vorher) im Vordergrund war
        var game = Games.Detect() ?? Games.GetRecentGame(TimeSpan.FromSeconds(30));
        var name = game?.Name ?? "";

        long size = 0;
        try { size = new FileInfo(path).Length; } catch { }
        Library.SetMeta(path, new ClipMeta
        {
            Game = name,
            Exe = game?.Exe ?? "",
            SavedAt = DateTime.Now,
            FileSize = size,
        });
        Stats.AddClip(string.IsNullOrEmpty(name) ? null : name);
        _ = StoreTrackNamesForClipAsync(path);

        if (Settings.PlaySoundOnSave) SoundPlayerHelper.PlayClipSound();
        ((App)Application.Current).ShowOverlay("Clip gespeichert",
            string.IsNullOrEmpty(name) ? Path.GetFileName(path) : name);

        ClipSaved?.Invoke(path);

        // Editor im Hintergrund öffnen (klaut dem Spiel nicht den Fokus)
        if (Settings.OpenEditorAfterClip)
            ((App)Application.Current).OpenEditor(path, activate: false);
    }

    /// <summary>Merkt sich beim Clip, wie die Spuren in dem Moment hiessen.</summary>
    private async Task StoreTrackNamesForClipAsync(string path)
    {
        var names = await RefreshTrackNamesAsync() ?? Settings.TrackNames.ToList();
        var meta = Library.GetMeta(path);
        if (meta == null) return;
        meta.TrackNames = names;
        Library.SetMeta(path, meta);
    }

    public void SaveSettings(AppSettings s)
    {
        Settings = s;
        Settings.Save();
        Autostart.Apply(Settings.StartWithWindows);
        App.ApplyAccent(Settings.Profile.AccentColor);
        ApplyHotkeys();
        SettingsChanged?.Invoke();
    }

    public void SaveProfile()
    {
        Settings.Save();
        App.ApplyAccent(Settings.Profile.AccentColor);
        SettingsChanged?.Invoke();
    }

    public void Shutdown()
    {
        _shuttingDown = true;
        _tick.Stop();
        _hotkeys?.Dispose();
        Stats.Save();
        if (Settings.StopReplayBufferOnExit && Obs.IsConnected)
        {
            try { Obs.StopReplayBufferAsync().Wait(2000); } catch { }
        }
        Obs.Close();
    }
}
