namespace ClipTool.Core;

/// <summary>
/// Alle Einstellungen. Werden als settings.json in %AppData%\ClipTool gespeichert.
/// </summary>
public class AppSettings
{
    // ---------- OBS ----------
    /// <summary>Pfad zu obs64.exe. Leer = automatisch suchen.</summary>
    public string ObsPath { get; set; } = "";
    public bool StartObsOnLaunch { get; set; } = true;
    public bool StartReplayBufferOnLaunch { get; set; } = true;
    public bool StopReplayBufferOnExit { get; set; } = false;
    /// <summary>OBS mitschliessen, wenn ClipTool ganz beendet wird (nicht beim Neustart oder Update).</summary>
    public bool CloseObsOnExit { get; set; } = true;
    public int WebSocketPort { get; set; } = 4455;
    public string WebSocketPassword { get; set; } = "";

    // ---------- Ordner ----------
    /// <summary>Wo die Clips liegen. Leer = den Aufnahmeordner von OBS nehmen.</summary>
    public string ClipFolder { get; set; } = "";
    /// <summary>Neue Clips in einen Unterordner pro Spiel verschieben (z.B. Clips\Valorant\).</summary>
    public bool SortClipsByGame { get; set; } = true;
    /// <summary>Wohin exportiert wird. Leer = Unterordner "Exportiert" im Clip-Ordner.</summary>
    public string ExportFolder { get; set; } = "";
    /// <summary>Ordner mit ffmpeg.exe und ffprobe.exe. Leer = automatisch suchen.</summary>
    public string FfmpegFolder { get; set; } = "";

    // ---------- Google Drive ----------
    /// <summary>Neue Clips in den Google-Drive-Ordner kopieren (Google Drive für den PC lädt sie hoch).</summary>
    public bool CloudEnabled { get; set; } = false;
    /// <summary>Ordner im Google-Drive-Laufwerk, z. B. „G:\Meine Ablage\ClipTool“.</summary>
    public string CloudFolder { get; set; } = "";
    /// <summary>Hochgeladene Clips nach CloudKeepDays Tagen vom PC löschen.</summary>
    public bool CloudDeleteLocal { get; set; } = true;
    public int CloudKeepDays { get; set; } = 7;
    /// <summary>Nur Clips ab diesem Zeitpunkt (= als es eingeschaltet wurde).</summary>
    public DateTime? CloudSince { get; set; }
    /// <summary>Auch die Clips von vorher auslagern.</summary>
    public bool CloudIncludeOld { get; set; } = false;

    /// <summary>Der Ordner „Geteilt“ wurde bei Google schon für alle mit dem Link freigegeben (sagt der Nutzer).</summary>
    public bool CloudShareReady { get; set; } = false;
    /// <summary>Profil, Einstellungen und Spielzeit mit den anderen PCs abgleichen (siehe ProfileSync).</summary>
    public bool ProfileSyncEnabled { get; set; } = false;

    // ---------- Spuren ----------
    /// <summary>Namen der Tonspuren 1–6, so wie du sie in OBS zugeteilt hast.</summary>
    public List<string> TrackNames { get; set; } = new() { "Mix (alles)", "Spiel", "Discord", "Spotify", "Mikrofon", "Spur 6" };
    /// <summary>Spurnamen beim Verbinden automatisch aus OBS holen.</summary>
    public bool AutoTrackNamesFromObs { get; set; } = true;
    /// <summary>Spur 1 ist der Gesamtmix → im Editor standardmässig stumm, sonst wäre alles doppelt.</summary>
    public bool FirstTrackIsMix { get; set; } = true;
    /// <summary>Namen der Spuren, die im Editor beim Öffnen immer stumm sind (z.B. "Spotify").</summary>
    public List<string> MutedTracks { get; set; } = new();
    /// <summary>
    /// Spuren (1–6), die im Editor beim Öffnen immer stumm sind, egal wie sie gerade heissen.
    /// Gehört wie die Spurnamen zu diesem PC und wird nicht abgeglichen.
    /// </summary>
    public List<int> MutedTrackNumbers { get; set; } = new();

    // ---------- Popup / nach dem Clippen ----------
    public bool ShowOverlay { get; set; } = true;
    public double OverlaySeconds { get; set; } = 4;
    /// <summary>Kurzer "Pling", wenn ein Clip gespeichert wurde.</summary>
    public bool PlaySoundOnSave { get; set; } = true;
    /// <summary>Editor nach dem Clippen automatisch (im Hintergrund) öffnen.</summary>
    public bool OpenEditorAfterClip { get; set; } = false;

    // ---------- Screenshot ----------
    /// <summary>Tastenkombination für Screenshots, z.B. "F9" oder "Ctrl+Shift+S". Leer = aus.</summary>
    public string ScreenshotHotkey { get; set; } = "F9";

    // ---------- Clip ----------
    /// <summary>
    /// Tastenkombination, um einen Clip zu speichern, z.B. "F8". Leer = aus.
    /// Liegt dieselbe Taste schon in OBS auf „Wiederholung speichern“, macht es nur OBS.
    /// </summary>
    public string ClipHotkey { get; set; } = "";
    /// <summary>Tastenkombination, um den Replay-Puffer zu starten/stoppen. Leer = aus.</summary>
    public string ReplayHotkey { get; set; } = "";

    // ---------- Aufnahme ----------
    /// <summary>Tastenkombination, um eine normale Aufnahme zu starten/stoppen, z.B. "F10". Leer = aus.</summary>
    public string RecordHotkey { get; set; } = "";
    /// <summary>Tastenkombination, um die laufende Aufnahme zu pausieren/fortzusetzen. Leer = aus.</summary>
    public string RecordPauseHotkey { get; set; } = "";

    // ---------- Discord ----------
    /// <summary>Upload-Limit von Discord in MB (ohne Nitro aktuell 10 MB).</summary>
    public double DiscordLimitMB { get; set; } = 10;
    /// <summary>Nach jedem Clip automatisch eine Discord-Version machen und in die Zwischenablage legen.</summary>
    public bool AutoDiscordAfterClip { get; set; } = false;
    /// <summary>In Discord anzeigen, was ClipTool gerade macht („Rich Presence“, nur lokal über die Discord-App).</summary>
    public bool DiscordRichPresence { get; set; } = true;
    /// <summary>Dabei auch den Namen vom Spiel zeigen.</summary>
    public bool DiscordPresenceShowGame { get; set; } = true;
    /// <summary>
    /// Eigene Discord-Application-ID (eigene Discord-App mit eigenem Namen und Bild).
    /// Leer = die normale ClipTool-App.
    /// </summary>
    public string DiscordAppId { get; set; } = "";
    /// <summary>Eigener Text in Discord, wenn gerade kein Spiel offen ist (leer = Standardtext).</summary>
    public string DiscordIdleText { get; set; } = "";

    // ---------- Logo / Wasserzeichen ----------
    /// <summary>Eigenes Logo auf exportierte Videos legen (standardmässig aus).</summary>
    public bool WatermarkEnabled { get; set; } = false;
    /// <summary>Dateiname vom Logo in %AppData%\ClipTool (leer = keins gewählt).</summary>
    public string WatermarkFile { get; set; } = "";
    public WatermarkCorner WatermarkCorner { get; set; } = WatermarkCorner.BottomRight;
    /// <summary>Breite vom Logo in Prozent der Videobreite.</summary>
    public double WatermarkSizePercent { get; set; } = 15;
    /// <summary>Deckkraft in Prozent (100 = gar nicht durchsichtig).</summary>
    public double WatermarkOpacityPercent { get; set; } = 85;

    public string? WatermarkPath => string.IsNullOrEmpty(WatermarkFile) ? null : Path.Combine(AppPaths.DataDir, WatermarkFile);

    // ---------- Editor: Format ----------
    /// <summary>Zuschneiden oder ganzes Bild mit unscharfem Rand.</summary>
    public FillMode EditorFill { get; set; } = FillMode.Crop;

    // ---------- Editor: Speichern ----------
    /// <summary>Beim „Speichern …“ die Tonspuren getrennt lassen (sonst alles zu einer Spur mischen).</summary>
    public bool SaveKeepTracks { get; set; } = true;

    // ---------- GIF ----------
    /// <summary>Höhe von GIFs in Pixeln (bei Hochformat die Breite). Kleiner = kleinere Datei.</summary>
    public int GifHeight { get; set; } = 480;
    /// <summary>Bilder pro Sekunde in GIFs.</summary>
    public int GifFps { get; set; } = 15;

    // ---------- Windows ----------
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimized { get; set; } = false;
    /// <summary>Beim Start auf GitHub nach einer neuen Version schauen.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Version, die man mit "Überspringen" weggeklickt hat.</summary>
    public string SkippedVersion { get; set; } = "";
    /// <summary>Wurde schon einmal gefragt, ob FFmpeg installiert werden soll?</summary>
    public bool FfmpegPromptShown { get; set; } = false;
    /// <summary>Beim Start neu bauen, wenn der Projektordner neuere Dateien hat.</summary>
    public bool AutoUpdateFromSource { get; set; } = true;

    // ---------- Spielerkennung ----------
    /// <summary>Programme (z.B. "RobloxPlayerBeta.exe"), die immer als Spiel zählen.</summary>
    public List<string> AlwaysGames { get; set; } = new();
    /// <summary>Programme, die nie als Spiel zählen.</summary>
    public List<string> NeverGames { get; set; } = new();
    /// <summary>Eigene Namen: exe → Anzeigename, z.B. "javaw.exe" → "Minecraft".</summary>
    public Dictionary<string, string> GameNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // ---------- Profil ----------
    public UserProfile Profile { get; set; } = new();

    public string GetTrackName(int index)
        => index >= 0 && index < TrackNames.Count && !string.IsNullOrWhiteSpace(TrackNames[index])
            ? TrackNames[index]
            : $"Spur {index + 1}";

    /// <summary>Soll diese Spur (index ab 0) beim Öffnen stumm sein, wegen ihrer Nummer oder wegen ihres Namens?</summary>
    public bool IsAlwaysMuted(int index, string name)
        => MutedTrackNumbers.Contains(index + 1) || MutedTracks.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Spur nach Nummer immer stumm (für die Einstellungen). Aus gilt auch für den Namen, sonst bliebe sie stumm.</summary>
    public void SetNumberMuted(int index, string name, bool muted)
    {
        ClearAlwaysMuted(index, name);
        if (muted) MutedTrackNumbers = MutedTrackNumbers.Append(index + 1).Order().ToList();
    }

    /// <summary>Alle Spuren mit diesem Namen immer stumm (für den Editor). Aus gilt auch für die Nummer.</summary>
    public void SetNameMuted(int index, string name, bool muted)
    {
        ClearAlwaysMuted(index, name);
        if (muted) MutedTracks.Add(name);
    }

    private void ClearAlwaysMuted(int index, string name)
    {
        MutedTrackNumbers.RemoveAll(n => n == index + 1);
        MutedTracks.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
    }

    public static AppSettings Load()
    {
        var s = JsonStore.Load<AppSettings>(AppPaths.SettingsFile);
        // Dictionary nach dem Laden wieder ohne Gross/Klein-Unterschied
        s.GameNames = new Dictionary<string, string>(s.GameNames ?? new(), StringComparer.OrdinalIgnoreCase);
        s.TrackNames ??= new();
        while (s.TrackNames.Count < 6) s.TrackNames.Add($"Spur {s.TrackNames.Count + 1}");
        s.MutedTracks ??= new();
        s.MutedTrackNumbers ??= new();
        s.AlwaysGames ??= new();
        s.NeverGames ??= new();
        s.Profile ??= new();
        return s;
    }

    public void Save() => JsonStore.Save(AppPaths.SettingsFile, this);
}

/// <summary>Lokales Profil (kein Konto; nur mit eingeschaltetem Abgleich auch in deinem Google Drive).</summary>
public class UserProfile
{
    public string Name { get; set; } = Environment.UserName;
    /// <summary>Dateiname des Profilbilds in %AppData%\ClipTool (leer = Initiale anzeigen).</summary>
    public string AvatarFile { get; set; } = "";
    /// <summary>Akzentfarbe als Hex, z.B. "#7C5CFF".</summary>
    public string AccentColor { get; set; } = "#7C5CFF";
    /// <summary>Farbschema: Id aus ThemePalette.Presets oder "custom" für eine eigene Hintergrundfarbe.</summary>
    public string Theme { get; set; } = ThemePalette.DefaultId;
    /// <summary>Eigene Hintergrundfarbe als Hex, gilt nur beim Schema "custom".</summary>
    public string CustomBackground { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    /// <summary>Eigener Name für die App (Fenstertitel, Tray, Popups). Leer = "ClipTool".</summary>
    public string AppName { get; set; } = "";
    /// <summary>Dateiname des eigenen App-Bilds in %AppData%\ClipTool (leer = normales ClipTool-Symbol).</summary>
    public string AppIconFile { get; set; } = "";
    /// <summary>Verknüpfung mit dem App-Namen im Startmenü (so findet die Windows-Suche die App unter dem eigenen Namen).</summary>
    public bool StartMenuShortcut { get; set; }
    /// <summary>Verknüpfung mit dem App-Namen auf dem Desktop.</summary>
    public bool DesktopShortcut { get; set; }
    /// <summary>Name der zuletzt angelegten Verknüpfung (ohne ".lnk"), damit sie beim Umbenennen ersetzt wird.</summary>
    public string ShortcutName { get; set; } = "";

    public string? AvatarPath => string.IsNullOrEmpty(AvatarFile) ? null : Path.Combine(AppPaths.DataDir, AvatarFile);
    public string? AppIconPath => string.IsNullOrEmpty(AppIconFile) ? null : Path.Combine(AppPaths.DataDir, AppIconFile);

    public const string DefaultAppName = "ClipTool";
    /// <summary>Höchstens so viele Zeichen (Windows schneidet den Tray-Text sonst ab).</summary>
    public const int MaxAppNameLength = 30;

    /// <summary>Der Name, der überall angezeigt wird: eigener Name oder "ClipTool".</summary>
    public string DisplayAppName => CleanAppName(AppName) is { Length: > 0 } n ? n : DefaultAppName;

    /// <summary>Leerzeichen/Zeilenumbrüche weg und auf die maximale Länge kürzen.</summary>
    public static string CleanAppName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var n = string.Join(" ", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return n.Length > MaxAppNameLength ? n[..MaxAppNameLength].TrimEnd() : n;
    }
}
