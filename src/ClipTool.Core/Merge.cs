using System.Globalization;

namespace ClipTool.Core;

/// <summary>Mehrere Clips hintereinander zu einem Video zusammenfügen (Highlight-Video).</summary>
public class MergeRequest
{
    /// <summary>Die Clips in der Reihenfolge, wie sie im Video kommen sollen.</summary>
    public required IReadOnlyList<string> InputPaths { get; init; }
    public required string OutputPath { get; init; }
    /// <summary>Länge der weichen Überblendung zwischen den Clips in Sekunden. 0 = harter Schnitt.</summary>
    public double FadeSeconds { get; init; }
    /// <summary>Spur 1 ist der Gesamtmix von OBS: dann nur diese Spur nehmen, sonst alle Spuren mischen.</summary>
    public bool FirstTrackIsMix { get; init; } = true;
}

public partial class FFmpegService
{
    /// <summary>Grösse und Bildrate vom fertigen Video: wie der erste Clip (gerade Zahlen, Standard 1920×1080 / 60).</summary>
    public static (int W, int H, double Fps) MergeOutputFormat(IReadOnlyList<ClipProbe> probes)
    {
        var first = probes.FirstOrDefault(p => p.HasVideo && p.Width > 0 && p.Height > 0);
        int w = first != null ? Even(first.Width) : 1920;
        int h = first != null ? Even(first.Height) : 1080;
        double fps = first is { Fps: > 0 } ? Math.Round(first.Fps, 3) : 60;
        return (w, h, fps);
    }

    /// <summary>Überblendung so kürzen, dass sie in jeden Clip passt (höchstens die Hälfte vom kürzesten).</summary>
    public static double EffectiveFade(IReadOnlyList<ClipProbe> probes, double fade)
    {
        if (probes.Count < 2 || fade <= 0) return 0;
        var shortest = probes.Min(p => p.Duration);
        var f = Math.Min(fade, shortest / 2);
        return f < 0.05 ? 0 : Math.Round(f, 3);
    }

    /// <summary>Länge vom fertigen Video in Sekunden.</summary>
    public static double MergeDuration(IReadOnlyList<ClipProbe> probes, double fade)
        => Math.Max(0.1, probes.Sum(p => p.Duration) - EffectiveFade(probes, fade) * Math.Max(0, probes.Count - 1));

    /// <summary>Baut die FFmpeg-Argumente fürs Zusammenfügen. Öffentlich, damit man sie testen kann.</summary>
    public static List<string> BuildMergeArgs(MergeRequest req, IReadOnlyList<ClipProbe> probes, ExportPlan plan)
    {
        if (req.InputPaths.Count < 2 || probes.Count != req.InputPaths.Count)
            throw new ArgumentException("Zum Zusammenfügen braucht es mindestens zwei Clips.");
        if (probes.Any(p => !p.HasVideo || p.Duration <= 0))
            throw new InvalidOperationException("Einer der Clips hat kein Bild oder ist leer.");

        var (w, h, fps) = MergeOutputFormat(probes);
        var fade = EffectiveFade(probes, req.FadeSeconds);
        int n = probes.Count;

        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-progress", "pipe:1", "-nostats" };
        foreach (var p in req.InputPaths) args.AddRange(new[] { "-i", p });

        var filters = new List<string>();
        for (int i = 0; i < n; i++)
        {
            var d = Num(probes[i].Duration);
            // Bild: auf gleiche Grösse bringen (mit schwarzen Rändern, nichts abschneiden), gleiche Bildrate
            filters.Add($"[{i}:v]scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1," +
                        $"fps={Num(fps)},format=yuv420p,trim=duration={d},setpts=PTS-STARTPTS[v{i}]");

            // Ton: eine Stereospur pro Clip, genau so lang wie das Bild
            const string norm = "aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo";
            int tracks = probes[i].AudioTrackCount;
            if (tracks == 0)
                filters.Add($"anullsrc=r=48000:cl=stereo,atrim=duration={d},aformat=sample_fmts=fltp:channel_layouts=stereo[a{i}]");
            else if (tracks == 1 || req.FirstTrackIsMix)
                filters.Add($"[{i}:a:0]{norm},apad,atrim=duration={d},asetpts=PTS-STARTPTS[a{i}]");
            else
            {
                var ins = string.Concat(Enumerable.Range(0, tracks).Select(t => $"[{i}:a:{t}]"));
                filters.Add($"{ins}amix=inputs={tracks}:duration=longest:normalize=0,{norm},apad,atrim=duration={d},asetpts=PTS-STARTPTS[a{i}]");
            }
        }

        if (fade <= 0)
        {
            var pairs = string.Concat(Enumerable.Range(0, n).Select(i => $"[v{i}][a{i}]"));
            filters.Add($"{pairs}concat=n={n}:v=1:a=1[vcat][acat]");
        }
        else
        {
            // Überblendung: jeder nächste Clip beginnt "fade" Sekunden vor dem Ende vom bisherigen Video
            string v = "[v0]", a = "[a0]";
            double len = probes[0].Duration;
            for (int i = 1; i < n; i++)
            {
                string vo = i == n - 1 ? "[vcat]" : $"[vx{i}]";
                string ao = i == n - 1 ? "[acat]" : $"[ax{i}]";
                filters.Add($"{v}[v{i}]xfade=transition=fade:duration={Num(fade)}:offset={Num(len - fade)}{vo}");
                filters.Add($"{a}[a{i}]acrossfade=d={Num(fade)}{ao}");
                len += probes[i].Duration - fade;
                v = vo;
                a = ao;
            }
        }
        filters.Add("[acat]alimiter=limit=0.98:level=0[aout]");

        args.AddRange(new[] { "-filter_complex", string.Join(";", filters), "-map", "[vcat]", "-map", "[aout]" });
        args.AddRange(EncoderArgs(plan.VideoEncoder, plan.VideoKbps));
        args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{plan.AudioKbps}k", "-movflags", "+faststart", req.OutputPath });
        return args;
    }

    /// <summary>Fügt die Clips zusammen. Gibt den Pfad der fertigen Datei zurück.</summary>
    public async Task<string> MergeAsync(MergeRequest req, IProgress<double>? progress, CancellationToken ct = default)
    {
        var probes = new List<ClipProbe>();
        foreach (var p in req.InputPaths) probes.Add(await ProbeAsync(p, ct));
        var plan = new ExportPlan { VideoEncoder = await GetVideoEncoderAsync(ct) };
        var outLen = MergeDuration(probes, req.FadeSeconds);
        Directory.CreateDirectory(Path.GetDirectoryName(req.OutputPath)!);

        void OnLine(string line)
        {
            if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out var us) && us > 0)
                progress?.Report(Math.Clamp(us / 1_000_000.0 / outLen, 0, 0.99));
        }

        var args = BuildMergeArgs(req, probes, plan);
        Log.Write("Zusammenfügen: ffmpeg " + string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
        var (code, _, stderr) = await RunAsync(FFmpeg, args, OnLine, ct);

        // Falls der Hardware-Encoder spinnt: mit Software nochmals
        if (code != 0 && plan.VideoEncoder != "libx264" && !ct.IsCancellationRequested)
        {
            Log.Write($"Zusammenfügen mit {plan.VideoEncoder} fehlgeschlagen, versuche libx264. {LastLines(stderr)}");
            _videoEncoder = plan.VideoEncoder = "libx264";
            args = BuildMergeArgs(req, probes, plan);
            (code, _, stderr) = await RunAsync(FFmpeg, args, OnLine, ct);
        }
        if (code != 0) throw new Exception("Zusammenfügen fehlgeschlagen: " + LastLines(stderr));

        progress?.Report(1);
        return req.OutputPath;
    }
}
