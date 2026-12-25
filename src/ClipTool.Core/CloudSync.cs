using System.Security.Cryptography;
using System.Text;

namespace ClipTool.Core;

/// <summary>
/// Was Google Drive für den PC über eine Datei in seinem Laufwerk verrät.
/// Committed = null heisst: nicht herauszufinden (z. B. ein normaler Ordner ohne Google Drive).
/// </summary>
public record UploadState(bool? Committed, string Id, string Md5)
{
    public static readonly UploadState Unknown = new(null, "", "");

    /// <summary>
    /// Nur wenn wirklich alles passt, gilt eine Datei als hochgeladen: Google Drive meldet „fertig“,
    /// die Datei hat eine Google-ID (keine vorläufige „local-…“) und die Prüfsumme stimmt mit unserer überein.
    /// </summary>
    public bool Confirms(string expectedMd5)
        => Committed == true
           && Id != "" && !Id.StartsWith("local", StringComparison.OrdinalIgnoreCase)
           && expectedMd5 != "" && string.Equals(Md5, expectedMd5, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Google Drive für den PC: Laufwerk finden und Upload-Zustand einer Datei lesen.</summary>
public static class GoogleDrive
{
    // „Meine Ablage“ heisst je nach Sprache anders
    private static readonly string[] MyDriveNames = { "Meine Ablage", "My Drive", "Mon Drive", "Il mio Drive", "Mi unidad" };

    /// <summary>
    /// Google Drive hängt im Streaming-Modus zu jeder Datei Zusatz-Infos an (als „alternate data stream“).
    /// Das ist von Google nicht dokumentiert. Fehlen sie, kommt Unknown zurück und es wird nichts gelöscht.
    /// </summary>
    public static UploadState ReadState(string file)
    {
        var uncommitted = Text(ReadStream(file, "user.drive.uncommitted"));
        bool? committed = uncommitted switch { "0" => true, "1" => false, _ => null };
        return new UploadState(committed, Text(ReadStream(file, "user.drive.id")), NormalizeMd5(ReadStream(file, "user.drive.md5")));
    }

    private static byte[]? ReadStream(string file, string name)
    {
        try
        {
            using var fs = new FileStream(file + ":" + name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[4096];
            int n = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return buffer[..n];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static string Text(byte[]? data) => data == null ? "" : Encoding.UTF8.GetString(data).Trim('\0', ' ', '\r', '\n', '\t');

    /// <summary>Prüfsumme als Hex-Text, egal ob sie als Hex, Base64 oder in rohen Bytes kommt. Leer = keine lesbare.</summary>
    internal static string NormalizeMd5(byte[]? data)
    {
        if (data == null) return "";
        if (data.Length == 16) return Convert.ToHexString(data);
        var text = Text(data);
        if (text.Length == 32 && text.All(Uri.IsHexDigit)) return text.ToUpperInvariant();
        var raw = new byte[32];
        return text.Length == 24 && Convert.TryFromBase64String(text, raw, out var n) && n == 16
            ? Convert.ToHexString(raw, 0, 16)
            : "";
    }

    /// <summary>Link zu einer Datei. null = Google kennt sie noch nicht (Upload nicht fertig).</summary>
    public static string? FileLink(UploadState state) => RealId(state) is { } id ? $"https://drive.google.com/file/d/{id}/view" : null;

    /// <summary>Seite des Ordners im Browser, dort lässt er sich freigeben. null = noch keine Google-ID.</summary>
    public static string? FolderLink(string folder) => RealId(ReadState(folder)) is { } id ? $"https://drive.google.com/drive/folders/{id}" : null;

    // Die ID landet in einer Adresse, darum nur Zeichen durchlassen, die Google-IDs wirklich haben
    private static string? RealId(UploadState state)
        => state.Id != "" && !state.Id.StartsWith("local", StringComparison.OrdinalIgnoreCase)
           && state.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? state.Id : null;

    private static IEnumerable<string> DriveRoots()
    {
        var roots = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.IsReady && d.VolumeLabel.Contains("Google Drive", StringComparison.OrdinalIgnoreCase)) roots.Add(d.RootDirectory.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return roots;
    }

    /// <summary>Vorschlag für den Ordner, z. B. „G:\Meine Ablage\ClipTool“. null = Google Drive läuft nicht.</summary>
    public static string? FindFolder()
        => DriveRoots().SelectMany(root => MyDriveNames.Select(n => Path.Combine(root, n)))
            .Where(Directory.Exists).Select(d => Path.Combine(d, "ClipTool")).FirstOrDefault();

    /// <summary>
    /// „Meine Ablage“ selbst. Liegt der Clip-Ordner schon in einer, dann diese (bei mehreren Google-Konten wichtig).
    /// null = Google Drive läuft nicht.
    /// </summary>
    public static string? FindMyDrive(string? cloudFolder = null)
    {
        for (var dir = cloudFolder; !string.IsNullOrWhiteSpace(dir); dir = Path.GetDirectoryName(dir))
            if (MyDriveNames.Contains(Path.GetFileName(dir)) && Directory.Exists(dir)) return dir;
        return DriveRoots().SelectMany(root => MyDriveNames.Select(n => Path.Combine(root, n))).FirstOrDefault(Directory.Exists);
    }

    /// <summary>Google Drive hat einen anderen Laufwerksbuchstaben bekommen → derselbe Ordner dort. null = nicht gefunden.</summary>
    public static string? FindMoved(string folder)
    {
        var root = Path.GetPathRoot(folder);
        if (string.IsNullOrEmpty(root)) return null;
        var rest = folder[root.Length..];
        return rest == "" ? null : DriveRoots().Select(r => Path.Combine(r, rest)).FirstOrDefault(Directory.Exists);
    }
}

/// <summary>Zusammenfassung für die Einstellungen.</summary>
public record CloudStatus(int Uploaded, int Waiting, int OnlyCloud, string Problem)
{
    public string Describe()
    {
        var parts = new List<string>();
        if (Waiting > 0) parts.Add($"{Waiting} warten auf den Upload");
        if (Uploaded > 0) parts.Add($"{Uploaded} hochgeladen und noch auf dem PC");
        if (OnlyCloud > 0) parts.Add($"{OnlyCloud} nur noch bei Google");
        var text = parts.Count > 0 ? "Clips: " + string.Join(", ", parts) + "." : "Noch keine Clips hochgeladen.";
        return Problem == "" ? text : Problem + "\n" + text;
    }
}

/// <summary>
/// Kopiert Clips in den Google-Drive-Ordner und löscht sie nach ein paar Tagen vom PC.
/// Gelöscht wird nur, wenn Google Drive den Upload genau dieser Datei bestätigt hat. Im Zweifel bleibt der Clip liegen.
/// </summary>
public class CloudSync
{
    /// <summary>So viele Uploads dürfen gleichzeitig offen sein. Google Drive legt sie bis dahin doppelt auf dem PC ab.</summary>
    internal const int MaxPending = 3;
    private static readonly TimeSpan MinAge = TimeSpan.FromSeconds(10);

    private readonly ClipLibrary _library;
    private readonly Func<string, UploadState> _readState;
    /// <summary>Zuletzt ins Log geschriebener Upload-Zustand pro Clip.</summary>
    private readonly Dictionary<string, UploadState> _logged = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _running = new(1, 1);

    /// <summary>Ist der Clip gerade offen (Editor)? Dann nicht löschen.</summary>
    public Func<string, bool> IsInUse { get; init; } = _ => false;
    /// <summary>Wird vor dem Löschen aufgerufen, damit Vorschaubild und Länge schon da sind.</summary>
    public Func<ClipInfo, Task> Prepare { get; init; } = _ => Task.CompletedTask;
    internal Func<DateTime> Now { get; init; } = () => DateTime.Now;

    public CloudSync(ClipLibrary library, Func<string, UploadState>? readState = null)
    {
        _library = library;
        _readState = readState ?? GoogleDrive.ReadState;
    }

    /// <summary>Prüft, ob der Ordner geht. null = in Ordnung.</summary>
    public static string? CheckFolder(string cloudFolder, string clipFolder)
    {
        if (string.IsNullOrWhiteSpace(cloudFolder)) return "Es ist noch kein Google-Drive-Ordner gewählt.";
        if (!Path.IsPathFullyQualified(cloudFolder)) return "Der Google-Drive-Ordner ist kein gültiger Pfad.";
        if (IsInside(cloudFolder, clipFolder) || IsInside(clipFolder, cloudFolder))
            return "Der Google-Drive-Ordner und der Clip-Ordner dürfen nicht ineinander liegen.";
        return null;
    }

    internal static bool IsInside(string path, string folder)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder)) return false;
        static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return Norm(path).StartsWith(Norm(folder), StringComparison.OrdinalIgnoreCase);
    }

    // ================= Teilen =================

    /// <summary>
    /// Nur dieser Ordner wird bei Google einmal freigegeben. Clips darin übernehmen die Freigabe, alle anderen bleiben privat.
    /// </summary>
    public static string ShareFolder(string cloudFolder) => Path.Combine(cloudFolder, "Geteilt");

    /// <summary>
    /// Schiebt den Clip bei Google in den Ordner „Geteilt“ und gibt seinen Link zurück.
    /// path ist der Clip in der Bibliothek (auf dem PC oder ausgelagert). Wirft IOException mit verständlicher Meldung.
    /// </summary>
    public Task<string> ShareAsync(string path, string cloudFolder) => MoveSharedAsync(path, shared: true,
        meta => Path.Combine(ShareFolder(cloudFolder), Path.GetFileName(meta.Offloaded ? path : meta.CloudPath)));

    /// <summary>Holt den Clip aus dem Ordner „Geteilt“ zurück, der Link geht dann für andere nicht mehr.</summary>
    public Task UnshareAsync(string path, string clipFolder, string cloudFolder) => MoveSharedAsync(path, shared: false,
        meta => meta.Offloaded
            ? Path.Combine(cloudFolder, ClipLibrary.GameFolderName(meta.Game), Path.GetFileName(path))
            : WantedPath(path, clipFolder, cloudFolder, shared: false));

    private async Task<string> MoveSharedAsync(string path, bool shared, Func<ClipMeta, string> wanted)
    {
        await _running.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                var meta = _library.GetMeta(path);
                var current = meta == null ? "" : meta.Offloaded ? path : meta.CloudPath;
                if (meta == null || current == "" || !File.Exists(current))
                    throw new IOException("Der Clip liegt noch nicht bei Google, oder Google Drive läuft gerade nicht.");
                // Vor dem Verschieben prüfen, sonst liegt ein halb hochgeladener Clip im freigegebenen Ordner
                var link = GoogleDrive.FileLink(_readState(current));
                if (shared && (link == null || _readState(current).Committed != true))
                    throw new IOException("Der Upload ist noch nicht fertig. Versuch es in einer Minute nochmals.");
                if (meta.CloudShared == shared) return link ?? "";

                var target = MoveCloudFile(current, wanted(meta));
                if (meta.Offloaded) _library.MoveOffloaded(path, target, m => m.CloudShared = shared);
                else _library.UpdateMeta(path, m => { m.CloudPath = target; m.CloudShared = shared; });
                // Beim Verschieben behält die Datei ihre ID. Meldet Google Drive doch eine neue, gilt die.
                return GoogleDrive.FileLink(_readState(target)) ?? link ?? "";
            });
        }
        finally { _running.Release(); }
    }

    /// <summary>
    /// Ein Durchgang: neue Clips kopieren, bestätigte alte vom PC löschen.
    /// Changed = in der Bibliothek hat sich etwas geändert. null = es läuft schon ein Durchgang.
    /// </summary>
    public async Task<(CloudStatus Status, bool Changed)?> RunAsync(AppSettings s, string clipFolder,
        IEnumerable<string>? skipFolders = null, CancellationToken ct = default)
    {
        if (!await _running.WaitAsync(0, ct)) return null;
        try
        {
            bool changed = _library.FinishOffloads();
            var problem = CheckFolder(s.CloudFolder, clipFolder);
            // Nur unter einem Ordner anlegen, den es schon gibt: Läuft Google Drive nicht, fehlt das ganze Laufwerk
            if (problem == null && !Directory.Exists(s.CloudFolder))
            {
                if (Directory.Exists(Path.GetDirectoryName(s.CloudFolder))) Directory.CreateDirectory(s.CloudFolder);
                else problem = "Google Drive ist gerade nicht erreichbar. Läuft das Programm und bist du angemeldet?";
            }
            if (problem != null) return (new CloudStatus(0, 0, _library.OffloadedCount, problem), changed);

            int uploaded = 0, waiting = 0, pending = 0, unknown = 0;
            string error = "";
            // Älteste zuerst, damit am schnellsten Platz frei wird
            foreach (var clip in _library.Scan(clipFolder, skipFolders).OrderBy(c => c.Date))
            {
                ct.ThrowIfCancellationRequested();
                var known = _library.GetMeta(clip.Path);
                bool started = !string.IsNullOrEmpty(known?.CloudPath);
                if (!started && !s.CloudIncludeOld && (s.CloudSince is not { } since || clip.Date < since)) continue;
                try
                {
                    if (!IsCurrent(clip.Path, known))
                    {
                        if (pending >= MaxPending || Now().ToUniversalTime() - File.GetLastWriteTimeUtc(clip.Path) < MinAge)
                        {
                            waiting++;
                            continue;
                        }
                        await Task.Run(() => CopyToCloud(clip, clipFolder, s.CloudFolder, ct), ct);
                    }
                    else FollowRename(clip.Path, known!, clipFolder, s.CloudFolder);

                    var meta = _library.GetMeta(clip.Path);
                    if (meta == null) continue;
                    var state = _readState(meta.CloudPath);
                    LogState(meta, state);
                    if (state.Committed == false) pending++;
                    if (state.Committed == null || (state.Committed == true && !state.Confirms(meta.CloudMd5))) unknown++;
                    if (!state.Confirms(meta.CloudMd5)) { waiting++; continue; }

                    if (s.CloudDeleteLocal && Now() - clip.Date >= TimeSpan.FromDays(Math.Max(0, s.CloudKeepDays))
                        && await OffloadAsync(clip)) changed = true;
                    else uploaded++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    waiting++;
                    error = $"„{clip.FileName}“ ging nicht: {ex.Message}";
                    Log.Write("Google Drive: " + error);
                }
            }

            if (error == "" && unknown > 0)
                error = "ClipTool kann bei manchen Clips nicht erkennen, ob der Upload fertig ist. Sie bleiben darum auf dem PC. " +
                        "Google Drive muss auf „Dateien streamen“ stehen, und der Ordner muss im Google-Drive-Laufwerk liegen.";
            return (new CloudStatus(uploaded, waiting, _library.OffloadedCount, error), changed);
        }
        finally { _running.Release(); }
    }

    /// <summary>Schreibt ins Log, was Google Drive meldet, aber nur wenn es sich geändert hat.</summary>
    private void LogState(ClipMeta meta, UploadState state)
    {
        if (_logged.TryGetValue(meta.CloudPath, out var last) && last == state) return;
        _logged[meta.CloudPath] = state;
        var committed = state.Committed switch { true => "fertig", false => "läuft noch", _ => "unbekannt" };
        var id = state.Id == "" ? "fehlt" : state.Id.StartsWith("local", StringComparison.OrdinalIgnoreCase) ? "vorläufig" : "vorhanden";
        var md5 = state.Md5 == "" ? "fehlt" : string.Equals(state.Md5, meta.CloudMd5, StringComparison.OrdinalIgnoreCase) ? "stimmt" : "anders";
        Log.Write($"Google Drive: {Path.GetFileName(meta.CloudPath)}: Upload {committed}, ID {id}, Prüfsumme {md5}");
    }

    /// <summary>Liegt genau dieser Stand der Datei schon im Google-Drive-Ordner?</summary>
    private static bool IsCurrent(string local, ClipMeta? meta)
    {
        if (meta == null || string.IsNullOrEmpty(meta.CloudPath) || meta.CloudMd5 == "") return false;
        var l = new FileInfo(local);
        var c = new FileInfo(meta.CloudPath);
        return l.Exists && c.Exists && l.Length == meta.CloudSize && c.Length == meta.CloudSize && l.LastWriteTimeUtc == meta.CloudStamp;
    }

    /// <summary>Gleicher Unterordner und Name wie auf dem PC.</summary>
    private static string WantedPath(string local, string clipFolder, string cloudFolder, bool shared)
    {
        if (shared) return Path.Combine(ShareFolder(cloudFolder), Path.GetFileName(local));
        var rel = Path.GetRelativePath(clipFolder, local);
        if (rel.StartsWith("..") || Path.IsPathRooted(rel)) rel = Path.GetFileName(local);
        return Path.Combine(cloudFolder, rel);
    }

    private static string FreePath(string wanted)
    {
        var path = wanted;
        for (int i = 2; File.Exists(path); i++)
            path = Path.Combine(Path.GetDirectoryName(wanted)!, $"{Path.GetFileNameWithoutExtension(wanted)} ({i}){Path.GetExtension(wanted)}");
        return path;
    }

    /// <summary>Clip auf dem PC umbenannt oder einsortiert → im Google-Drive-Ordner nachziehen statt neu hochladen.</summary>
    private void FollowRename(string local, ClipMeta meta, string clipFolder, string cloudFolder)
    {
        // Name und Unterordner so wie beim letzten Mal → nichts zu tun (auch wenn dort „ (2)“ angehängt wurde)
        if (string.Equals(meta.CloudSource, local, StringComparison.OrdinalIgnoreCase)) return;
        var target = MoveCloudFile(meta.CloudPath, WantedPath(local, clipFolder, cloudFolder, meta.CloudShared));
        _library.UpdateMeta(local, m => { m.CloudPath = target; m.CloudSource = local; });
    }

    private static string MoveCloudFile(string from, string wanted)
    {
        if (string.Equals(from, wanted, StringComparison.OrdinalIgnoreCase)) return from;
        var target = FreePath(wanted);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(from, target);
        return target;
    }

    private void CopyToCloud(ClipInfo clip, string clipFolder, string cloudFolder, CancellationToken ct)
    {
        var old = _library.GetMeta(clip.Path);
        // Wurde die Kopie bei Google gelöscht, ist sie auch nicht mehr geteilt
        bool shared = old?.CloudShared == true && File.Exists(old.CloudPath);
        var wanted = WantedPath(clip.Path, clipFolder, cloudFolder, shared);
        // Schreibt OBS noch daran, geht das Öffnen nicht. Dann beim nächsten Durchgang wieder.
        using var source = new FileStream(clip.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var stamp = File.GetLastWriteTimeUtc(clip.Path);
        var size = source.Length;

        bool replace = !string.IsNullOrEmpty(old?.CloudPath) && File.Exists(old.CloudPath);
        var target = !replace ? FreePath(wanted)
            : string.Equals(old!.CloudSource, clip.Path, StringComparison.OrdinalIgnoreCase) ? old.CloudPath
            : MoveCloudFile(old.CloudPath, wanted);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        // Lag hier früher ein ausgelagerter Clip, der bei Google gelöscht wurde, ist sein Eintrag jetzt hinfällig
        if (!replace) _library.RemoveMeta(target);
        // Zuerst merken, wohin: Bricht es ab, wird beim nächsten Mal dieselbe Datei überschrieben
        _library.UpdateMeta(clip, m => { m.CloudPath = target; m.CloudSource = clip.Path; m.CloudMd5 = ""; m.CloudShared = shared; });

        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using (var dest = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20))
        {
            var buffer = new byte[1 << 20];
            int n;
            while ((n = source.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                md5.AppendData(buffer, 0, n);
                dest.Write(buffer, 0, n);
            }
        }
        var hash = Convert.ToHexString(md5.GetHashAndReset());
        _library.UpdateMeta(clip.Path, m => { m.CloudSize = size; m.CloudStamp = stamp; m.CloudMd5 = hash; });
        Log.Write($"Google Drive: {clip.FileName} -> {target}");
    }

    /// <summary>Löscht den bestätigten Clip vom PC. Danach zeigt die Bibliothek auf die Datei bei Google.</summary>
    private async Task<bool> OffloadAsync(ClipInfo clip)
    {
        if (IsInUse(clip.Path)) return false;
        await Prepare(clip);

        // Direkt vor dem Löschen nochmals alles prüfen, das Vorbereiten kann gedauert haben
        var meta = _library.GetMeta(clip.Path);
        if (IsInUse(clip.Path) || !IsCurrent(clip.Path, meta) || !_readState(meta!.CloudPath).Confirms(meta.CloudMd5)) return false;

        // Merker vor dem Löschen: Stürzt der PC dazwischen ab, macht FinishOffloads den Rest
        _library.UpdateMeta(clip.Path, m => m.CloudDeleting = true);
        try { File.Delete(clip.Path); }
        catch
        {
            _library.UpdateMeta(clip.Path, m => m.CloudDeleting = false);
            throw;
        }
        _library.FinishOffloads();
        Log.Write($"Google Drive: {clip.FileName} vom PC gelöscht, liegt bei Google");
        return true;
    }
}
