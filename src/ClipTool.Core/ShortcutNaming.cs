namespace ClipTool.Core;

/// <summary>
/// Hilfen für die Verknüpfungen im Startmenü und auf dem Desktop (Profil → "App-Name und Bild").
/// Damit findet man die App in der Windows-Suche unter dem eigenen Namen.
/// </summary>
public static class ShortcutNaming
{
    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Macht aus dem App-Namen einen gültigen Dateinamen für die Verknüpfung (ohne ".lnk").
    /// Verbotene Zeichen wie \ / : * ? " &lt; &gt; | fallen weg. Bleibt nichts übrig, heisst sie "ClipTool".
    /// </summary>
    public static string FileName(string? appName)
    {
        var invalid = new HashSet<char>("\\/:*?\"<>|");
        var chars = (appName ?? "").Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray();
        var name = string.Join(" ", new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.').Trim();
        if (name.Length == 0) return UserProfile.DefaultAppName;
        if (ReservedNames.Contains(name, StringComparer.OrdinalIgnoreCase)) name += " App";
        return name;
    }

    /// <summary>
    /// Baut eine .ico-Datei aus fertigen PNG-Bildern (eines pro Grösse, z.B. 16, 32, 48, 256 Pixel).
    /// Windows kann PNG direkt in .ico lesen (seit Vista).
    /// </summary>
    public static byte[] BuildIco(IReadOnlyList<(int Size, byte[] Png)> images)
    {
        if (images.Count == 0) throw new ArgumentException("Mindestens ein Bild nötig.", nameof(images));
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)0);            // reserviert
        w.Write((ushort)1);            // Typ: Icon
        w.Write((ushort)images.Count);

        int offset = 6 + 16 * images.Count;
        foreach (var (size, png) in images)
        {
            if (size < 1 || size > 256) throw new ArgumentOutOfRangeException(nameof(images), "Grösse muss 1–256 sein.");
            w.Write((byte)(size >= 256 ? 0 : size)); // 0 bedeutet 256
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);          // keine Palette
            w.Write((byte)0);          // reserviert
            w.Write((ushort)1);        // Farbebenen
            w.Write((ushort)32);       // Bit pro Pixel
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in images) w.Write(png);
        w.Flush();
        return ms.ToArray();
    }
}
