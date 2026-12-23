using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ClipTool.Core;

public class ClipProbe
{
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    /// <summary>Nominale Bildrate (r_frame_rate). Bei gleichmässigen Videos gleich wie <see cref="Fps"/>.</summary>
    public double NominalFps { get; set; }
    /// <summary>Wann das erste Bild kommt (Sekunden). Bei OBS 0, bei der Xbox Game Bar oft etwas später.</summary>
    public double VideoStartTime { get; set; }
    public bool HasVideo { get; set; }
    public int AudioTrackCount { get; set; }
    /// <summary>Titel der Spuren aus der Datei (falls OBS welche reinschreibt, sonst leer).</summary>
    public List<string> AudioTitles { get; set; } = new();

    /// <summary>
    /// Videos mit wechselnder Bildrate oder verschobenem Start (z. B. von der Xbox Game Bar / Windows-Aufnahme)
    /// bleiben im Windows-Videoplayer des Editors oft auf dem ersten Bild stehen, obwohl die Zeit weiterläuft.
    /// Für solche Clips macht der Editor eine Vorschau-Kopie mit fester Bildrate. Export nimmt weiter das Original.
    /// </summary>
    public bool NeedsPreviewCopy
    {
        get
        {
            if (!HasVideo) return false;
            if (VideoStartTime > 0.02) return true;
            if (NominalFps > 0 && Fps > 0 && Math.Abs(NominalFps - Fps) / NominalFps > 0.01) return true;
            return false;
        }
    }

    /// <summary>Bildrate für die Vorschau-Kopie: die nominale (meist 30 oder 60), sonst 30.</summary>
    public int PreviewFps
    {
        get
        {
            var f = NominalFps > 0 ? NominalFps : Fps;
            var r = (int)Math.Round(f);
            return r is >= 10 and <= 240 ? r : 30;
        }
    }
}

/// <summary>Alles, was mit FFmpeg zu tun hat: Infos lesen, Vorschaubilder, Ton auspacken, Export.</summary>
public partial class FFmpegService
{
    private readonly Func<string> _getConfiguredFolder;
    internal string? _videoEncoder;

    public FFmpegService(Func<string> getConfiguredFolder) => _getConfiguredFolder = getConfiguredFolder;

    private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    /// <summary>Sucht ffmpeg/ffprobe: Einstellung → neben der App → PATH → winget-Ordner.</summary>
    public string? FindTool(string name)
    {
        var file = Exe(name);
        var dirs = new List<string>();
        var configured = _getConfiguredFolder();
        if (!string.IsNullOrWhiteSpace(configured)) dirs.Add(configured);
        dirs.Add(AppContext.BaseDirectory);
        dirs.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg"));
        dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Links"));

        foreach (var d in dirs)
        {
            try
            {
                var p = Path.Combine(d.Trim('"'), file);
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    public bool IsAvailable => FindTool("ffmpeg") != null && FindTool("ffprobe") != null;

    internal string FFmpeg => FindTool("ffmpeg") ?? throw new FileNotFoundException(
        "ffmpeg.exe wurde nicht gefunden. Installier FFmpeg (siehe Anleitung) oder trag den Ordner in den Einstellungen ein.");
    private string FFprobe => FindTool("ffprobe") ?? throw new FileNotFoundException(
        "ffprobe.exe wurde nicht gefunden. Installier FFmpeg (siehe Anleitung) oder trag den Ordner in den Einstellungen ein.");

    public async Task<ClipProbe> ProbeAsync(string path, CancellationToken ct = default)
    {
        var (code, stdout, stderr) = await RunAsync(FFprobe, new[]
        {
            "-v", "error",
            "-show_entries", "format=duration:stream=index,codec_type,width,height,avg_frame_rate,r_frame_rate,start_time:stream_tags=title,handler_name",
            "-of", "json", path,
        }, null, ct);
        if (code != 0) throw new Exception("ffprobe-Fehler: " + LastLines(stderr));

        using var doc = JsonDocument.Parse(stdout);
        var probe = new ClipProbe();
        if (doc.RootElement.TryGetProperty("format", out var fmt) &&
            fmt.TryGetProperty("duration", out var dur) &&
            double.TryParse(dur.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            probe.Duration = d;

        if (doc.RootElement.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = s.GetProperty("codec_type").GetString();
                if (type == "video" && !probe.HasVideo)
                {
                    probe.HasVideo = true;
                    probe.Width = s.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                    probe.Height = s.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                    if (s.TryGetProperty("avg_frame_rate", out var fr))
                        probe.Fps = ParseRate(fr.GetString());
                    if (s.TryGetProperty("r_frame_rate", out var rfr))
                        probe.NominalFps = ParseRate(rfr.GetString());
                    if (s.TryGetProperty("start_time", out var st) &&
                        double.TryParse(st.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var stv))
                        probe.VideoStartTime = stv;
                }
                else if (type == "audio")
                {
                    probe.AudioTrackCount++;
                    string title = "";
                    if (s.TryGetProperty("tags", out var tags))
                    {
                        // MKV speichert Namen als "title", MP4 als "handler_name"
                        if (tags.TryGetProperty("title", out var t)) title = t.GetString() ?? "";
                        if (title == "" && tags.TryGetProperty("handler_name", out var hn))
                        {
                            var h = hn.GetString() ?? "";
                            if (h != "SoundHandler" && h != "SoundHandle") title = h; // Standardname von OBS ignorieren
                        }
                    }
                    probe.AudioTitles.Add(title);
                }
            }
        }
        return probe;
    }

    private static double ParseRate(string? r)
    {
        if (string.IsNullOrEmpty(r)) return 0;
        var parts = r.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b != 0)
            return a / b;
        return 0;
    }

    public async Task CreateThumbnailAsync(string videoPath, string jpgPath, double atSeconds, CancellationToken ct = default)
    {
        var (code, _, stderr) = await RunAsync(FFmpeg, new[]
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-ss", Sec(atSeconds), "-i", videoPath,
            "-frames:v", "1", "-vf", "scale=480:-2", "-q:v", "4", jpgPath,
        }, null, ct);
        if (code != 0 || !File.Exists(jpgPath))
            throw new Exception("Vorschaubild-Fehler: " + LastLines(stderr));
    }

    /// <summary>
    /// Kleine Bilder für die Zeitleiste im Editor (bild1.jpg …), gleichmässig über den Clip verteilt.
    /// Springt für jedes Bild direkt an die Stelle, das geht auch bei langen Clips schnell.
    /// </summary>
    public async Task<List<string>> CreateFilmstripAsync(string videoPath, double duration, int count, string outDir, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outDir);
        var result = new List<string>();
        for (int i = 0; i < count; i++)
        {
            var jpg = Path.Combine(outDir, $"bild{i + 1}.jpg");
            if (!File.Exists(jpg))
            {
                // Erst in eine Zwischendatei, damit nach einem Abbruch kein halbes Bild im Zwischenspeicher liegt
                var tmp = Path.Combine(outDir, $"bild{i + 1}.tmp.jpg");
                var (code, _, stderr) = await RunAsync(FFmpeg, new[]
                {
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-ss", Sec(duration * (i + 0.5) / count), "-i", videoPath,
                    "-frames:v", "1", "-an", "-vf", "scale=-2:92", "-q:v", "5", tmp,
                }, null, ct);
                if (code != 0 || !File.Exists(tmp)) throw new Exception("Zeitleisten-Bilder: " + LastLines(stderr));
                File.Move(tmp, jpg, true);
            }
            result.Add(jpg);
        }
        return result;
    }

    /// <summary>
    /// Packt jede Tonspur als eigene WAV-Datei (48 kHz Stereo) aus, für die Vorschau im Editor.
    /// Gibt die Pfade in der Reihenfolge der Spuren zurück.
    /// </summary>
    public async Task<List<string>> ExtractAudioTracksAsync(string videoPath, int trackCount, string outDir, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outDir);
        var result = new List<string>();
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-i", videoPath };
        for (int i = 0; i < trackCount; i++)
        {
            var wav = Path.Combine(outDir, $"spur{i + 1}.wav");
            result.Add(wav);
            args.AddRange(new[] { "-map", $"0:a:{i}", "-vn", "-ac", "2", "-ar", "48000", "-c:a", "pcm_s16le", wav });
        }
        if (trackCount == 0) return result;

        var (code, _, stderr) = await RunAsync(FFmpeg, args, null, ct);
        if (code != 0) throw new Exception("Ton konnte nicht ausgepackt werden: " + LastLines(stderr));
        return result;
    }

    /// <summary>
    /// Macht eine Vorschau-Kopie ohne Ton mit fester Bildrate, die bei 0 beginnt und jede Sekunde ein Schlüsselbild hat.
    /// Nur für die Anzeige im Editor (siehe <see cref="ClipProbe.NeedsPreviewCopy"/>), der Export nimmt das Original.
    /// </summary>
    public async Task CreatePreviewCopyAsync(string videoPath, int fps, string outFile, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        var tmp = outFile + ".tmp.mp4";
        var encoder = await GetVideoEncoderAsync(ct);
        var (code, _, stderr) = await RunAsync(FFmpeg, PreviewCopyArgs(videoPath, fps, encoder, tmp), null, ct);
        if (code != 0 || !File.Exists(tmp))
        {
            try { File.Delete(tmp); } catch { }
            throw new Exception("Vorschau-Kopie fehlgeschlagen: " + LastLines(stderr));
        }
        File.Move(tmp, outFile, true);
    }

    internal static List<string> PreviewCopyArgs(string videoPath, int fps, string encoder, string outFile)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y", "-i", videoPath,
            "-map", "0:v:0", "-an", "-sn", "-dn",
            // fps mit start_time=0: Lücke am Anfang wird mit dem ersten Bild gefüllt, damit Bild und Ton zusammenpassen
            "-vf", $"fps=fps={fps}:start_time=0,format=yuv420p",
            "-c:v", encoder,
        };
        if (encoder == "libx264") args.AddRange(new[] { "-preset", "ultrafast", "-crf", "20" });
        else args.AddRange(new[] { "-b:v", "12M" });
        args.AddRange(new[] { "-g", fps.ToString(CultureInfo.InvariantCulture), "-movflags", "+faststart", outFile });
        return args;
    }

    /// <summary>
    /// Findet heraus, welcher Hardware-Encoder auf diesem PC wirklich funktioniert.
    /// Reihenfolge: NVIDIA (NVENC) → AMD (AMF) → Intel (QSV) → Software (x264).
    /// </summary>
    public async Task<string> GetVideoEncoderAsync(CancellationToken ct = default)
    {
        if (_videoEncoder != null) return _videoEncoder;
        foreach (var enc in new[] { "h264_nvenc", "h264_amf", "h264_qsv" })
        {
            var (code, _, _) = await RunAsync(FFmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error",
                "-f", "lavfi", "-i", "color=black:s=640x360:d=0.2",
                "-c:v", enc, "-f", "null", "-",
            }, null, ct);
            if (code == 0)
            {
                Log.Write("Video-Encoder für Export: " + enc);
                return _videoEncoder = enc;
            }
        }
        Log.Write("Kein Hardware-Encoder gefunden, nehme libx264.");
        return _videoEncoder = "libx264";
    }

    internal static string Sec(double s) => s.ToString("0.###", CultureInfo.InvariantCulture);
    internal static string Vol(double percent) => (percent / 100.0).ToString("0.####", CultureInfo.InvariantCulture);

    internal static string LastLines(string s)
    {
        var lines = s.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" | ", lines.TakeLast(3)).Trim();
    }

    /// <summary>Startet ein Programm, liest Ausgabe und Fehler gleichzeitig (sonst kann es hängen bleiben).</summary>
    public static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        string exe, IEnumerable<string> args, Action<string>? onStdOutLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            stdout.AppendLine(e.Data);
            onStdOutLine?.Invoke(e.Data);
        };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };

        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw;
        }
        p.WaitForExit(); // stellt sicher, dass alle Ausgaben gelesen sind
        return (p.ExitCode, stdout.ToString(), stderr.ToString());
    }
}
