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
    private readonly CloudSync _cloud;
    private readonly DispatcherTimer _cloudTimer;
    /// <summary>Stand der Google-Drive-Ablage für die Einstellungen (leer = noch nicht gelaufen).</summary>
    public string CloudStatusText { get; private set; } = "";
    private readonly ProfileSync _profileSync;
    private readonly DispatcherTimer _profileTimer;
    /// <summary>Stand vom Profil-Abgleich für die Einstellungen (leer = noch nicht gelaufen).</summary>
    public string ProfileSyncText { get; private set; } = "";
    /// <summary>Vom Abgleich kamen neue Werte von einem anderen PC, offene Seiten sollen sie zeigen.</summary>
    public event Action? ProfileSynced;
    /// <summary>Globale Tastenkombinationen (Clip, Aufnahme, Screenshot …).</summary>
    public HotkeyCenter Hotkeys { get; }
    private DateTime _lastTick = DateTime.Now;
    private readonly DateTime _appStartedAt = DateTime.Now;
    private DiscordRpcClient? _discord;
    private string _discordAppId = "";
    private bool _shuttingDown;
    private string? _obsRecordDir;
    private bool _startedReplayOnce;

    private bool _obsConnected;
    public bool ObsConnected { get => _obsConnected; private set => Set(ref _obsConnected, value); }

    private bool _replayActive;
    public bool ReplayActive { get => _replayActive; private set => Set(ref _replayActive, value); }

    private bool _recordActive;
    /// <summary>Läuft gerade eine normale Aufnahme (Start/Stopp)?</summary>
    public bool RecordActive { get => _recordActive; private set => Set(ref _recordActive, value); }

    private bool _recordPaused;
    /// <summary>Ist die laufende Aufnahme gerade pausiert?</summary>
    public bool RecordPaused { get => _recordPaused; private set => Set(ref _recordPaused, value); }

    /// <summary>Seit wann die Aufnahme läuft (null = keine Aufnahme). Pausen werden beim Fortsetzen herausgerechnet.</summary>
    public DateTime? RecordStartedAt { get; private set; }
    private DateTime? _recordPausedAt;
    /// <summary>Wie lange schon aufgenommen wird, ohne Pausen.</summary>
    public TimeSpan? RecordElapsed => RecordStartedAt is { } s ? (_recordPausedAt ?? DateTime.Now) - s : null;
    private DetectedGame? _recordGame;

    private string _obsStatus = "Verbinde mit OBS …";
    public string ObsStatus { get => _obsStatus; private set => Set(ref _obsStatus, value); }

    private string? _currentGame;
    public string? CurrentGame { get => _currentGame; private set => Set(ref _currentGame, value); }

    public AppController()
    {
        Settings = AppSettings.Load();
        FFmpeg = new FFmpegService(() => Settings.FfmpegFolder);
        Games = new GameDetector(() => Settings);
        Hotkeys = new HotkeyCenter(this);

        Obs.ReplaySaved += path => Ui(() => OnReplaySaved(path));
        Obs.ReplayBufferStateChanged += active => Ui(() => OnReplayStateChanged(active));
        Obs.RecordStateChanged += (active, path) => Ui(() => OnRecordStateChanged(active, path));
        Obs.RecordPauseChanged += paused => Ui(() => OnRecordPauseChanged(paused));
        Obs.ProfileChanged += name => Ui(() => Hotkeys.SetObsProfile(name));
        Obs.Disconnected += () => Ui(() =>
        {
            ObsConnected = false;
            ReplayActive = false;
            RecordActive = false;
            RecordPaused = false;
            _recordPausedAt = null;
            RecordStartedAt = null;
            ObsStatus = "OBS nicht verbunden";
        });

        // Alle 2 Sekunden: Spiel erkennen und Zeit zählen
        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _tick.Tick += (_, _) => OnTick();
        _tick.Start();

        _cloud = new CloudSync(Library)
        {
            IsInUse = path => Application.Current?.Dispatcher.Invoke(() => ((App)Application.Current).IsClipOpen(path)) ?? true,
            Prepare = async clip =>
            {
                if (!FFmpeg.IsAvailable) return;
                try { await Library.EnsureDetailsAsync(clip, FFmpeg); }
                catch (Exception ex) { Log.Write($"Vorschaubild vor dem Auslagern ({clip.FileName}): {ex.Message}"); }
            },
        };
        _cloudTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _cloudTimer.Tick += (_, _) => { _ = SyncCloudAsync(); _ = SyncProfileAsync(); };
        _cloudTimer.Start();

        _profileSync = new ProfileSync(Stats);
        if (!Settings.ProfileSyncEnabled) _profileSync.Leave();
        // Kurz nach dem Start und nach jeder Änderung. Das Warten fasst mehrere schnelle Änderungen zusammen.
        _profileTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _profileTimer.Tick += (_, _) => { _profileTimer.Stop(); _ = SyncProfileAsync(); };
        SettingsChanged += () => { _profileTimer.Stop(); _profileTimer.Start(); };
        _profileTimer.Start();

        ClipLibrary.CleanupAudioCache();
        Hotkeys.Apply();
    }

    /// <summary>Clip bei Google in den Ordner „Geteilt“ legen und den Link holen.</summary>
    public Task<string> ShareClipAsync(string path) => _cloud.ShareAsync(path, Settings.CloudFolder);

    /// <summary>Clip bei Google wieder privat machen.</summary>
    public Task UnshareClipAsync(string path) => _cloud.UnshareAsync(path, ClipFolder, Settings.CloudFolder);

    /// <summary>Neue Clips zu Google Drive kopieren und alte, sicher hochgeladene vom PC löschen.</summary>
    public async Task SyncCloudAsync()
    {
        // Ohne eigenen Clip-Ordner kennt ClipTool den richtigen erst, wenn OBS verbunden war
        if (!Settings.CloudEnabled || _shuttingDown
            || (string.IsNullOrWhiteSpace(Settings.ClipFolder) && string.IsNullOrWhiteSpace(_obsRecordDir))) return;
        try
        {
            var s = Settings;
            var clipFolder = ClipFolder;
            var skip = new[] { ExportFolder, ScreenshotFolder };
            var result = await Task.Run(async () =>
            {
                if (!string.IsNullOrWhiteSpace(s.CloudFolder) && !Directory.Exists(s.CloudFolder)
                    && GoogleDrive.FindMoved(s.CloudFolder) is { } moved)
                {
                    Log.Write($"Google Drive liegt jetzt hier: {moved}");
                    Library.RebaseCloud(s.CloudFolder, moved);
                    s.CloudFolder = moved;
                    s.Save();
                }
                return await _cloud.RunAsync(s, clipFolder, skip);
            });
            if (result is not { } r) return;
            CloudStatusText = r.Status.Describe();
            if (r.Changed) NotifyClipsChanged();
        }
        catch (Exception ex)
        {
            CloudStatusText = "Google Drive: " + ex.Message;
            Log.Write("Google Drive: " + ex);
        }
    }

    /// <summary>Profil, Einstellungen und Spielzeit mit den anderen PCs abgleichen.</summary>
    private async Task SyncProfileAsync()
    {
        if (_shuttingDown) return;
        if (!Settings.ProfileSyncEnabled)
        {
            _profileSync.Leave();
            ProfileSyncText = "";
            return;
        }
        try
        {
            var before = SyncedSettings.Read(Settings);
            var cloudFolder = Settings.CloudFolder;
            var text = await Task.Run(() => _profileSync.RunAsync(ProfileFolder(cloudFolder), before,
                changes => Application.Current.Dispatcher.InvokeAsync(() => ApplySynced(changes, before)).Task));
            if (text != null) ProfileSyncText = text;
        }
        catch (Exception ex)
        {
            if (_shuttingDown) return;
            ProfileSyncText = "Abgleich ging nicht: " + ex.Message;
            Log.Write("Profil-Abgleich: " + ex);
        }
    }

    private static string? ProfileFolder(string cloudFolder)
        => GoogleDrive.FindMyDrive(cloudFolder) is { } drive ? ProfileSync.FolderIn(drive) : null;

    /// <summary>Ob der Abgleich möglich ist, und das Profil im Drive-Ordner, falls schon eines da ist.</summary>
    public Task<(bool DriveFound, (string DeviceName, string ProfileName, DateTime SavedAt)? Existing)> CheckProfileSyncAsync(string cloudFolder)
        => Task.Run(() => ProfileFolder(cloudFolder) is { } folder ? (true, _profileSync.FindExisting(folder)) : (false, null));

    /// <summary>Beim Einschalten die Einstellungen von diesem PC behalten und an die anderen weitergeben.</summary>
    public void KeepMineOnProfileJoin() => _profileSync.KeepMineOnJoin();

    private void ApplySynced(IReadOnlyDictionary<string, string> changes, IReadOnlyDictionary<string, string> before)
    {
        if (_shuttingDown || !Settings.ProfileSyncEnabled) return;
        var now = SyncedSettings.Read(Settings);
        foreach (var (key, json) in changes)
            // Hier gerade eben selbst geändert → das ist neuer und geht beim nächsten Durchgang an die anderen
            if (now[key] == before[key]) SyncedSettings.TrySet(Settings, key, json);
        if (SaveProfile() is { } problem) Log.Write("Profil-Abgleich, Verknüpfungen: " + problem);
        Hotkeys.Refresh();
        UpdateDiscord();
        ProfileSynced?.Invoke();
    }

    /// <summary>Spiel aus dem Recap löschen (beim Abgleich auf allen PCs).</summary>
    public void RemoveGameFromRecap(string name) => _profileSync.RemoveGame(name);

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

    /// <summary>Zeigt den Export-Ordner im Explorer. Vor dem ersten Export gibt es ihn noch nicht, dann wird er angelegt.</summary>
    public void OpenExportFolder()
    {
        try { Directory.CreateDirectory(ExportFolder); }
        catch (Exception ex) { Log.Write("Export-Ordner: " + ex.Message); }
        UiHelpers.ShowInExplorer(ExportFolder);
    }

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
            if (!Obs.IsConnected && !_closingObs) await TryConnectAsync();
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
            string? profile = null;
            try { profile = await Obs.GetCurrentProfileAsync(); }
            catch (ObsException ex) { Log.Write("OBS-Profil: " + ex.Message); }
            Hotkeys.SetObsProfile(profile);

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

            // Läuft schon eine Aufnahme (z.B. in OBS selbst gestartet)? Dann ohne Popup übernehmen.
            try
            {
                var (rec, paused, duration) = await Obs.GetRecordStatusAsync();
                if (rec && !RecordActive)
                {
                    RecordStartedAt = DateTime.Now - duration;
                    _recordGame = Games.Detect();
                }
                else if (!rec) RecordStartedAt = null;
                _recordPausedAt = rec && paused ? DateTime.Now : null;
                RecordActive = rec;
                RecordPaused = rec && paused;
            }
            catch (ObsException) { }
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
            var sources = await Obs.GetAudioSourcesAsync();
            var names = TrackNaming.Build(sources);
            // Nur wenn Spur 1 wirklich alles enthält, wird sie im Editor stumm geschaltet
            bool firstIsMix = TrackNaming.IsFirstTrackMix(sources);
            if (!names.SequenceEqual(Settings.TrackNames) || firstIsMix != Settings.FirstTrackIsMix)
            {
                Settings.TrackNames = names;
                Settings.FirstTrackIsMix = firstIsMix;
                Settings.Save();
                Log.Write("Spurnamen aus OBS: " + string.Join(" | ", names) + (firstIsMix ? " (Spur 1 = Gesamtmix)" : ""));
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

    private DateTime _lastClipRequest;
    private DateTime _lastReplaySaved;

    /// <summary>Clip aus dem Replay-Puffer speichern (Hotkey, Knopf, Tray-Menü).</summary>
    public async Task SaveClipAsync()
    {
        // Doppelklick oder Knopf und Hotkey gleichzeitig → trotzdem nur ein Clip
        var now = DateTime.Now;
        if ((now - _lastClipRequest).Duration() < TimeSpan.FromSeconds(1)) return;
        _lastClipRequest = now;

        var app = (App)Application.Current;
        if (!Obs.IsConnected)
        {
            app.ShowOverlay("Kein Clip", "OBS ist nicht verbunden");
            return;
        }
        try
        {
            bool paused = RecordPaused;
            await Obs.SaveReplayBufferAsync();
            // Das Popup kommt, sobald OBS die Datei fertig hat. Bei pausierter Aufnahme speichert OBS
            // meistens nichts und meldet auch keinen Fehler.
            if (!paused) return;
            await Task.Delay(5000);
            if (_lastReplaySaved < now)
                app.ShowOverlay("Kein Clip", "Geht in OBS nicht, solange die Aufnahme pausiert ist");
        }
        catch (Exception ex)
        {
            Log.Write("Clip speichern: " + ex.Message);
            app.ShowOverlay("Clip speichern ging nicht", ex.Message);
        }
    }

    private bool _announceReplay;

    /// <summary>Replay-Puffer starten oder stoppen. announce = Popup zeigen (beim Hotkey sieht man das Fenster nicht).</summary>
    public async Task ToggleReplayAsync(bool announce = false)
    {
        if (announce && !Obs.IsConnected)
        {
            ((App)Application.Current).ShowOverlay("Replay-Puffer", "OBS ist nicht verbunden");
            return;
        }
        _announceReplay = announce;
        try
        {
            if (ReplayActive) await Obs.StopReplayBufferAsync();
            else await Obs.StartReplayBufferAsync();
        }
        catch (Exception ex)
        {
            _announceReplay = false;
            Log.Write("Replay-Puffer: " + ex.Message);
            if (announce) ((App)Application.Current).ShowOverlay("Replay-Puffer ging nicht", ex.Message);
            else ShowError("Replay-Puffer", ex.Message);
        }
    }

    /// <summary>Normale Aufnahme starten oder stoppen (Hotkey, Knopf, Tray-Menü).</summary>
    public async Task ToggleRecordAsync()
    {
        if (!Obs.IsConnected)
        {
            ((App)Application.Current).ShowOverlay("Keine Aufnahme", "OBS ist nicht verbunden", OverlayIcon.Record);
            return;
        }
        try
        {
            if (RecordActive) await Obs.StopRecordAsync();
            else await Obs.StartRecordAsync();
            // Das Popup kommt, sobald OBS meldet, dass die Aufnahme wirklich läuft bzw. fertig ist
        }
        catch (ObsException ex) when (ex.Code == 500)
        {
            // Lief schon, ClipTool wusste es nur nicht
            if (!RecordActive) OnRecordStateChanged(true, null);
        }
        catch (Exception ex)
        {
            Log.Write("Aufnahme: " + ex.Message);
            ((App)Application.Current).ShowOverlay("Aufnahme ging nicht", ex.Message, OverlayIcon.Record);
        }
    }

    /// <summary>Laufende Aufnahme pausieren oder fortsetzen (Hotkey, Knopf, Tray-Menü).</summary>
    public async Task ToggleRecordPauseAsync()
    {
        var app = (App)Application.Current;
        if (!Obs.IsConnected || !RecordActive)
        {
            app.ShowOverlay("Keine Pause", Obs.IsConnected ? "Es läuft gerade keine Aufnahme" : "OBS ist nicht verbunden", OverlayIcon.Record);
            return;
        }
        try
        {
            bool before = RecordPaused;
            await Obs.ToggleRecordPauseAsync();
            // OBS meldet keinen Fehler, wenn es nicht pausieren kann → schauen, ob sich etwas getan hat
            await Task.Delay(1500);
            if (!before && RecordActive && !RecordPaused && !(await Obs.GetRecordStatusAsync()).Paused)
                app.ShowOverlay("Pause ging nicht", "In OBS braucht die Aufnahme einen eigenen Encoder", OverlayIcon.Record);
        }
        catch (Exception ex)
        {
            Log.Write("Aufnahme pausieren: " + ex.Message);
            app.ShowOverlay("Pause ging nicht", ex.Message, OverlayIcon.Record);
        }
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
            // Logo auch hier, wenn es im Editor eingeschaltet ist
            WatermarkPath = Settings.WatermarkEnabled ? Settings.WatermarkPath : null,
            WatermarkCorner = Settings.WatermarkCorner,
            WatermarkSizePercent = Settings.WatermarkSizePercent,
            WatermarkOpacity = Math.Clamp(Settings.WatermarkOpacityPercent, 5, 100) / 100,
        }, progress);
        ClipboardHelper.CopyFile(output);
        return output;
    }

    private static void ShowError(string title, string message)
        => Dialog.Show(message, AppBranding.Name + " – " + title, MessageBoxButton.OK, MessageBoxImage.Warning);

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
        Hotkeys.RefreshObsHotkeys();
        UpdateDiscord();
    }

    /// <summary>Discord-Status auffrischen (oder Verbindung schliessen, wenn ausgeschaltet).</summary>
    private void UpdateDiscord()
    {
        var appId = DiscordPresence.EffectiveApplicationId(Settings.DiscordAppId);
        bool enabled = Settings.DiscordRichPresence && appId != "" && !_shuttingDown;
        // Andere ID eingetragen → neu verbinden
        if (!enabled || appId != _discordAppId)
        {
            // Pipe zu → Discord nimmt den Status von selbst weg
            _discord?.Dispose();
            _discord = null;
            if (!enabled) return;
        }
        _discordAppId = appId;
        _discord ??= new DiscordRpcClient(appId);
        bool inEditor = (Application.Current as App)?.IsEditorVisible == true;
        _discord.Set(DiscordPresence.Build(new PresenceState
        {
            Recording = RecordActive,
            RecordStartedAt = RecordStartedAt,
            InEditor = inEditor,
            ReplayActive = ReplayActive,
            Game = CurrentGame ?? _recordGame?.Name,
            ShowGame = Settings.DiscordPresenceShowGame,
            AppStartedAt = _appStartedAt,
            IdleText = Settings.DiscordIdleText,
            AppName = Settings.Profile.DisplayAppName,
        }));
    }

    private void OnReplayStateChanged(bool active)
    {
        ReplayActive = active;
        if (!_announceReplay) return;
        _announceReplay = false;
        ((App)Application.Current).ShowOverlay(active ? "Replay-Puffer läuft" : "Replay-Puffer gestoppt",
            active ? "Clips können gespeichert werden" : "Clips gehen erst wieder, wenn er läuft");
    }

    private void OnRecordPauseChanged(bool paused)
    {
        if (!RecordActive || paused == RecordPaused) return;
        if (paused) _recordPausedAt = DateTime.Now;
        else
        {
            if (_recordPausedAt is { } since) RecordStartedAt += DateTime.Now - since;
            _recordPausedAt = null;
        }
        RecordPaused = paused;
        ((App)Application.Current).ShowOverlay(paused ? "Aufnahme pausiert" : "Aufnahme läuft weiter",
            RecordElapsed is { } t ? "Bisher " + FormatDuration(t) : "", OverlayIcon.Record);
    }

    private void OnReplaySaved(string path)
    {
        _lastReplaySaved = DateTime.Now;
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

        if (Settings.PlaySoundOnSave) SoundPlayerHelper.PlayClipSound();
        ((App)Application.Current).ShowOverlay("Clip gespeichert",
            string.IsNullOrEmpty(name) ? Path.GetFileName(path) : name);

        _ = AfterClipSavedAsync(path, isReplay: true);
    }

    /// <summary>
    /// Was nach dem Speichern passiert: in den Spiel-Ordner verschieben, Spurnamen merken,
    /// Bibliothek auffrischen, Editor öffnen und (falls eingestellt) Discord-Version machen.
    /// </summary>
    private async Task AfterClipSavedAsync(string path, bool isReplay)
    {
        if (Settings.SortClipsByGame)
            path = await MoveToGameFolderAsync(path);

        _ = StoreTrackNamesForClipAsync(path);
        ClipSaved?.Invoke(path);
        _ = SyncCloudAsync();

        if (!isReplay) return;

        // Editor im Hintergrund öffnen (klaut dem Spiel nicht den Fokus)
        if (Settings.OpenEditorAfterClip)
            ((App)Application.Current).OpenEditor(path, activate: false);

        if (Settings.AutoDiscordAfterClip)
            await AutoCopyForDiscordAsync(path);
    }

    /// <summary>OBS hält die Datei manchmal noch kurz offen → ein paar Mal probieren.</summary>
    private async Task<string> MoveToGameFolderAsync(string path)
    {
        var root = Path.GetDirectoryName(path);
        if (root == null) return path;
        for (int i = 0; i < 10; i++)
        {
            try { return await Task.Run(() => Library.MoveToGameFolder(path, root)); }
            catch (IOException) { await Task.Delay(500); }
            catch (UnauthorizedAccessException) { await Task.Delay(500); }
            catch (Exception ex)
            {
                Log.Write("In Spiel-Ordner verschieben: " + ex.Message);
                return path;
            }
        }
        Log.Write("In Spiel-Ordner verschieben ging nicht (Datei blockiert): " + path);
        return path;
    }

    private bool _autoDiscordBusy;

    private async Task AutoCopyForDiscordAsync(string path)
    {
        var app = (App)Application.Current;
        if (!FFmpeg.IsAvailable)
        {
            app.ShowOverlay("Keine Discord-Version", "Dafür braucht es FFmpeg");
            return;
        }
        // Nicht mehrere gleichzeitig rechnen lassen, das bremst sonst das Spiel
        if (_autoDiscordBusy) return;
        _autoDiscordBusy = true;
        try
        {
            var output = await ExportForDiscordAsync(Library.CreateInfo(path));
            var mb = new FileInfo(output).Length / 1024.0 / 1024.0;
            app.ShowOverlay("Für Discord kopiert", $"{mb:0.0} MB · in Discord Strg+V drücken");
        }
        catch (Exception ex)
        {
            Log.Write("Automatische Discord-Kopie: " + ex);
            app.ShowOverlay("Discord-Version ging nicht", ex.Message);
        }
        finally { _autoDiscordBusy = false; }
    }

    private void OnRecordStateChanged(bool active, string? path)
    {
        var app = (App)Application.Current;
        if (active)
        {
            if (RecordActive) return; // schon gemeldet
            RecordStartedAt = DateTime.Now;
            _recordPausedAt = null;
            RecordPaused = false;
            var game = Games.Detect() ?? Games.GetRecentGame(TimeSpan.FromSeconds(30));
            _recordGame = game;
            RecordActive = true;

            var hk = Settings.RecordHotkey;
            var sub = game?.Name
                      ?? (string.IsNullOrWhiteSpace(hk) ? "Läuft, bis du sie stoppst" : $"Stoppen mit {hk}");
            if (Settings.PlaySoundOnSave) SoundPlayerHelper.PlayClipSound();
            app.ShowOverlay("Aufnahme gestartet", sub, OverlayIcon.Record);
            return;
        }

        var elapsed = RecordElapsed;
        RecordActive = false;
        RecordPaused = false;
        _recordPausedAt = null;
        RecordStartedAt = null;
        var game2 = _recordGame ?? Games.Detect();
        var gameName = game2?.Name ?? "";
        _recordGame = null;

        var parts = new List<string>();
        if (elapsed is { } t) parts.Add(FormatDuration(t));
        if (gameName != "") parts.Add(gameName);
        else if (path != null) parts.Add(Path.GetFileName(path));

        if (path != null)
        {
            long size = 0;
            try { size = new FileInfo(path).Length; } catch { }
            Library.SetMeta(path, new ClipMeta
            {
                Game = gameName,
                Exe = game2?.Exe ?? "",
                SavedAt = DateTime.Now,
                FileSize = size,
            });
            _ = AfterClipSavedAsync(path, isReplay: false);
        }

        if (Settings.PlaySoundOnSave) SoundPlayerHelper.PlayClipSound();
        app.ShowOverlay("Aufnahme gestoppt", string.Join(" · ", parts), OverlayIcon.Saved);
    }

    /// <summary>Sagt der Bibliothek, dass sich Dateien geändert haben (z.B. nach dem Einsortieren).</summary>
    public void NotifyClipsChanged() => ClipSaved?.Invoke("");

    /// <summary>z.B. "4:05" oder "1:02:33".</summary>
    public static string FormatDuration(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    /// <summary>Merkt sich beim Clip, wie die Spuren in dem Moment hiessen.</summary>
    private async Task StoreTrackNamesForClipAsync(string path)
    {
        var names = await RefreshTrackNamesAsync() ?? Settings.TrackNames.ToList();
        var meta = Library.GetMeta(path);
        if (meta == null) return;
        meta.TrackNames = names;
        Library.SetMeta(path, meta);
    }

    /// <summary>Neue Tasten speichern. Belegt werden sie, sobald man das Eingabefeld verlässt.</summary>
    public void SaveHotkeys()
    {
        Settings.Save();
        SettingsChanged?.Invoke();
    }

    public void SaveSettings(AppSettings s)
    {
        // Der Abgleich kann Einstellungen von einem anderen PC übernehmen → den Stand von vorher aufheben
        if (s.ProfileSyncEnabled && !Settings.ProfileSyncEnabled)
            try { File.Copy(AppPaths.SettingsFile, Path.Combine(AppPaths.DataDir, "settings-vor-abgleich.json"), true); }
            catch (Exception ex) { Log.Write("Sicherung vor dem Abgleich: " + ex.Message); }
        Settings = s;
        Settings.Save();
        Autostart.Apply(Settings.StartWithWindows);
        App.ApplyTheme(Settings.Profile);
        AppBranding.Apply(Settings.Profile);
        Hotkeys.Apply();
        UpdateDiscord();
        SettingsChanged?.Invoke();
        _ = SyncCloudAsync();
    }

    /// <summary>Profil speichern und übernehmen. Gibt eine Meldung zurück, wenn die Verknüpfungen nicht gingen.</summary>
    public string? SaveProfile()
    {
        var shortcutProblem = AppShortcuts.Sync(Settings.Profile);
        Settings.Save();
        App.ApplyTheme(Settings.Profile);
        AppBranding.Apply(Settings.Profile);
        SettingsChanged?.Invoke();
        return shortcutProblem;
    }

    private bool _closingObs;

    /// <summary>Was in OBS gerade läuft und beim Schliessen abgebrochen würde (ohne Replay-Puffer).</summary>
    public async Task<(bool Recording, bool Streaming)> GetObsOutputsAsync()
    {
        // Ohne Verbindung wissen wir es nicht. Dann fragt OBS beim Schliessen selbst nach.
        if (!Obs.IsConnected) return (false, false);
        return ((await Obs.GetRecordStatusAsync()).Active, await Obs.GetStreamActiveAsync());
    }

    /// <summary>
    /// Stoppt Aufnahme, Stream und Replay-Puffer sauber und schliesst dann OBS.
    /// Gibt eine Meldung zurück, wenn OBS offen bleibt.
    /// </summary>
    public async Task<string?> CloseObsAsync()
    {
        _closingObs = true;
        try
        {
            if (!await ObsLauncher.StopAndRequestCloseAsync(Obs))
                return ObsLauncher.IsRunning() ? "OBS nimmt den Befehl zum Schliessen nicht an. Läuft es als Administrator?" : null;

            bool closed = await ObsLauncher.WaitForExitAsync(TimeSpan.FromSeconds(10));
            // Noch offen heisst meistens: OBS zeigt selbst eine Frage. Die beantwortet man dort.
            Log.Write(closed ? "OBS geschlossen." : "OBS ist nach 10 Sekunden noch offen.");
            return null;
        }
        catch (Exception ex)
        {
            Log.Write("OBS schliessen: " + ex.Message);
            return ex.Message;
        }
        finally { _closingObs = false; }
    }

    /// <param name="keepReplay">Beim Neustart den Replay-Puffer weiterlaufen lassen.</param>
    public void Shutdown(bool keepReplay = false)
    {
        _shuttingDown = true;
        _tick.Stop();
        _cloudTimer.Stop();
        _profileTimer.Stop();
        Hotkeys.Dispose();
        _discord?.Dispose();
        _discord = null;
        Stats.Save();
        if (Settings.ProfileSyncEnabled)
        {
            // Spielzeit von heute noch mitgeben, aber das Beenden nicht aufhalten, wenn Google Drive hängt
            var current = SyncedSettings.Read(Settings);
            var cloudFolder = Settings.CloudFolder;
            try { Task.Run(() => _profileSync.RunAsync(ProfileFolder(cloudFolder), current, null)).Wait(3000); }
            catch (Exception ex) { Log.Write("Profil-Abgleich beim Beenden: " + ex.GetBaseException().Message); }
        }
        if (Settings.StopReplayBufferOnExit && !keepReplay && Obs.IsConnected)
        {
            try { Obs.StopReplayBufferAsync().Wait(2000); } catch { }
        }
        Obs.Close();
    }
}
