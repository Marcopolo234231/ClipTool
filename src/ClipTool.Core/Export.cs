using System.Globalization;
using System.Text;

namespace ClipTool.Core;

/// <summary>Eine Tonspur beim Export.</summary>
public record ExportTrack(int Index, string Name, double VolumePercent, bool Muted);

public enum ExportMode
{
    /// <summary>Alle aktiven Spuren zu einer gemischt (zum Teilen).</summary>
    Mixed,
    /// <summary>Spuren getrennt behalten (für Premiere/DaVinci).</summary>
    Separate,
    /// <summary>Nur Ton als MP3.</summary>
    AudioOnly,
    /// <summary>Animiertes GIF (ohne Ton, kleiner und mit weniger Bildern pro Sekunde).</summary>
    Gif,
}

/// <summary>In welcher Ecke das Logo/Wasserzeichen sitzt.</summary>
public enum WatermarkCorner { TopLeft, TopRight, BottomLeft, BottomRight }

public enum TextPosition { Top, Center, Bottom }
public enum TextSize { Small, Medium, Large }

public class ExportRequest
{
    public required string InputPath { get; init; }
    public required string OutputPath { get; init; }
    /// <summary>Ausschnitt im Original (Sekunden).</summary>
    public double Start { get; init; }
    public double End { get; init; }
    public required IReadOnlyList<ExportTrack> Tracks { get; init; }
    public ExportMode Mode { get; init; } = ExportMode.Mixed;

    /// <summary>
    /// Nur bei <see cref="ExportMode.Separate"/>: alle Spuren behalten, in der gleichen Reihenfolge wie im Original.
    /// Stumme Spuren bleiben als leise (leere) Spur drin, damit Spur 2 auch nachher Spur 2 ist.
    /// </summary>
    public bool KeepAllTracks { get; init; }

    /// <summary>Hochformat 9:16 (TikTok/Shorts).</summary>
    public bool Vertical { get; init; }
    /// <summary>Wo der 9:16-Ausschnitt liegt: 0 = ganz links, 0.5 = Mitte, 1 = ganz rechts.</summary>
    public double CropX { get; init; } = 0.5;

    /// <summary>
    /// Drehen, Spiegeln, Format und freier Ausschnitt. Wenn gesetzt, gilt das statt Vertical/CropX.
    /// </summary>
    public VideoFrame? Frame { get; init; }

    /// <summary>Zeitlupe für einen Teil (Zeiten im Original, in Sekunden).</summary>
    public bool SlowMotion { get; init; }
    public double SlowStart { get; init; }
    public double SlowEnd { get; init; }
    /// <summary>0.5 = halb so schnell, 0.25 = viertel so schnell.</summary>
    public double SlowFactor { get; init; } = 0.5;

    /// <summary>
    /// Mehrere Bereiche mit eigenem Tempo oder zum Rausschneiden (Zeiten im Original).
    /// Wenn gesetzt, gilt das statt SlowMotion.
    /// </summary>
    public IReadOnlyList<EditRange>? Ranges { get; init; }

    /// <summary>Text auf dem Video (leer = kein Text).</summary>
    public string? Text { get; init; }
    public TextPosition TextPos { get; init; } = TextPosition.Bottom;
    public TextSize TextSize { get; init; } = TextSize.Medium;

    /// <summary>Zielgrösse in MB (für Discord). null = normale Qualität.</summary>
    public double? TargetSizeMB { get; init; }

    /// <summary>Bild (PNG usw.), das als Logo/Wasserzeichen aufs Video kommt. null = kein Logo.</summary>
    public string? WatermarkPath { get; set; }
    public WatermarkCorner WatermarkCorner { get; init; } = WatermarkCorner.BottomRight;
    /// <summary>Breite vom Logo in Prozent der Videobreite.</summary>
    public double WatermarkSizePercent { get; init; } = 15;
    /// <summary>Deckkraft 0–1 (1 = gar nicht durchsichtig).</summary>
    public double WatermarkOpacity { get; init; } = 0.85;

    /// <summary>GIF: Bilder pro Sekunde.</summary>
    public int GifFps { get; init; } = 15;
    /// <summary>GIF: maximale Höhe in Pixeln (bei Hochformat die Breite).</summary>
    public int GifMaxHeight { get; init; } = 480;
}

/// <summary>Ein Stück vom Ausschnitt: von a bis b (relativ zum Start), mit Geschwindigkeit f (1 = normal).</summary>
public record ExportSegment(double A, double B, double F)
{
    public double OutputLength => (B - A) / F;
}

/// <summary>Weitere Angaben, die der Export ausrechnet (Bitrate, Auflösung, Dateien).</summary>
public class ExportPlan
{
    public string VideoEncoder { get; set; } = "libx264";
    public int? VideoKbps { get; set; }
    public int AudioKbps { get; set; } = 192;
    /// <summary>Höhe begrenzen (z.B. 720 für Discord). null = Originalgrösse.</summary>
    public int? MaxHeight { get; set; }
    public string? FontFile { get; set; }
    public string? TextFile { get; set; }
}

public partial class FFmpegService
{
    /// <summary>
    /// Teilt den Ausschnitt in Stücke mit eigenem Tempo. Rausgeschnittene Teile fehlen.
    /// Leere Liste = alles wurde rausgeschnitten.
    /// </summary>
    public static List<ExportSegment> GetSegments(ExportRequest req)
    {
        // Gleich wie in BuildExportArgs: Start nie negativ, mindestens 0.1 s lang
        var start = Math.Max(0, req.Start);
        var len = Math.Max(start + 0.1, req.End) - start;

        IEnumerable<EditRange> ranges = req.Ranges ?? Array.Empty<EditRange>();
        if (req.Ranges == null && req.SlowMotion && req.SlowFactor > 0 && req.SlowFactor < 1)
            ranges = new[] { new EditRange(req.SlowStart, req.SlowEnd, req.SlowFactor) };

        // Relativ zum Start und auf den Ausschnitt begrenzt
        var rel = EditRanges.Normalize(ranges
            .Select(r => new EditRange(
                Math.Clamp(Math.Min(r.Start, r.End) - start, 0, len),
                Math.Clamp(Math.Max(r.Start, r.End) - start, 0, len),
                r.Factor))
            .Where(r => r.Length >= EditRanges.MinLength));

        var list = new List<ExportSegment>();
        double cursor = 0;
        foreach (var r in rel)
        {
            if (r.Start - cursor >= EditRanges.MinLength) list.Add(new(cursor, r.Start, 1));
            if (!r.IsCut) list.Add(new(r.Start, r.End, r.Factor));
            cursor = r.End;
        }
        if (len - cursor >= EditRanges.MinLength) list.Add(new(cursor, len, 1));
        return list;
    }

    public static double OutputDuration(ExportRequest req) => Math.Max(0.1, GetSegments(req).Sum(s => s.OutputLength));

    /// <summary>atempo geht (bei älteren FFmpeg) nur von 0.5 bis 2, darum bei 0.25 zweimal hintereinander.</summary>
    private static string Atempo(double f)
    {
        var parts = new List<string>();
        while (f < 0.5 - 1e-9)
        {
            parts.Add("atempo=0.5");
            f /= 0.5;
        }
        while (f > 2 + 1e-9)
        {
            parts.Add("atempo=2");
            f /= 2;
        }
        if (Math.Abs(f - 1) > 1e-9) parts.Add("atempo=" + f.ToString("0.####", CultureInfo.InvariantCulture));
        return string.Join(",", parts);
    }

    private static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);

    /// <summary>Pfad für FFmpeg-Filter: / statt \ und : escapen (wegen C:).</summary>
    public static string EscapeFilterPath(string path)
        => path.Replace('\\', '/').Replace(":", "\\:").Replace("'", "\\'");

    /// <summary>Endgrösse vom Video ausrechnen.</summary>
    public static (int W, int H) OutputSize(ExportRequest req, ClipProbe probe, int? maxHeight)
    {
        if (req.Frame is { } frame) return FrameMath.OutputSize(frame, probe.Width, probe.Height, maxHeight);
        if (req.Vertical)
        {
            // maxHeight bezieht sich bei Hochformat auf die schmale Seite (wie "720p" = 720×1280)
            int h = maxHeight.HasValue ? Even(maxHeight.Value * 16.0 / 9) : 1920;
            h = Math.Min(h, 1920);
            return (Even(h * 9.0 / 16), h);
        }
        int w0 = probe.Width > 0 ? probe.Width : 1920, h0 = probe.Height > 0 ? probe.Height : 1080;
        if (maxHeight.HasValue && h0 > maxHeight.Value)
            return (Even(w0 * (double)maxHeight.Value / h0), maxHeight.Value);
        return (w0, h0);
    }

    /// <summary>Logo-Breite in Pixeln im fertigen Video.</summary>
    public static int WatermarkWidth(double sizePercent, int outW)
        => Even(outW * Math.Clamp(sizePercent, 2, 60) / 100);

    /// <summary>Abstand vom Logo zum Rand in Pixeln.</summary>
    public static int WatermarkMargin(int outW, int outH) => Math.Max(4, (int)Math.Round(Math.Min(outW, outH) * 0.03));

    private static IEnumerable<string> EncoderArgs(string enc, int? kbps)
    {
        if (kbps is { } k)
        {
            var b = $"{k}k";
            return enc switch
            {
                "h264_nvenc" => new[] { "-c:v", enc, "-preset", "p5", "-rc", "cbr", "-b:v", b, "-maxrate", b, "-bufsize", $"{k * 2}k" },
                "h264_amf" => new[] { "-c:v", enc, "-quality", "quality", "-rc", "cbr", "-b:v", b, "-maxrate", b, "-bufsize", $"{k * 2}k" },
                "h264_qsv" => new[] { "-c:v", enc, "-preset", "medium", "-b:v", b, "-maxrate", b, "-bufsize", $"{k * 2}k" },
                _ => new[] { "-c:v", "libx264", "-preset", "veryfast", "-b:v", b, "-maxrate", b, "-bufsize", $"{k * 2}k" },
            };
        }
        return enc switch
        {
            "h264_nvenc" => new[] { "-c:v", enc, "-preset", "p5", "-rc", "vbr", "-cq", "20", "-b:v", "0" },
            "h264_amf" => new[] { "-c:v", enc, "-quality", "quality", "-rc", "cqp", "-qp_i", "20", "-qp_p", "22" },
            "h264_qsv" => new[] { "-c:v", enc, "-preset", "medium", "-global_quality", "21" },
            _ => new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "20" },
        };
    }

    /// <summary>
    /// Baut die FFmpeg-Argumente für den Export. Öffentlich, damit man sie testen kann.
    /// Lautstärke: 100 % = unverändert, 200 % = doppelt so laut usw. (keine Obergrenze).
    /// </summary>
    public static List<string> BuildExportArgs(ExportRequest req, ClipProbe probe, ExportPlan plan)
    {
        var start = Math.Max(0, req.Start);
        var end = Math.Max(start + 0.1, req.End);
        var segs = GetSegments(req);
        if (segs.Count == 0)
            throw new InvalidOperationException("Du hast den ganzen Ausschnitt rausgeschnitten, es bleibt nichts übrig.");
        bool slow = segs.Count > 1 || Math.Abs(segs[0].F - 1) > 1e-9 || segs[0].A > 1e-9 || segs[0].B < end - start - 1e-9;
        // Ein einziges Stück, das den ganzen Ausschnitt abdeckt, braucht kein split/trim
        bool whole = segs.Count == 1 && segs[0].A <= 1e-9 && segs[0].B >= end - start - 1e-9;
        bool gif = req.Mode == ExportMode.Gif;
        if (gif && !probe.HasVideo)
            throw new InvalidOperationException("Dieser Clip hat kein Bild, darum geht kein GIF.");
        bool video = probe.HasVideo && req.Mode != ExportMode.AudioOnly;
        // GIFs haben keinen Ton
        var active = gif
            ? new List<ExportTrack>()
            : req.Mode == ExportMode.Separate && req.KeepAllTracks
                ? req.Tracks.Where(t => t.Index >= 0 && t.Index < probe.AudioTrackCount)
                    .GroupBy(t => t.Index).Select(g => g.First()).OrderBy(t => t.Index)
                    .Select(t => t.Muted ? t with { VolumePercent = 0, Muted = false } : t)
                    .ToList()
                : req.Tracks.Where(t => !t.Muted && t.VolumePercent > 0 && t.Index < probe.AudioTrackCount).ToList();
        bool watermark = video && !string.IsNullOrWhiteSpace(req.WatermarkPath);

        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-progress", "pipe:1", "-nostats",
            // -ss/-to vor -i: schnell springen; weil neu encodiert wird, trotzdem genau.
            // Die Zeiten im Filter beginnen danach bei 0.
            "-ss", Sec(start), "-to", Sec(end), "-i", req.InputPath,
        };
        // Das Logo ist ein Standbild als zweite Eingabe; overlay zeigt es bis zum Schluss
        if (watermark) args.AddRange(new[] { "-i", req.WatermarkPath! });

        var filters = new List<string>();
        var maps = new List<string>();

        // ---------- Video ----------
        if (video)
        {
            string cur = "[0:v]";
            if (slow)
            {
                if (whole)
                {
                    filters.Add($"[0:v]setpts=(PTS-STARTPTS)/{Num(segs[0].F)}[vsl]");
                    cur = "[vsl]";
                }
                else
                {
                    var outs = string.Concat(segs.Select((_, i) => $"[vin{i}]"));
                    filters.Add($"[0:v]split={segs.Count}{outs}");
                    for (int i = 0; i < segs.Count; i++)
                        filters.Add($"[vin{i}]trim=start={Num(segs[i].A)}:end={Num(segs[i].B)},setpts=(PTS-STARTPTS)/{Num(segs[i].F)}[vseg{i}]");
                    filters.Add(string.Concat(segs.Select((_, i) => $"[vseg{i}]")) + $"concat=n={segs.Count}:v=1:a=0[vcat]");
                    cur = "[vcat]";
                }
            }

            var chain = new List<string>();
            if (gif) chain.Add("fps=" + Math.Clamp(req.GifFps, 1, 50));
            else if (slow && probe.Fps > 0) chain.Add("fps=" + Num(Math.Round(probe.Fps, 3)));

            var (outW, outH) = OutputSize(req, probe, gif ? req.GifMaxHeight : plan.MaxHeight);
            bool portrait = outH > outW;
            if (req.Frame is { } frame)
            {
                // Drehen/Spiegeln/Zuschneiden (bei „Unscharfer Rand“ mit eigenem split) als eigenes Stück
                filters.Add(FrameMath.BuildFilter(frame, probe.Width, probe.Height, outW, outH, cur, "[vfr]", chain, gif));
                chain.Clear();
                cur = "[vfr]";
            }
            else if (req.Vertical)
            {
                var cx = Num(Math.Clamp(req.CropX, 0, 1));
                chain.Add($"crop=w=trunc(ih*9/16/2)*2:h=ih:x=(iw-trunc(ih*9/16/2)*2)*{cx}:y=0");
                chain.Add($"scale={outW}:{outH}" + (gif ? ":flags=lanczos" : ""));
            }
            else if (outH != probe.Height && probe.Height > 0)
            {
                chain.Add($"scale={outW}:{outH}" + (gif ? ":flags=lanczos" : ""));
            }

            if (!string.IsNullOrWhiteSpace(req.Text) && plan.FontFile != null && plan.TextFile != null)
            {
                int fs = ComputeFontSize(req.Text!, portrait, req.TextSize, outW, outH);
                int border = Math.Max(2, fs / 12);
                string y = req.TextPos switch
                {
                    TextPosition.Top => "h*0.07",
                    TextPosition.Center => "(h-text_h)/2",
                    _ => "h-text_h-h*0.09",
                };
                chain.Add($"drawtext=fontfile='{EscapeFilterPath(plan.FontFile)}':textfile='{EscapeFilterPath(plan.TextFile)}'" +
                          $":expansion=none:fontsize={fs}:fontcolor=white:borderw={border}:bordercolor=black@0.85" +
                          $":x=(w-text_w)/2:y={y}");
            }

            // Das letzte Stück der Kette heisst immer [vout]
            if (chain.Count > 0)
            {
                var label = watermark || gif ? "[vbase]" : "[vout]";
                filters.Add($"{cur}{string.Join(",", chain)}{label}");
                cur = label;
            }

            if (watermark)
            {
                int wmW = WatermarkWidth(req.WatermarkSizePercent, outW);
                int m = WatermarkMargin(outW, outH);
                var op = Math.Clamp(req.WatermarkOpacity, 0.05, 1);
                var alpha = op < 0.999 ? $",colorchannelmixer=aa={Num(op)}" : "";
                filters.Add($"[1:v]scale={wmW}:-1,format=rgba{alpha}[wm]");
                string x = req.WatermarkCorner is WatermarkCorner.TopLeft or WatermarkCorner.BottomLeft ? $"{m}" : $"W-w-{m}";
                string y = req.WatermarkCorner is WatermarkCorner.TopLeft or WatermarkCorner.TopRight ? $"{m}" : $"H-h-{m}";
                var label = gif ? "[vwm]" : "[vout]";
                filters.Add($"{cur}[wm]overlay=x={x}:y={y}{label}");
                cur = label;
            }

            if (gif)
            {
                // Eigene Farbpalette pro GIF, sonst sieht es fleckig aus
                filters.Add($"{cur}split[gif0][gif1];[gif0]palettegen=stats_mode=diff[gifpal];" +
                            "[gif1][gifpal]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle[vout]");
                cur = "[vout]";
            }

            maps.AddRange(new[] { "-map", cur == "[0:v]" ? "0:v:0" : cur });
        }

        // ---------- Ton ----------
        // Eine Spur durch Zeitlupe und Lautstärke schicken, Ergebnis heisst [label]
        void AudioChain(ExportTrack t, string label)
        {
            var vol = $"volume={Vol(t.VolumePercent)}";
            if (!slow)
            {
                filters.Add($"[0:a:{t.Index}]{vol}[{label}]");
            }
            else if (whole)
            {
                filters.Add($"[0:a:{t.Index}]{Atempo(segs[0].F)},{vol}[{label}]");
            }
            else
            {
                var outs = string.Concat(segs.Select((_, i) => $"[ain{t.Index}_{i}]"));
                filters.Add($"[0:a:{t.Index}]asplit={segs.Count}{outs}");
                for (int i = 0; i < segs.Count; i++)
                {
                    var tempo = Math.Abs(segs[i].F - 1) > 1e-9 ? "," + Atempo(segs[i].F) : "";
                    filters.Add($"[ain{t.Index}_{i}]atrim=start={Num(segs[i].A)}:end={Num(segs[i].B)},asetpts=PTS-STARTPTS{tempo}[aseg{t.Index}_{i}]");
                }
                filters.Add(string.Concat(segs.Select((_, i) => $"[aseg{t.Index}_{i}]")) +
                            $"concat=n={segs.Count}:v=0:a=1,{vol}[{label}]");
            }
        }

        if (active.Count > 0)
        {
            if (req.Mode == ExportMode.Separate)
            {
                for (int k = 0; k < active.Count; k++)
                {
                    AudioChain(active[k], $"o{k}");
                    maps.AddRange(new[] { "-map", $"[o{k}]" });
                }
            }
            else
            {
                // Alle aktiven Spuren zusammenmischen. normalize=0: amix soll nicht selbst leiser machen.
                // Der Limiter verhindert Übersteuern, wenn man stark aufdreht.
                for (int k = 0; k < active.Count; k++) AudioChain(active[k], $"a{k}");
                var labels = string.Concat(active.Select((_, k) => $"[a{k}]"));
                filters.Add(active.Count == 1
                    ? $"{labels}alimiter=limit=0.98:level=0[aout]"
                    : $"{labels}amix=inputs={active.Count}:duration=longest:normalize=0,alimiter=limit=0.98:level=0[aout]");
                maps.AddRange(new[] { "-map", "[aout]" });
            }
        }

        if (filters.Count > 0) args.AddRange(new[] { "-filter_complex", string.Join(";", filters) });
        args.AddRange(maps);

        if (req.Mode == ExportMode.AudioOnly)
        {
            args.Add("-vn");
            args.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", "192k" });
            args.Add(req.OutputPath);
            return args;
        }

        if (gif)
        {
            // -loop 0 = GIF läuft endlos
            args.AddRange(new[] { "-an", "-loop", "0", req.OutputPath });
            return args;
        }

        if (video) args.AddRange(EncoderArgs(plan.VideoEncoder, plan.VideoKbps));
        if (active.Count > 0)
        {
            args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{plan.AudioKbps}k" });
            // Spurnamen in die Datei schreiben, damit Premiere/DaVinci sie anzeigen
            if (req.Mode == ExportMode.Separate)
                for (int k = 0; k < active.Count; k++)
                {
                    args.Add($"-metadata:s:a:{k}"); args.Add($"title={active[k].Name}");
                    args.Add($"-metadata:s:a:{k}"); args.Add($"handler_name={active[k].Name}");
                }
        }
        else args.Add("-an");

        args.AddRange(new[] { "-movflags", "+faststart", req.OutputPath });
        return args;
    }

    /// <summary>Schriftgrösse in Pixeln im fertigen Video (wird auch für die Vorschau im Editor benutzt).</summary>
    public static int ComputeFontSize(string text, bool vertical, TextSize size, int outW, int outH)
    {
        double wanted = vertical
            ? size switch { TextSize.Small => 0.06, TextSize.Large => 0.11, _ => 0.08 } * outW
            : size switch { TextSize.Small => 0.045, TextSize.Large => 0.09, _ => 0.065 } * outH;
        return FitFontSize(text, wanted, outW);
    }

    /// <summary>
    /// Schriftgrösse so wählen, dass der Text in eine Zeile passt (mit Rand).
    /// Fette Schriften sind im Schnitt etwa 0.62 × Schriftgrösse breit pro Zeichen.
    /// </summary>
    public static int FitFontSize(string text, double wanted, int videoWidth)
    {
        var len = Math.Max(1, text.Trim().Length);
        var maxByWidth = videoWidth * 0.92 / (len * 0.62);
        return Math.Max(10, (int)Math.Round(Math.Min(wanted, maxByWidth)));
    }

    /// <summary>Sucht eine fette Schrift für den Text auf dem Video.</summary>
    public static string? FindFont()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            candidates.AddRange(new[] { "seguibl.ttf", "segoeuib.ttf", "arialbd.ttf", "impact.ttf", "arial.ttf" }
                .Select(f => Path.Combine(fonts, f)));
        }
        candidates.AddRange(new[]
        {
            "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf",
        });
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Exportiert den Clip. Bei TargetSizeMB (Discord) wird die Bitrate so gewählt, dass die Datei
    /// unters Limit passt, und notfalls kleiner nochmals gemacht. Gibt den Pfad der fertigen Datei zurück.
    /// </summary>
    public async Task<string> ExportAsync(ExportRequest req, IProgress<double>? progress, CancellationToken ct = default)
    {
        var probe = await ProbeAsync(req.InputPath, ct);
        bool video = probe.HasVideo && req.Mode != ExportMode.AudioOnly;
        bool needsEncoder = video && req.Mode != ExportMode.Gif;
        var plan = new ExportPlan { VideoEncoder = needsEncoder ? await GetVideoEncoderAsync(ct) : "libx264" };
        if (!string.IsNullOrWhiteSpace(req.WatermarkPath) && !File.Exists(req.WatermarkPath))
        {
            Log.Write("Logo nicht gefunden, wird weggelassen: " + req.WatermarkPath);
            req.WatermarkPath = null;
        }
        if (GetSegments(req).Count == 0)
            throw new InvalidOperationException("Du hast den ganzen Ausschnitt rausgeschnitten, es bleibt nichts übrig.");
        var outLen = OutputDuration(req);
        Directory.CreateDirectory(Path.GetDirectoryName(req.OutputPath)!);

        string? textFile = null;
        if (video && !string.IsNullOrWhiteSpace(req.Text))
        {
            plan.FontFile = FindFont();
            if (plan.FontFile == null) Log.Write("Keine Schrift gefunden, Text wird weggelassen.");
            textFile = Path.Combine(AppPaths.CacheDir, $"text_{Guid.NewGuid():N}.txt");
            await File.WriteAllTextAsync(textFile, req.Text.Trim().Replace("\r", ""), new UTF8Encoding(false), ct);
            plan.TextFile = textFile;
        }

        double? limitBytes = null;
        if (req.TargetSizeMB is { } mb && video && req.Mode != ExportMode.Gif)
        {
            // Etwas Reserve, damit es sicher unters Limit passt
            limitBytes = mb * 1_000_000;
            plan.AudioKbps = 96;
            double totalKbps = mb * 1_000_000 * 8 * 0.92 / outLen / 1000;
            int videoKbps = (int)(totalKbps - plan.AudioKbps - 12);
            if (videoKbps < 250)
            {
                var maxSec = (int)(mb * 1_000_000 * 8 * 0.92 / 1000 / (250 + plan.AudioKbps + 12));
                throw new Exception($"Der Ausschnitt ist zu lang für {mb:0.#} MB. Kürz ihn auf höchstens etwa {maxSec} Sekunden.");
            }
            plan.VideoKbps = Math.Min(videoKbps, 12000);
            plan.MaxHeight = PickHeight(plan.VideoKbps.Value);
        }

        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                await RunExportOnceAsync(req, probe, plan, outLen, progress, ct);
                if (limitBytes == null) break;

                var size = new FileInfo(req.OutputPath).Length;
                if (size <= limitBytes) break;
                if (attempt == 2) throw new Exception($"Die Datei ist mit {size / 1_000_000.0:0.0} MB immer noch zu gross. Kürz den Clip etwas.");

                // Zu gross geworden → Bitrate im Verhältnis senken und nochmals
                plan.VideoKbps = (int)(plan.VideoKbps!.Value * (limitBytes.Value / size) * 0.9);
                plan.MaxHeight = PickHeight(plan.VideoKbps.Value);
                Log.Write($"Export zu gross ({size} Bytes), neuer Versuch mit {plan.VideoKbps} kbps");
            }
        }
        finally
        {
            if (textFile != null) try { File.Delete(textFile); } catch { }
        }

        progress?.Report(1);
        return req.OutputPath;
    }

    /// <summary>Wenig Bitrate → kleinere Auflösung, sonst wird es matschig.</summary>
    private static int? PickHeight(int videoKbps) => videoKbps switch
    {
        >= 4500 => null,
        >= 2200 => 720,
        >= 1100 => 540,
        _ => 480,
    };

    private async Task RunExportOnceAsync(ExportRequest req, ClipProbe probe, ExportPlan plan, double outLen,
        IProgress<double>? progress, CancellationToken ct)
    {
        var args = BuildExportArgs(req, probe, plan);
        Log.Write("Export: ffmpeg " + string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));

        void OnLine(string line)
        {
            // -progress schreibt z.B. "out_time_us=12345678"
            if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out var us) && us > 0)
                progress?.Report(Math.Clamp(us / 1_000_000.0 / outLen, 0, 0.99));
        }

        var (code, _, stderr) = await RunAsync(FFmpeg, args, OnLine, ct);

        // Falls der Hardware-Encoder doch spinnt: mit Software nochmals
        if (code != 0 && plan.VideoEncoder != "libx264" && probe.HasVideo
            && req.Mode != ExportMode.AudioOnly && req.Mode != ExportMode.Gif
            && !ct.IsCancellationRequested)
        {
            Log.Write($"Export mit {plan.VideoEncoder} fehlgeschlagen, versuche libx264. {LastLines(stderr)}");
            _videoEncoder = plan.VideoEncoder = "libx264";
            args = BuildExportArgs(req, probe, plan);
            (code, _, stderr) = await RunAsync(FFmpeg, args, OnLine, ct);
        }

        if (code != 0) throw new Exception("Export fehlgeschlagen: " + LastLines(stderr));
    }
}
