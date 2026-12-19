namespace ClipTool.Core;

/// <summary>
/// „Original ersetzen“ im Editor, möglichst sicher:
/// 1. Neue Version in eine Zwischendatei neben dem Original schreiben.
/// 2. Prüfen, ob die Zwischendatei in Ordnung ist (Länge, Bild, Tonspuren).
/// 3. Erst dann das Original wegräumen (in den Papierkorb) und die Zwischendatei an seinen Platz schieben.
/// Geht unterwegs etwas schief, bleibt das Original unverändert.
/// </summary>
public static class OriginalReplace
{
    /// <summary>Der Export schreibt immer MP4. Ist das Original z. B. eine .mkv, heisst das Ergebnis gleich, aber .mp4.</summary>
    public static string FinalPath(string original)
        => string.Equals(Path.GetExtension(original), ".mp4", StringComparison.OrdinalIgnoreCase)
            ? original
            : Path.ChangeExtension(original, ".mp4");

    /// <summary>Zwischendatei im gleichen Ordner (dann ist das Verschieben am Schluss sofort fertig).</summary>
    public static string TempPath(string original)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(original)) ?? "";
        return Path.Combine(dir, Path.GetFileNameWithoutExtension(original) + ".cliptool-neu.mp4");
    }

    /// <summary>
    /// Prüft die neue Datei. Gibt null zurück, wenn alles stimmt, sonst eine Fehlermeldung.
    /// </summary>
    public static string? Check(ClipProbe probe, long fileSize, bool expectVideo, int expectedAudioTracks, double expectedDuration)
    {
        if (fileSize <= 0) return "Die neue Datei ist leer.";
        if (expectVideo && !probe.HasVideo) return "In der neuen Datei fehlt das Bild.";
        if (probe.AudioTrackCount != expectedAudioTracks)
            return $"Die neue Datei hat {probe.AudioTrackCount} statt {expectedAudioTracks} Tonspuren.";
        // Etwas Spielraum (Bildraster, Ton-Blöcke), aber eine abgebrochene Datei fällt auf
        if (probe.Duration < Math.Max(0.05, expectedDuration * 0.8 - 0.5))
            return $"Die neue Datei ist zu kurz ({probe.Duration:0.0} s statt {expectedDuration:0.0} s).";
        return null;
    }

    /// <summary>
    /// Räumt das Original weg (removeOriginal, z. B. in den Papierkorb) und schiebt die Zwischendatei an seinen Platz.
    /// Gibt den neuen Pfad zurück. Wirft IOException mit verständlicher Meldung, wenn es nicht geht.
    /// </summary>
    public static string Replace(string original, string temp, Func<string, bool> removeOriginal)
    {
        if (!File.Exists(temp)) throw new IOException("Die neue Datei fehlt.");
        var final = FinalPath(original);
        if (!string.Equals(final, original, StringComparison.OrdinalIgnoreCase) && File.Exists(final))
            throw new IOException($"Es gibt schon eine Datei „{Path.GetFileName(final)}“. Speichere lieber als Kopie.");

        if (File.Exists(original))
        {
            bool removed;
            try { removed = removeOriginal(original); }
            catch { removed = false; }
            if (!removed || File.Exists(original))
                throw new IOException("Das Original ist noch offen (z. B. in einem Player oder in OBS) und kann nicht ersetzt werden. " +
                                      "Schliess es und versuch es nochmals. Am Original wurde nichts geändert.");
        }

        try
        {
            File.Move(temp, final);
        }
        catch (Exception ex)
        {
            throw new IOException("Das alte Original ist im Papierkorb, aber die neue Datei konnte nicht an seinen Platz. " +
                                  $"Sie liegt hier: {temp} ({ex.Message})", ex);
        }
        return final;
    }

    /// <summary>Zwischendatei aufräumen, falls etwas schiefging.</summary>
    public static void DeleteTemp(string temp)
    {
        try { if (File.Exists(temp)) File.Delete(temp); } catch { }
    }
}
