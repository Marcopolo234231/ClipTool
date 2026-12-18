namespace ClipTool.Core.Tests;

public class MergeArgsTests
{
    private static ClipProbe P(double dur, int w = 1920, int h = 1080, double fps = 60, int tracks = 1)
        => new() { HasVideo = true, Width = w, Height = h, Fps = fps, Duration = dur, AudioTrackCount = tracks };

    private static MergeRequest Req(int n, double fade = 0, bool firstIsMix = true) => new()
    {
        InputPaths = Enumerable.Range(1, n).Select(i => $"clip{i}.mp4").ToList(),
        OutputPath = "out.mp4", FadeSeconds = fade, FirstTrackIsMix = firstIsMix,
    };

    private static string Filter(List<string> args) => args[args.IndexOf("-filter_complex") + 1];

    [Fact]
    public void Harter_Schnitt_haengt_mit_concat_an()
    {
        var args = FFmpegService.BuildMergeArgs(Req(3), new[] { P(10), P(5), P(8) }, new ExportPlan());
        var fc = Filter(args);
        Assert.Equal(3, args.Count(a => a == "-i"));
        Assert.Contains("[v0][a0][v1][a1][v2][a2]concat=n=3:v=1:a=1[vcat][acat]", fc);
        Assert.Contains("[1:v]scale=1920:1080:force_original_aspect_ratio=decrease,pad=1920:1080:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=60,format=yuv420p,trim=duration=5,setpts=PTS-STARTPTS[v1]", fc);
        Assert.DoesNotContain("xfade", fc);
        Assert.Equal("out.mp4", args[^1]);
    }

    [Fact]
    public void Ueberblendung_rechnet_Startzeiten_richtig()
    {
        var probes = new[] { P(10), P(5), P(8) };
        var fc = Filter(FFmpegService.BuildMergeArgs(Req(3, fade: 0.5), probes, new ExportPlan()));
        Assert.Contains("[v0][v1]xfade=transition=fade:duration=0.5:offset=9.5[vx1]", fc);
        // nach zwei Clips: 10 + 5 - 0.5 = 14.5 → nächster ab 14
        Assert.Contains("[vx1][v2]xfade=transition=fade:duration=0.5:offset=14[vcat]", fc);
        Assert.Contains("[ax1][a2]acrossfade=d=0.5[acat]", fc);
        Assert.Equal(22, FFmpegService.MergeDuration(probes, 0.5), 6);
    }

    [Fact]
    public void Ueberblendung_wird_fuer_kurze_Clips_gekuerzt()
    {
        Assert.Equal(0.4, FFmpegService.EffectiveFade(new[] { P(10), P(0.8) }, 1));
        Assert.Equal(0, FFmpegService.EffectiveFade(new[] { P(10) }, 1));
    }

    [Fact]
    public void Erster_Clip_bestimmt_Groesse_und_Bildrate()
    {
        var fc = Filter(FFmpegService.BuildMergeArgs(Req(2), new[] { P(5, 1280, 721, 30), P(5) }, new ExportPlan()));
        Assert.Contains("scale=1280:720:", fc);
        Assert.Contains("fps=30,", fc);
    }

    [Fact]
    public void Ton_Gesamtmix_nur_Spur_1_sonst_alle_mischen_ohne_Ton_Stille()
    {
        var probes = new[] { P(5, tracks: 3), P(4, tracks: 0) };
        var mix = Filter(FFmpegService.BuildMergeArgs(Req(2, firstIsMix: true), probes, new ExportPlan()));
        Assert.Contains("[0:a:0]aresample=48000", mix);
        Assert.Contains("anullsrc=r=48000:cl=stereo,atrim=duration=4", mix);

        var all = Filter(FFmpegService.BuildMergeArgs(Req(2, firstIsMix: false), probes, new ExportPlan()));
        Assert.Contains("[0:a:0][0:a:1][0:a:2]amix=inputs=3:duration=longest:normalize=0", all);
    }

    [Fact]
    public void Weniger_als_zwei_Clips_gibt_Fehler()
        => Assert.Throws<ArgumentException>(() => FFmpegService.BuildMergeArgs(Req(1), new[] { P(5) }, new ExportPlan()));
}
