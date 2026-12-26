using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClipTool.Core;
using ClipTool.Services;
using Microsoft.Win32;

namespace ClipTool.Views;

public partial class SettingsView : UserControl
{
    private readonly List<TextBox> _trackBoxes = new();
    private readonly List<CheckBox> _muteChecks = new();
    /// <summary>Stand der Schalter „Immer stumm“ beim Laden. Nur was davon abweicht, hat der Nutzer hier geändert.</summary>
    private readonly bool[] _muteLoaded = new bool[6];
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public SettingsView()
    {
        InitializeComponent();

        for (int i = 0; i < 6; i++)
        {
            var panel = new StackPanel { Margin = new Thickness(4, 4, 4, 4) };
            panel.Children.Add(new TextBlock { Text = $"Spur {i + 1}", Style = (Style)FindResource("SubText") });
            var tb = new TextBox { Margin = new Thickness(0, 4, 0, 0) };
            _trackBoxes.Add(tb);
            panel.Children.Add(tb);
            var mute = new CheckBox { Content = "Immer stumm", Margin = new Thickness(0, 6, 0, 4) };
            System.Windows.Automation.AutomationProperties.SetName(mute, $"Spur {i + 1} immer stumm");
            _muteChecks.Add(mute);
            panel.Children.Add(mute);
            TrackGrid.Children.Add(panel);
        }

        _liveTimer.Tick += (_, _) => UpdateLiveInfo();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { RefreshMuteChecks(); UpdateLiveInfo(); _liveTimer.Start(); }
            else _liveTimer.Stop();
        };
        LoadFrom(App.Ctl.Settings);
        App.Ctl.ProfileSynced += OnProfileSynced;
    }

    // ---------- Änderungen von anderen PCs, während diese Seite offen ist ----------

    /// <summary>Was die Felder direkt nach dem Laden enthielten.</summary>
    private JsonObject _loaded = new();

    private static JsonObject ToJson(AppSettings s) => JsonSerializer.SerializeToNode(s, JsonStore.Options)!.AsObject();

    private void OnProfileSynced()
    {
        var form = ToJson(ReadForm());
        var current = ToJson(App.Ctl.Settings);
        bool editing = IsVisible && form.Any(p => !JsonNode.DeepEquals(p.Value, _loaded[p.Key]) && !JsonNode.DeepEquals(p.Value, current[p.Key]));
        if (!editing) LoadFrom(App.Ctl.Settings);
        else LoadHotkeys(App.Ctl.Settings); // werden sofort gespeichert, dürfen also nie veraltet sein
    }

    /// <summary>
    /// Felder, die man hier nicht angefasst hat, vom aktuellen Stand nehmen. Sonst würde „Speichern“
    /// zurückdrehen, was inzwischen von einem anderen PC oder aus OBS kam.
    /// </summary>
    private AppSettings KeepNewer(AppSettings s)
    {
        var form = ToJson(s);
        var current = ToJson(App.Ctl.Settings);
        foreach (var key in form.Select(p => p.Key).ToList())
            if (JsonNode.DeepEquals(form[key], _loaded[key])) form[key] = current[key]?.DeepClone();
        var result = form.Deserialize<AppSettings>(JsonStore.Options)!;
        result.GameNames = new Dictionary<string, string>(result.GameNames, StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private void LoadMuteChecks(AppSettings s)
    {
        for (int i = 0; i < 6; i++)
            _muteChecks[i].IsChecked = _muteLoaded[i] = s.IsAlwaysMuted(i, s.GetTrackName(i));
    }

    /// <summary>„Beim Öffnen immer stumm“ kann inzwischen im Editor geändert worden sein. Eigene, ungespeicherte Änderungen bleiben.</summary>
    private void RefreshMuteChecks()
    {
        if (!_muteChecks.Where((c, i) => (c.IsChecked == true) != _muteLoaded[i]).Any()) LoadMuteChecks(App.Ctl.Settings);
    }

    private void LoadHotkeys(AppSettings s)
    {
        ScreenshotHotkeyBox.Text = s.ScreenshotHotkey;
        RecordHotkeyBox.Text = s.RecordHotkey;
        RecordPauseHotkeyBox.Text = s.RecordPauseHotkey;
        ClipHotkeyBox.Text = s.ClipHotkey;
        ReplayHotkeyBox.Text = s.ReplayHotkey;
    }

    private void LoadFrom(AppSettings s)
    {
        ObsPathBox.Text = s.ObsPath;
        StartObsCheck.IsChecked = s.StartObsOnLaunch;
        StartReplayCheck.IsChecked = s.StartReplayBufferOnLaunch;
        StopReplayCheck.IsChecked = s.StopReplayBufferOnExit;
        CloseObsCheck.IsChecked = s.CloseObsOnExit;
        PortBox.Text = s.WebSocketPort.ToString();
        PasswordBox.Password = s.WebSocketPassword;

        ClipFolderBox.Text = s.ClipFolder;
        SortByGameCheck.IsChecked = s.SortClipsByGame;
        ExportFolderBox.Text = s.ExportFolder;
        FfmpegBox.Text = s.FfmpegFolder;

        CloudCheck.IsChecked = s.CloudEnabled;
        CloudFolderBox.Text = s.CloudFolder;
        CloudDeleteCheck.IsChecked = s.CloudDeleteLocal;
        CloudDaysBox.Text = s.CloudKeepDays.ToString();
        CloudOldCheck.IsChecked = s.CloudIncludeOld;
        ProfileSyncCheck.IsChecked = s.ProfileSyncEnabled;

        for (int i = 0; i < 6; i++) _trackBoxes[i].Text = s.GetTrackName(i);
        LoadMuteChecks(s);
        FirstIsMixCheck.IsChecked = s.FirstTrackIsMix;
        AutoTrackNamesCheck.IsChecked = s.AutoTrackNamesFromObs;

        OverlayCheck.IsChecked = s.ShowOverlay;
        SoundCheck.IsChecked = s.PlaySoundOnSave;
        OpenEditorCheck.IsChecked = s.OpenEditorAfterClip;
        LoadHotkeys(s);
        DiscordMbBox.Text = s.DiscordLimitMB.ToString("0.#", CultureInfo.InvariantCulture);
        AutoDiscordCheck.IsChecked = s.AutoDiscordAfterClip;
        DiscordPresenceCheck.IsChecked = s.DiscordRichPresence;
        DiscordPresenceGameCheck.IsChecked = s.DiscordPresenceShowGame;
        DiscordAppIdBox.Text = s.DiscordAppId;
        DiscordIdleTextBox.Text = s.DiscordIdleText;
        DiscordAppIdInfo.Visibility = s.DiscordAppId.Trim() is { Length: > 0 } id && !DiscordPresence.IsValidApplicationId(id)
            ? Visibility.Visible : Visibility.Collapsed;
        OverlaySecondsBox.Text = s.OverlaySeconds.ToString("0.#", CultureInfo.InvariantCulture);

        AutostartCheck.IsChecked = s.StartWithWindows;
        StartMinimizedCheck.IsChecked = s.StartMinimized;
        AutoUpdateCheck.IsChecked = s.AutoUpdateFromSource;
        GitHubUpdateCheck.IsChecked = s.CheckForUpdates;
        VersionText.Text = $"Version {GitHubUpdater.CurrentVersion} · {GitHubUpdater.RepoUrl}";
        UpdateInfo.Text = Updater.SourceRoot is { } root ? "Projektordner: " + root : "";
        // Bei Releases von GitHub gibt es keinen Projektordner, die Option wäre nur verwirrend
        if (Updater.IsOfficialRelease) AutoUpdateCheck.Visibility = Visibility.Collapsed;

        AlwaysBox.Text = string.Join(", ", s.AlwaysGames);
        NeverBox.Text = string.Join(", ", s.NeverGames);
        NamesBox.Text = string.Join(Environment.NewLine, s.GameNames.Select(kv => $"{kv.Key} = {kv.Value}"));

        SaveText.Text = "";
        _loaded = ToJson(ReadForm());
        UpdateLiveInfo();
    }

    /// <summary>Liest alle Felder in ein neues Einstellungs-Objekt. Profil bleibt wie es ist.</summary>
    private AppSettings ReadForm()
    {
        var old = App.Ctl.Settings;
        // Kopie vom alten Objekt, damit nichts verloren geht, was hier nicht angezeigt wird
        var s = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(old, JsonStore.Options), JsonStore.Options)!;
        s.GameNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        s.ObsPath = ObsPathBox.Text.Trim().Trim('"');
        s.StartObsOnLaunch = StartObsCheck.IsChecked == true;
        s.StartReplayBufferOnLaunch = StartReplayCheck.IsChecked == true;
        s.StopReplayBufferOnExit = StopReplayCheck.IsChecked == true;
        s.CloseObsOnExit = CloseObsCheck.IsChecked == true;
        s.WebSocketPort = int.TryParse(PortBox.Text.Trim(), out var port) && port is > 0 and < 65536 ? port : 4455;
        s.WebSocketPassword = PasswordBox.Password;

        s.ClipFolder = ClipFolderBox.Text.Trim().Trim('"');
        s.SortClipsByGame = SortByGameCheck.IsChecked == true;
        s.ExportFolder = ExportFolderBox.Text.Trim().Trim('"');
        s.FfmpegFolder = FfmpegBox.Text.Trim().Trim('"');

        s.CloudEnabled = CloudCheck.IsChecked == true;
        s.CloudFolder = CloudFolderBox.Text.Trim().Trim('"');
        s.CloudDeleteLocal = CloudDeleteCheck.IsChecked == true;
        // Unlesbare Zahl → lieber den alten Wert behalten, als zu früh zu löschen
        s.CloudKeepDays = int.TryParse(CloudDaysBox.Text.Trim(), out var days) && days is >= 0 and <= 3650 ? days : old.CloudKeepDays;
        s.CloudIncludeOld = CloudOldCheck.IsChecked == true;
        if (s.CloudEnabled && !old.CloudEnabled) s.CloudSince = DateTime.Now;
        s.ProfileSyncEnabled = ProfileSyncCheck.IsChecked == true;

        for (int i = 0; i < 6; i++)
        {
            bool muted = _muteChecks[i].IsChecked == true;
            if (muted != _muteLoaded[i]) s.SetNumberMuted(i, old.GetTrackName(i), muted);
        }
        s.TrackNames = _trackBoxes.Select((tb, i) => string.IsNullOrWhiteSpace(tb.Text) ? $"Spur {i + 1}" : tb.Text.Trim()).ToList();
        s.FirstTrackIsMix = FirstIsMixCheck.IsChecked == true;
        s.AutoTrackNamesFromObs = AutoTrackNamesCheck.IsChecked == true;

        s.ShowOverlay = OverlayCheck.IsChecked == true;
        s.PlaySoundOnSave = SoundCheck.IsChecked == true;
        s.OpenEditorAfterClip = OpenEditorCheck.IsChecked == true;
        s.ScreenshotHotkey = ScreenshotHotkeyBox.Text.Trim();
        s.RecordHotkey = RecordHotkeyBox.Text.Trim();
        s.RecordPauseHotkey = RecordPauseHotkeyBox.Text.Trim();
        s.ClipHotkey = ClipHotkeyBox.Text.Trim();
        s.ReplayHotkey = ReplayHotkeyBox.Text.Trim();
        s.DiscordLimitMB = double.TryParse(DiscordMbBox.Text.Replace(',', '.'), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var mb) && mb >= 1 ? mb : 10;
        s.AutoDiscordAfterClip = AutoDiscordCheck.IsChecked == true;
        s.DiscordRichPresence = DiscordPresenceCheck.IsChecked == true;
        s.DiscordPresenceShowGame = DiscordPresenceGameCheck.IsChecked == true;
        s.DiscordAppId = DiscordAppIdBox.Text.Trim();
        s.DiscordIdleText = DiscordIdleTextBox.Text.Trim();
        DiscordAppIdInfo.Visibility = s.DiscordAppId.Length > 0 && !DiscordPresence.IsValidApplicationId(s.DiscordAppId)
            ? Visibility.Visible : Visibility.Collapsed;
        s.OverlaySeconds = double.TryParse(OverlaySecondsBox.Text.Replace(',', '.'), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var sec) ? Math.Clamp(sec, 1, 30) : 4;

        s.StartWithWindows = AutostartCheck.IsChecked == true;
        s.StartMinimized = StartMinimizedCheck.IsChecked == true;
        s.AutoUpdateFromSource = AutoUpdateCheck.IsChecked == true;
        s.CheckForUpdates = GitHubUpdateCheck.IsChecked == true;

        s.AlwaysGames = SplitList(AlwaysBox.Text);
        s.NeverGames = SplitList(NeverBox.Text);
        foreach (var line in NamesBox.Text.Split('\n'))
        {
            var parts = line.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim() != "" && parts[1].Trim() != "")
                s.GameNames[parts[0].Trim()] = parts[1].Trim();
        }
        return s;
    }

    private static List<string> SplitList(string text) => text
        .Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(x => x.Trim())
        .Where(x => x != "")
        .Select(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? x : x + ".exe")
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private void UpdateLiveInfo()
    {
        var obs = ObsLauncher.FindObs(ObsPathBox.Text.Trim().Trim('"'));
        ObsFoundText.Text = obs != null ? "Gefunden: " + obs : "OBS nicht gefunden – bitte Pfad angeben.";

        var ff = new FFmpegService(() => FfmpegBox.Text.Trim().Trim('"'));
        var ffPath = ff.FindTool("ffmpeg");
        bool ffOk = ffPath != null && ff.FindTool("ffprobe") != null;
        FfmpegInfo.Text = ffOk
            ? "Gefunden: " + Path.GetDirectoryName(ffPath)
            : "FFmpeg nicht gefunden – ohne geht Vorschau, Editor und Export nicht.";
        InstallFfmpegButton.Visibility = ffOk ? Visibility.Collapsed : Visibility.Visible;

        ClipFolderInfo.Text = "Aktuell verwendet: " + App.Ctl.ClipFolder;
        CloudInfo.Text = !App.Ctl.Settings.CloudEnabled ? "Ausgeschaltet."
            : App.Ctl.CloudStatusText is { Length: > 0 } cloud ? cloud : "Wird gleich geprüft …";

        ProfileSyncInfo.Text = !App.Ctl.Settings.ProfileSyncEnabled ? "Ausgeschaltet."
            : App.Ctl.ProfileSyncText is { Length: > 0 } sync ? sync : "Wird gleich abgeglichen …";

        ScreenshotHotkeyInfo.Text = App.Ctl.Hotkeys.Describe(HotkeyAction.Screenshot);
        RecordHotkeyInfo.Text = App.Ctl.Hotkeys.Describe(HotkeyAction.Record);
        RecordPauseHotkeyInfo.Text = App.Ctl.Hotkeys.Describe(HotkeyAction.RecordPause);
        ClipHotkeyInfo.Text = App.Ctl.Hotkeys.Describe(HotkeyAction.Clip);
        ReplayHotkeyInfo.Text = App.Ctl.Hotkeys.Describe(HotkeyAction.Replay);

        CurrentGameText.Text = App.Ctl.CurrentGame != null
            ? $"Gerade erkannt: {App.Ctl.CurrentGame}"
            : "Gerade wird kein Spiel erkannt (ClipTool selbst zählt nie als Spiel).";
    }

    private void OpenDiscordDevPortal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://discord.com/developers/applications") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write("Discord-Seite öffnen: " + ex.Message); }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var old = App.Ctl.Settings;
        var s = ReadForm();
        if (!ConfirmCloud(old, s)) return;
        if (s.ProfileSyncEnabled && !old.ProfileSyncEnabled && !await ConfirmProfileSyncAsync(s.CloudFolder)) return;
        old = App.Ctl.Settings;
        s = KeepNewer(s);
        CloudDaysBox.Text = s.CloudKeepDays.ToString();
        bool reconnect = s.WebSocketPort != old.WebSocketPort || s.WebSocketPassword != old.WebSocketPassword;
        App.Ctl.SaveSettings(s);
        LoadMuteChecks(s);
        _loaded = ToJson(ReadForm());
        SaveText.Text = "Gespeichert ✓";
        UpdateLiveInfo();
        if (reconnect) await App.Ctl.ReconnectAsync();
    }

    /// <summary>Sucht Google Drive und fragt nach, welches Profil gilt, wenn dort schon eines liegt. false = nicht speichern.</summary>
    private static async Task<bool> ConfirmProfileSyncAsync(string cloudFolder)
    {
        var (driveFound, existing) = await App.Ctl.CheckProfileSyncAsync(cloudFolder);
        if (!driveFound)
        {
            Dialog.Show("Kein Google-Drive-Laufwerk gefunden. Installiere „Google Drive für den PC“ und melde dich an.",
                "Mehrere PCs", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        if (existing is not { } e) return true;
        var answer = Dialog.Show($"In deinem Google Drive liegt schon das Profil „{e.ProfileName}“ vom PC „{e.DeviceName}“ " +
                           $"(Stand {e.SavedAt.ToLocalTime():dd.MM.yyyy HH:mm}).\n\n" +
                           "Ja = auf diesem PC übernehmen (Name, Bilder, Design, Hotkeys und die anderen gemeinsamen Einstellungen werden hier ersetzt)\n" +
                           "Nein = die Einstellungen von diesem PC behalten, sie gelten dann überall\n" +
                           "Abbrechen = nicht einschalten\n\nSpielzeiten werden in jedem Fall zusammengezählt.", "Mehrere PCs",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (answer == MessageBoxResult.No) App.Ctl.KeepMineOnProfileJoin();
        return answer is MessageBoxResult.Yes or MessageBoxResult.No;
    }

    /// <summary>Prüft den Google-Drive-Ordner und fragt nach, bevor alte Clips ausgelagert werden. false = nicht speichern.</summary>
    private static bool ConfirmCloud(AppSettings old, AppSettings s)
    {
        if (!s.CloudEnabled) return true;
        var clipFolder = s.ClipFolder != "" ? s.ClipFolder : App.Ctl.ClipFolder;
        if (CloudSync.CheckFolder(s.CloudFolder, clipFolder) is { } problem)
        {
            Dialog.Show(problem, "Google Drive", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!s.CloudIncludeOld || (old.CloudEnabled && old.CloudIncludeOld)) return true;
        var after = s.CloudDeleteLocal
            ? $"Sobald ein Clip sicher hochgeladen ist und älter als {s.CloudKeepDays} Tage ist, wird er vom PC gelöscht, ohne Papierkorb."
            : "Auf dem PC bleiben sie auch.";
        return Dialog.Show($"Wirklich auch alle alten Clips zu Google Drive hochladen?\n\n{after}\n\n" +
                           "Prüf vorher, ob dein Google-Speicher dafür reicht.", "Google Drive",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    // Beim Einschalten den Ordner gleich selbst suchen
    private void CloudCheck_Click(object sender, RoutedEventArgs e)
    {
        if (CloudCheck.IsChecked == true && CloudFolderBox.Text.Trim() == "") FindCloudFolder();
    }

    private void FindCloudFolder_Click(object sender, RoutedEventArgs e) => FindCloudFolder();

    private void FindCloudFolder()
    {
        if (GoogleDrive.FindFolder() is { } folder) CloudFolderBox.Text = folder;
        else Dialog.Show("Kein Google-Drive-Laufwerk gefunden. Installiere „Google Drive für den PC“, melde dich an und wähl dort „Dateien streamen“.",
            "Google Drive", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Revert_Click(object sender, RoutedEventArgs e) => LoadFrom(App.Ctl.Settings);

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        ConnectionText.Text = "Teste …";
        if (!ObsLauncher.IsRunning())
        {
            ConnectionText.Text = "OBS ist nicht offen.";
            return;
        }
        int port = int.TryParse(PortBox.Text.Trim(), out var p) ? p : 4455;
        using var test = new ObsWebSocketClient();
        try
        {
            await test.ConnectAsync(port, PasswordBox.Password);
            var version = await test.GetObsVersionAsync();
            string replay;
            try { replay = await test.GetReplayBufferActiveAsync() ? "Replay-Puffer läuft" : "Replay-Puffer ist aus"; }
            catch (ObsException ex) { replay = ex.Message; }
            ConnectionText.Text = $"✓ Verbunden mit OBS {version}. {replay}. Speichern nicht vergessen.";
        }
        catch (Exception ex)
        {
            ConnectionText.Text = ex is ObsException
                ? "✗ " + ex.Message
                : "✗ Keine Verbindung. Ist der WebSocket-Server in OBS aktiviert und der Port richtig?";
        }
    }

    private KeyCapture? _keyCapture;

    // Solange man im Feld ist: eigene Hotkeys loslassen und die Tasten abfangen, bevor OBS sie sieht
    private void HotkeyBox_GotFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox box) return;
        App.Ctl.Hotkeys.Suspend();
        _keyCapture?.Dispose();
        _keyCapture = new KeyCapture(box, (mods, key) => SetHotkey(box, mods, key), () => LeaveHotkeyBox(box));
    }

    private void HotkeyBox_LostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        _keyCapture?.Dispose();
        _keyCapture = null;
        App.Ctl.Hotkeys.Apply();
        UpdateLiveInfo();
    }

    /// <summary>Kommt nur dran, wenn das Abfangen nicht ging (sonst sieht das Feld die Taste gar nicht).</summary>
    private void HotkeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        var mods = System.Windows.Input.Keyboard.Modifiers;
        if (sender is not TextBox box || KeyCapture.IsPassThrough(mods, key)) return;
        e.Handled = true;
        SetHotkey(box, mods, key);
    }

    /// <summary>Taste ins Feld schreiben und gleich speichern.</summary>
    private void SetHotkey(TextBox box, System.Windows.Input.ModifierKeys mods, System.Windows.Input.Key key)
    {
        bool clear = key is System.Windows.Input.Key.Delete or System.Windows.Input.Key.Back or System.Windows.Input.Key.Escape;
        box.Text = clear ? "" : HotkeyManager.Format(mods, key);

        var s = App.Ctl.Settings;
        s.ScreenshotHotkey = ScreenshotHotkeyBox.Text;
        s.RecordHotkey = RecordHotkeyBox.Text;
        s.RecordPauseHotkey = RecordPauseHotkeyBox.Text;
        s.ClipHotkey = ClipHotkeyBox.Text;
        s.ReplayHotkey = ReplayHotkeyBox.Text;
        App.Ctl.SaveHotkeys();
        SaveText.Text = clear ? "Taste entfernt ✓" : "Taste gespeichert ✓";
    }

    /// <summary>Nach dem Loslassen das Feld verlassen, damit die neue Taste sofort funktioniert.</summary>
    private static void LeaveHotkeyBox(TextBox box)
    {
        if (!box.IsKeyboardFocused) return;
        // Auch den gemerkten Fokus löschen, sonst springt er beim nächsten Fensterwechsel wieder ins Feld
        System.Windows.Input.FocusManager.SetFocusedElement(System.Windows.Input.FocusManager.GetFocusScope(box), null);
        System.Windows.Input.Keyboard.ClearFocus();
    }

    private async void TrackNamesFromObs_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Ctl.Obs.IsConnected)
        {
            TrackNamesInfo.Text = "OBS ist nicht verbunden.";
            return;
        }
        TrackNamesInfo.Text = "Hole Namen …";
        var names = await App.Ctl.RefreshTrackNamesAsync(force: true);
        if (names == null) { TrackNamesInfo.Text = "Ging nicht, siehe Log."; return; }
        for (int i = 0; i < 6 && i < names.Count; i++) _trackBoxes[i].Text = names[i];
        TrackNamesInfo.Text = "Übernommen ✓";
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        => await ((App)Application.Current).CheckForUpdateAsync(manual: true);

    private void InstallFfmpeg_Click(object sender, RoutedEventArgs e) => App.InstallFfmpeg();

    private async void TestScreenshot_Click(object sender, RoutedEventArgs e) => await App.Ctl.TakeScreenshotAsync();

    private void TestOverlay_Click(object sender, RoutedEventArgs e)
        => ((App)Application.Current).ShowOverlay("Clip gespeichert", App.Ctl.CurrentGame ?? "Test-Popup");

    private void BrowseObs_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "obs64.exe auswählen", Filter = "OBS|obs64.exe|Programme|*.exe" };
        if (dlg.ShowDialog() == true) { ObsPathBox.Text = dlg.FileName; UpdateLiveInfo(); }
    }

    private async void SortExisting_Click(object sender, RoutedEventArgs e)
    {
        var root = App.Ctl.ClipFolder;
        SortExistingInfo.Text = "Sortiere …";
        var (moved, failed) = await Task.Run(() => App.Ctl.Library.SortIntoGameFolders(root));
        SortExistingInfo.Text = moved == 0 && failed == 0
            ? "Nichts zu sortieren (bei alten Clips ohne erkanntes Spiel weiss ClipTool den Ordner nicht)."
            : $"{moved} Clips einsortiert." + (failed > 0 ? $" {failed} gingen nicht (gerade offen?)." : "");
        if (moved > 0) App.Ctl.NotifyClipsChanged();
    }

    private void BrowseClipFolder_Click(object sender, RoutedEventArgs e) => PickFolder(ClipFolderBox, "Clip-Ordner wählen");
    private void BrowseCloudFolder_Click(object sender, RoutedEventArgs e) => PickFolder(CloudFolderBox, "Ordner im Google-Drive-Laufwerk wählen");
    private void BrowseExportFolder_Click(object sender, RoutedEventArgs e) => PickFolder(ExportFolderBox, "Export-Ordner wählen");
    private void BrowseFfmpeg_Click(object sender, RoutedEventArgs e) { PickFolder(FfmpegBox, "Ordner mit ffmpeg.exe wählen"); UpdateLiveInfo(); }

    private static void PickFolder(TextBox target, string title)
    {
        var dlg = new OpenFolderDialog { Title = title };
        if (Directory.Exists(target.Text)) dlg.InitialDirectory = target.Text;
        if (dlg.ShowDialog() == true) target.Text = dlg.FolderName;
    }
}
