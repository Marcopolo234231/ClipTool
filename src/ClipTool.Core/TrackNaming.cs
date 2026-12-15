namespace ClipTool.Core;

/// <summary>Eine Audio-Quelle in OBS und auf welchen Spuren (1–6) sie liegt.</summary>
public record ObsAudioSource(string Name, string Kind, string? WindowSetting, bool[] Tracks);

/// <summary>
/// Macht aus den OBS-Quellen schöne Spurnamen, z.B. "Application Audio Capture 2" mit Discord.exe → "Discord".
/// </summary>
public static class TrackNaming
{
    private static readonly Dictionary<string, string> KnownApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["discord"] = "Discord", ["discordptb"] = "Discord", ["discordcanary"] = "Discord",
        ["spotify"] = "Spotify", ["brave"] = "Brave", ["chrome"] = "Chrome", ["msedge"] = "Edge",
        ["firefox"] = "Firefox", ["opera"] = "Opera", ["opera_gx"] = "Opera GX", ["vivaldi"] = "Vivaldi",
        ["robloxplayerbeta"] = "Roblox", ["javaw"] = "Minecraft", ["minecraft.windows"] = "Minecraft",
        ["cs2"] = "CS2", ["valorant-win64-shipping"] = "Valorant", ["fortniteclient-win64-shipping"] = "Fortnite",
        ["r5apex"] = "Apex Legends", ["r5apex_dx12"] = "Apex Legends", ["gta5"] = "GTA V", ["gta5_enhanced"] = "GTA V",
        ["rocketleague"] = "Rocket League", ["league of legends"] = "League of Legends", ["overwatch"] = "Overwatch",
        ["eldenring"] = "Elden Ring", ["cod"] = "Call of Duty", ["rainbowsix"] = "Rainbow Six", ["rainbowsix_be"] = "Rainbow Six",
        ["projectzomboid64"] = "Project Zomboid", ["terraria"] = "Terraria", ["secretneighbor"] = "Secret Neighbor",
        ["teamspeak"] = "TeamSpeak", ["ts3client_win64"] = "TeamSpeak", ["ms-teams"] = "Teams", ["teams"] = "Teams",
        ["whatsapp"] = "WhatsApp", ["vlc"] = "VLC", ["steam"] = "Steam", ["steamwebhelper"] = "Steam",
        ["ytmdesktop"] = "YouTube Music", ["applemusic"] = "Apple Music", ["xboxpcapp"] = "Xbox App",
    };

    /// <summary>"RobloxPlayerBeta.exe" → "Roblox", "MyGame-Win64-Shipping.exe" → "MyGame".</summary>
    public static string PrettyExe(string exe)
    {
        var name = Path.GetFileNameWithoutExtension(exe.Trim());
        if (KnownApps.TryGetValue(name, out var known)) return known;
        foreach (var cut in new[] { "-Win64-Shipping", "-WinGDK-Shipping", "_x64", "_dx12", "_dx11", "_BE", "_EAC" })
            if (name.EndsWith(cut, StringComparison.OrdinalIgnoreCase)) name = name[..^cut.Length];
        if (name.Length > 0 && char.IsLower(name[0])) name = char.ToUpper(name[0]) + name[1..];
        return name;
    }

    /// <summary>Ist das ein Name, den OBS automatisch vergibt (und nicht einer, den man selbst gewählt hat)?</summary>
    private static bool IsDefaultName(string n)
    {
        var l = n.ToLowerInvariant();
        return l.Contains("capture") || l.Contains("aufnahme") || l.Contains("(beta)") || l.Contains("audio") ||
               l.Contains("mikrofon/aux") || l.Contains("mic/aux") || l.Contains("desktop");
    }

    /// <summary>Schöner Name für eine einzelne Quelle.</summary>
    public static string PrettySource(ObsAudioSource s)
    {
        // Selbst gewählte Namen (z.B. "Discord Call") so lassen
        if (!IsDefaultName(s.Name) && !string.IsNullOrWhiteSpace(s.Name)) return s.Name.Trim();

        switch (s.Kind)
        {
            case "wasapi_input_capture":
            case "coreaudio_input_capture":
                return "Mikrofon";
            case "wasapi_output_capture":
                return "Desktop";
            case "game_capture":
                return ExeFromWindow(s.WindowSetting) is { } g ? PrettyExe(g) : "Spiel";
            case "wasapi_process_output_capture":
            case "window_capture":
                if (ExeFromWindow(s.WindowSetting) is { } exe) return PrettyExe(exe);
                break;
        }

        // Notlösung: OBS-Name aufräumen
        var cleaned = s.Name.Replace("(BETA)", "").Replace("Application Audio Capture", "App")
            .Replace("Anwendungsaudioaufnahme", "App").Trim();
        return cleaned == "" ? "Quelle" : cleaned;
    }

    /// <summary>OBS speichert das Fenster als "Titel:Klasse:programm.exe" (Doppelpunkte im Titel als #3A).</summary>
    public static string? ExeFromWindow(string? window)
    {
        if (string.IsNullOrWhiteSpace(window)) return null;
        var parts = window.Split(':');
        var exe = parts[^1].Trim();
        return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : null;
    }

    /// <summary>
    /// Ist Spur 1 ein Gesamtmix? Ja, wenn jede Quelle, die auf einer anderen Spur (2–6) liegt,
    /// auch auf Spur 1 liegt. Dann wäre der Ton doppelt, wenn man Spur 1 und die anderen zusammen hört.
    /// Liegt nur eine Quelle auf Spur 1 oder fehlt eine, ist Spur 1 eine normale Spur.
    /// </summary>
    public static bool IsFirstTrackMix(IReadOnlyList<ObsAudioSource> sources)
    {
        bool On(ObsAudioSource s, int t) => t < s.Tracks.Length && s.Tracks[t];
        var onFirst = sources.Where(s => On(s, 0)).ToList();
        var onOthers = sources.Where(s => s.Tracks.Skip(1).Any(t => t)).ToList();
        if (onFirst.Count < 2 || onOthers.Count == 0) return false;
        return onOthers.All(s => On(s, 0));
    }

    /// <summary>Spurnamen 1–6 aus den OBS-Quellen bauen.</summary>
    public static List<string> Build(IReadOnlyList<ObsAudioSource> sources, int trackCount = 6)
    {
        var names = new List<string>();
        var total = sources.Count(s => s.Tracks.Any(t => t));
        for (int t = 0; t < trackCount; t++)
        {
            var onTrack = sources.Where(s => t < s.Tracks.Length && s.Tracks[t]).ToList();
            if (onTrack.Count == 0) { names.Add($"Spur {t + 1}"); continue; }

            // Alle (mind. 3) Quellen auf einer Spur → das ist der Gesamtmix
            if (onTrack.Count >= 3 && onTrack.Count == total) { names.Add("Mix (alles)"); continue; }

            var pretty = onTrack.Select(PrettySource).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            names.Add(pretty.Count switch
            {
                1 => pretty[0],
                2 => $"{pretty[0]} + {pretty[1]}",
                _ => $"{pretty[0]} + {pretty.Count - 1} weitere",
            });
        }
        return names;
    }
}
