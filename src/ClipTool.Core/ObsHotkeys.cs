using System.Text;
using System.Text.Json;

namespace ClipTool.Core;

/// <summary>Zusatztasten einer Tastenkombination.</summary>
[Flags]
public enum HotkeyModifiers { None = 0, Shift = 1, Control = 2, Alt = 4, Windows = 8 }

/// <summary>Eine Taste, die in OBS auf einer Funktion liegt (als Windows-Tastencode).</summary>
public sealed record ObsKeyBinding(int VirtualKey, HotkeyModifiers Modifiers);

/// <summary>
/// Die Hotkeys aus dem OBS-Profil (basic.ini, Abschnitt [Hotkeys]).
/// Über den WebSocket verrät OBS nur die Namen der Hotkeys, nicht die Tasten. Darum wird die Datei gelesen (nie geändert).
/// </summary>
public sealed class ObsHotkeys
{
    public const string SaveReplay = "ReplayBuffer.Save";
    public const string StartReplay = "OBSBasic.StartReplayBuffer";
    public const string StopReplay = "OBSBasic.StopReplayBuffer";
    public const string StartRecord = "OBSBasic.StartRecording";
    public const string StopRecord = "OBSBasic.StopRecording";
    public const string PauseRecord = "OBSBasic.PauseRecording";
    public const string UnpauseRecord = "OBSBasic.UnpauseRecording";

    private readonly Dictionary<string, List<ObsKeyBinding>> _bindings = new();

    /// <summary>Welche der genannten OBS-Funktionen lösen aus, wenn man diese Tasten drückt?</summary>
    public List<string> FindConflicts(int virtualKey, HotkeyModifiers modifiers, IEnumerable<string> names)
        // OBS löst auch aus, wenn mehr Zusatztasten gedrückt sind als eingestellt (F8 reagiert auch auf Strg+F8)
        => names.Where(n => _bindings.TryGetValue(n, out var list) &&
                            list.Any(b => b.VirtualKey == virtualKey && (b.Modifiers & modifiers) == b.Modifiers))
                .ToList();

    public static ObsHotkeys Parse(string ini)
    {
        var result = new ObsHotkeys();
        foreach (var (key, value) in ReadSection(ini, "Hotkeys"))
        {
            try
            {
                using var doc = JsonDocument.Parse(Unescape(value));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                    // Normale Hotkeys: {"bindings":[…]}, Replay-Puffer: {"ReplayBuffer.Save":[…]}
                    var name = prop.Name == "bindings" ? key : prop.Name;
                    result._bindings[name] = prop.Value.EnumerateArray().Select(ReadBinding).OfType<ObsKeyBinding>().ToList();
                }
            }
            catch (JsonException) { } // kaputter Eintrag → die anderen trotzdem nehmen
        }
        return result;
    }

    private static ObsKeyBinding? ReadBinding(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("key", out var k) || k.ValueKind != JsonValueKind.String)
            return null;
        if (ToVirtualKey(k.GetString()!) is not { } vk) return null;
        bool Has(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        var mods = HotkeyModifiers.None;
        if (Has("shift")) mods |= HotkeyModifiers.Shift;
        if (Has("control")) mods |= HotkeyModifiers.Control;
        if (Has("alt")) mods |= HotkeyModifiers.Alt;
        if (Has("command")) mods |= HotkeyModifiers.Windows;
        return new ObsKeyBinding(vk, mods);
    }

    /// <summary>OBS-Tastenname (z.B. "OBS_KEY_F8") → Windows-Tastencode. Null = kennt ClipTool nicht.</summary>
    public static int? ToVirtualKey(string obsKey)
    {
        const string prefix = "OBS_KEY_";
        if (!obsKey.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var n = obsKey[prefix.Length..];
        if (n.Length == 1 && (char.IsAsciiLetterUpper(n[0]) || char.IsAsciiDigit(n[0]))) return n[0];
        if (n.Length is 2 or 3 && n[0] == 'F' && int.TryParse(n[1..], out var f) && f is >= 1 and <= 24) return 0x70 + f - 1;
        if (n.Length == 4 && n.StartsWith("NUM", StringComparison.Ordinal) && char.IsAsciiDigit(n[3])) return 0x60 + n[3] - '0';
        return SpecialKeys.TryGetValue(n, out var vk) ? vk : null;
    }

    private static readonly Dictionary<string, int> SpecialKeys = new()
    {
        ["BACKSPACE"] = 0x08, ["TAB"] = 0x09, ["CLEAR"] = 0x0C, ["RETURN"] = 0x0D, ["PAUSE"] = 0x13,
        ["CAPSLOCK"] = 0x14, ["ESCAPE"] = 0x1B, ["SPACE"] = 0x20, ["PAGEUP"] = 0x21, ["PAGEDOWN"] = 0x22,
        ["END"] = 0x23, ["HOME"] = 0x24, ["LEFT"] = 0x25, ["UP"] = 0x26, ["RIGHT"] = 0x27, ["DOWN"] = 0x28,
        ["PRINT"] = 0x2C, ["INSERT"] = 0x2D, ["DELETE"] = 0x2E, ["VK_APPS"] = 0x5D,
        ["NUMASTERISK"] = 0x6A, ["NUMPLUS"] = 0x6B, ["VK_SEPARATOR"] = 0x6C, ["NUMMINUS"] = 0x6D,
        ["NUMPERIOD"] = 0x6E, ["NUMSLASH"] = 0x6F, ["NUMLOCK"] = 0x90, ["SCROLLLOCK"] = 0x91,
        ["VK_BROWSER_BACK"] = 0xA6, ["VK_BROWSER_FORWARD"] = 0xA7, ["VK_BROWSER_REFRESH"] = 0xA8,
        ["VK_BROWSER_STOP"] = 0xA9, ["VK_BROWSER_SEARCH"] = 0xAA, ["VK_BROWSER_FAVORITES"] = 0xAB, ["VK_BROWSER_HOME"] = 0xAC,
        ["VK_VOLUME_MUTE"] = 0xAD, ["VK_VOLUME_DOWN"] = 0xAE, ["VK_VOLUME_UP"] = 0xAF,
        ["VK_MEDIA_NEXT_TRACK"] = 0xB0, ["VK_MEDIA_PREV_TRACK"] = 0xB1, ["VK_MEDIA_STOP"] = 0xB2, ["VK_MEDIA_PLAY_PAUSE"] = 0xB3,
        ["SEMICOLON"] = 0xBA, ["PLUS"] = 0xBB, ["COMMA"] = 0xBC, ["MINUS"] = 0xBD, ["PERIOD"] = 0xBE, ["SLASH"] = 0xBF,
        ["ASCIITILDE"] = 0xC0, ["BRACKETLEFT"] = 0xDB, ["BACKSLASH"] = 0xDC, ["BRACKETRIGHT"] = 0xDD,
        ["APOSTROPHE"] = 0xDE, ["BACKSLASH_RT102"] = 0xE2,
    };

    // ---------- Datei finden ----------

    /// <summary>Die basic.ini vom OBS-Profil mit diesem Namen, oder null.</summary>
    public static string? FindProfileFile(string profileName, IEnumerable<string> profileFolders)
    {
        foreach (var folder in profileFolders)
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var dir in Directory.GetDirectories(folder))
            {
                var file = Path.Combine(dir, "basic.ini");
                if (!File.Exists(file)) continue;
                var name = ReadSection(File.ReadAllText(file), "General")
                    .Where(x => x.Key == "Name").Select(x => Unescape(x.Value)).FirstOrDefault() ?? Path.GetFileName(dir);
                if (name == profileName) return file;
            }
        }
        return null;
    }

    /// <summary>Wo OBS seine Profile ablegt: portables OBS neben der obs64.exe, sonst %AppData%.</summary>
    public static List<string> ProfileFolders(string appData, string? obsExe)
    {
        var result = new List<string>();
        var roots = new List<string>();

        // <OBS>\bin\64bit\obs64.exe → <OBS>
        var obsDir = obsExe == null ? null : Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(obsExe)));
        if (!string.IsNullOrEmpty(obsDir) &&
            new[] { "portable_mode", "obs_portable_mode", "portable_mode.txt", "obs_portable_mode.txt" }
                .Any(f => File.Exists(Path.Combine(obsDir, f))))
            roots.Add(Path.Combine(obsDir, "config"));
        roots.Add(appData);

        foreach (var root in roots)
        {
            // Neuere OBS-Versionen können die Profile an einen anderen Ort legen
            var global = Path.Combine(root, "obs-studio", "global.ini");
            if (File.Exists(global))
                result.AddRange(ReadSection(File.ReadAllText(global), "Locations")
                    .Where(x => x.Key == "Profiles" && x.Value != "")
                    .Select(x => Path.Combine(Unescape(x.Value), "obs-studio", "basic", "profiles")));
            result.Add(Path.Combine(root, "obs-studio", "basic", "profiles"));
        }
        return result;
    }

    // ---------- INI ----------

    private static IEnumerable<(string Key, string Value)> ReadSection(string ini, string section)
    {
        bool inside = false;
        foreach (var raw in ini.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.StartsWith('[') && line.EndsWith(']')) { inside = line[1..^1] == section; continue; }
            int eq = line.IndexOf('=');
            if (inside && eq > 0) yield return (line[..eq].Trim(), line[(eq + 1)..].Trim());
        }
    }

    /// <summary>OBS schreibt \ als \\ und Zeilenumbrüche als \n bzw. \r.</summary>
    private static string Unescape(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char next = s[i] == '\\' && i + 1 < s.Length ? s[i + 1] : '\0';
            if (next is '\\' or 'n' or 'r')
            {
                sb.Append(next switch { 'n' => '\n', 'r' => '\r', _ => '\\' });
                i++;
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }
}
