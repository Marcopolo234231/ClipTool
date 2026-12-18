namespace ClipTool.Core.Tests;

public class GifWatermarkTests
{
    private static readonly ClipProbe Probe1080 = new()
    {
        HasVideo = true, Width = 1920, Height = 1080, Fps = 60, Duration = 30, AudioTrackCount = 2,
    };

    private static ExportRequest Req(ExportMode mode = ExportMode.Mixed, string? logo = null,
        WatermarkCorner corner = WatermarkCorner.BottomRight, double opacity = 0.85, bool vertical = false,
        IReadOnlyList<EditRange>? ranges = null, string output = "out.mp4")
        => new()
        {
            InputPath = "in.mp4", OutputPath = output, Start = 5, End = 15, Mode = mode,
            Tracks = new[] { new ExportTrack(0, "Spiel", 100, false), new ExportTrack(1, "Mic", 100, false) },
            WatermarkPath = logo, WatermarkCorner = corner, WatermarkOpacity = opacity,
            Vertical = vertical, Ranges = ranges,
        };

    private static List<string> Build(ExportRequest req, ClipProbe? probe = null)
        => FFmpegService.BuildExportArgs(req, probe ?? Probe1080, new ExportPlan());

    private static string Fc(List<string> args) => args[args.IndexOf("-filter_complex") + 1];

    private static List<string> Maps(List<string> args)
        => args.Select((a, i) => (a, i)).Where(x => x.a == "-map").Select(x => args[x.i + 1]).ToList();

    // ---------- GIF ----------

    [Fact]
    public void Gif_ohne_Ton_mit_Palette_und_Endlosschleife()
    {
        var args = Build(Req(ExportMode.Gif, output: "out.gif"));
        var fc = Fc(args);
        Assert.Contains("[0:v]fps=15,scale=854:480:flags=lanczos[vbase]", fc);
        Assert.Contains("palettegen", fc);
        Assert.Contains("paletteuse", fc);
        Assert.DoesNotContain("[0:a", fc);
        Assert.Equal(new[] { "[vout]" }, Maps(args));
        Assert.Contains("-an", args);
        Assert.Equal("0", args[args.IndexOf("-loop") + 1]);
        Assert.DoesNotContain("-c:v", args);
        Assert.DoesNotContain("-movflags", args);
        Assert.Equal("out.gif", args[^1]);
    }

    [Fact]
    public void Gif_im_Hochformat_ist_schmal()
    {
        var fc = Fc(Build(Req(ExportMode.Gif, vertical: true)));
        Assert.Contains("scale=480:854:flags=lanczos", fc);
    }

    [Fact]
    public void Gif_mit_Tempo_nimmt_GIF_Bildrate_statt_Original()
    {
        var fc = Fc(Build(Req(ExportMode.Gif, ranges: new[] { new EditRange(7, 9, 0.5) })));
        Assert.Contains("[vcat]fps=15,", fc);
        Assert.DoesNotContain("fps=60", fc);
        Assert.DoesNotContain("atrim", fc);
    }

    [Fact]
    public void Gif_ohne_Bild_geht_nicht()
    {
        var probe = new ClipProbe { HasVideo = false, Duration = 30, AudioTrackCount = 1 };
        Assert.Throws<InvalidOperationException>(() => Build(Req(ExportMode.Gif), probe));
    }

    // ---------- Logo / Wasserzeichen ----------

    [Fact]
    public void Ohne_Logo_keine_zweite_Eingabe()
    {
        var args = Build(Req());
        Assert.Single(args, a => a == "-i");
    }

    [Fact]
    public void Logo_ist_zweite_Eingabe_und_wird_ueberlagert()
    {
        var args = Build(Req(logo: @"C:\Daten\logo.png"));
        var inputs = args.Select((a, i) => (a, i)).Where(x => x.a == "-i").Select(x => args[x.i + 1]).ToList();
        Assert.Equal(new[] { "in.mp4", @"C:\Daten\logo.png" }, inputs);
        var fc = Fc(args);
        // 15 % von 1920 = 288 px, Rand 3 % von 1080 = 32 px
        Assert.Contains("[1:v]scale=288:-1,format=rgba,colorchannelmixer=aa=0.85[wm]", fc);
        Assert.Contains("[0:v][wm]overlay=x=W-w-32:y=H-h-32[vout]", fc);
        Assert.Contains("[vout]", Maps(args));
        Assert.Contains("-c:v", args);
    }

    [Theory]
    [InlineData(WatermarkCorner.TopLeft, "x=32:y=32")]
    [InlineData(WatermarkCorner.TopRight, "x=W-w-32:y=32")]
    [InlineData(WatermarkCorner.BottomLeft, "x=32:y=H-h-32")]
    [InlineData(WatermarkCorner.BottomRight, "x=W-w-32:y=H-h-32")]
    public void Logo_Ecken(WatermarkCorner corner, string pos)
    {
        Assert.Contains("overlay=" + pos, Fc(Build(Req(logo: "logo.png", corner: corner))));
    }

    [Fact]
    public void Logo_voll_deckend_ohne_colorchannelmixer()
    {
        Assert.DoesNotContain("colorchannelmixer", Fc(Build(Req(logo: "logo.png", opacity: 1))));
    }

    [Fact]
    public void Logo_kommt_nach_Hochformat_Zuschnitt()
    {
        var fc = Fc(Build(Req(logo: "logo.png", vertical: true)));
        Assert.Contains("scale=1080:1920[vbase]", fc);
        Assert.Contains("[vbase][wm]overlay=", fc);
        // 15 % von 1080 = 162 px
        Assert.Contains("[1:v]scale=162:-1", fc);
    }

    [Fact]
    public void Logo_auch_im_Gif()
    {
        var fc = Fc(Build(Req(ExportMode.Gif, logo: "logo.png")));
        Assert.Contains("[vbase][wm]overlay=", fc);
        Assert.Contains("[vwm]split", fc);
    }

    [Fact]
    public void Logo_wird_bei_nur_Ton_ignoriert()
    {
        var args = Build(Req(ExportMode.AudioOnly, logo: "logo.png"));
        Assert.Single(args, a => a == "-i");
    }
}
