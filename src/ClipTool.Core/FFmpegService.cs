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
    public bool HasVideo { get; set; }
    public int AudioTrackCount { get; set; }
    /// <summary>Titel der Spuren aus der Datei (falls OBS welche reinschreibt, sonst leer).</summary>
    public List<string> AudioTitles { get; set; } = new();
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
            "-show_entries", "format=duration:stream=index,codec_type,width,height,avg_frame_rate:stream_tags=title,handler_name",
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
