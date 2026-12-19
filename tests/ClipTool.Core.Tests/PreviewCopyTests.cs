namespace ClipTool.Core.Tests;

public class PreviewCopyTests
{
    [Fact]
    public void ObsClip_BrauchtKeineKopie()
    {
        var p = new ClipProbe { HasVideo = true, Fps = 30, NominalFps = 30, VideoStartTime = 0 };
        Assert.False(p.NeedsPreviewCopy);
    }

    [Fact]
    public void GameBarClip_MitWechselnderBildrate_BrauchtKopie()
    {
        // Werte aus einem echten Clip der Xbox Game Bar: avg 82620000/2786843, r 30/1, Start 0.059 s
        var p = new ClipProbe { HasVideo = true, Fps = 82620000.0 / 2786843, NominalFps = 30, VideoStartTime = 0.059067 };
        Assert.True(p.NeedsPreviewCopy);
        Assert.Equal(30, p.PreviewFps);
    }

    [Fact]
    public void NurVerschobenerStart_BrauchtKopie()
    {
        var p = new ClipProbe { HasVideo = true, Fps = 60, NominalFps = 60, VideoStartTime = 0.1 };
        Assert.True(p.NeedsPreviewCopy);
        Assert.Equal(60, p.PreviewFps);
    }

    [Fact]
    public void OhneVideo_KeineKopie()
    {
        var p = new ClipProbe { HasVideo = false, Fps = 0, NominalFps = 0, VideoStartTime = 1 };
        Assert.False(p.NeedsPreviewCopy);
    }

    [Fact]
    public void Argumente_FesteBildrate_OhneTon()
    {
        var args = FFmpegService.PreviewCopyArgs("in.mp4", 30, "libx264", "out.mp4");
        Assert.Contains("fps=fps=30:start_time=0,format=yuv420p", args);
        Assert.Contains("-an", args);
        Assert.Equal("30", args[args.IndexOf("-g") + 1]);
        Assert.Equal("ultrafast", args[args.IndexOf("-preset") + 1]);
        Assert.Equal("out.mp4", args[^1]);
    }

    [Fact]
    public void Argumente_HardwareEncoder_MitBitrate()
    {
        var args = FFmpegService.PreviewCopyArgs("in.mp4", 60, "h264_amf", "out.mp4");
        Assert.Equal("h264_amf", args[args.IndexOf("-c:v") + 1]);
        Assert.Contains("-b:v", args);
        Assert.DoesNotContain("-preset", args);
    }
}
