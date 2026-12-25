using System.Reflection;
using System.Text.Json;

namespace ClipTool.Core;

/// <summary>
/// Welche Einstellungen auf allen PCs gleich sein sollen. Nur was hier steht, kommt zu Google Drive.
/// Ordner, OBS (samt Passwort), Autostart und Verknüpfungen gehören zum einzelnen PC und fehlen darum absichtlich.
/// </summary>
public static class SyncedSettings
{
    private const string ProfilePrefix = "Profile.";

    /// <summary>Einstellungen, die auf eine Bilddatei im Datenordner zeigen. Das Bild muss mit.</summary>
    public static readonly IReadOnlySet<string> ImageKeys = new HashSet<string>
    {
        ProfilePrefix + nameof(UserProfile.AvatarFile),
        ProfilePrefix + nameof(UserProfile.AppIconFile),
        nameof(AppSettings.WatermarkFile),
    };

    public static readonly IReadOnlyList<string> Keys = new[]
    {
        ProfilePrefix + nameof(UserProfile.Name),
        ProfilePrefix + nameof(UserProfile.AvatarFile),
        ProfilePrefix + nameof(UserProfile.AccentColor),
        ProfilePrefix + nameof(UserProfile.Theme),
        ProfilePrefix + nameof(UserProfile.CustomBackground),
        ProfilePrefix + nameof(UserProfile.CreatedAt),
        ProfilePrefix + nameof(UserProfile.AppName),
        ProfilePrefix + nameof(UserProfile.AppIconFile),

        nameof(AppSettings.ClipHotkey),
        nameof(AppSettings.ReplayHotkey),
        nameof(AppSettings.RecordHotkey),
        nameof(AppSettings.RecordPauseHotkey),
        nameof(AppSettings.ScreenshotHotkey),

        nameof(AppSettings.ShowOverlay),
        nameof(AppSettings.OverlaySeconds),
        nameof(AppSettings.PlaySoundOnSave),
        nameof(AppSettings.OpenEditorAfterClip),

        nameof(AppSettings.DiscordLimitMB),
        nameof(AppSettings.AutoDiscordAfterClip),
        nameof(AppSettings.DiscordRichPresence),
        nameof(AppSettings.DiscordPresenceShowGame),
        nameof(AppSettings.DiscordAppId),
        nameof(AppSettings.DiscordIdleText),

        nameof(AppSettings.WatermarkEnabled),
        nameof(AppSettings.WatermarkFile),
        nameof(AppSettings.WatermarkCorner),
        nameof(AppSettings.WatermarkSizePercent),
        nameof(AppSettings.WatermarkOpacityPercent),

        nameof(AppSettings.EditorFill),
        nameof(AppSettings.SaveKeepTracks),
        nameof(AppSettings.MutedTracks),
        nameof(AppSettings.GifHeight),
        nameof(AppSettings.GifFps),

        nameof(AppSettings.AlwaysGames),
        nameof(AppSettings.NeverGames),
        nameof(AppSettings.GameNames),
    };

    private static (object Owner, PropertyInfo Property) Find(AppSettings s, string key)
    {
        object owner = key.StartsWith(ProfilePrefix, StringComparison.Ordinal) ? s.Profile : s;
        var name = owner is UserProfile ? key[ProfilePrefix.Length..] : key;
        return (owner, owner.GetType().GetProperty(name) ?? throw new ArgumentException("Unbekannte Einstellung: " + key));
    }

    private static string Get(AppSettings s, string key)
    {
        var (owner, p) = Find(s, key);
        return JsonSerializer.Serialize(p.GetValue(owner), p.PropertyType);
    }

    /// <summary>Alle Werte als JSON-Text, so lassen sie sich vergleichen und verschicken.</summary>
    public static Dictionary<string, string> Read(AppSettings s) => Keys.ToDictionary(k => k, k => Get(s, k));

    /// <summary>Setzt einen Wert. false = der Text passt nicht zu dieser Einstellung, sie bleibt wie sie ist.</summary>
    public static bool TrySet(AppSettings s, string key, string json)
    {
        var (owner, p) = Find(s, key);
        object? value;
        try { value = JsonSerializer.Deserialize(json, p.PropertyType); }
        catch (JsonException) { return false; }
        if (value == null) return false;
        if (value is Dictionary<string, string> names) value = new Dictionary<string, string>(names, StringComparer.OrdinalIgnoreCase);
        p.SetValue(owner, value);
        return true;
    }

    /// <summary>
    /// Bringt einen fremden Wert in die Schreibweise, die dieser PC selbst benutzt (z.B. Zeitzone bei Daten).
    /// Sonst sähe er nach dem Übernehmen wie eine eigene Änderung aus. null = unbekannt oder unlesbar.
    /// </summary>
    public static string? Normalize(string key, string? json)
    {
        if (json == null || !Keys.Contains(key)) return null;
        var probe = new AppSettings();
        return TrySet(probe, key, json) ? Get(probe, key) : null;
    }
}
