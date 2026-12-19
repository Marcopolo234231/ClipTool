using System.Diagnostics;

namespace ClipTool.Core.Tests;

public class VideoFrameTests
{
    private static readonly ClipProbe Probe1080 = new()
    {
        HasVideo = true, Width = 1920, Height = 1080, Fps = 60, Duration = 30, AudioTrackCount = 1,
    };

    private static ExportRequest Req(VideoFrame frame, ExportMode mode = ExportMode.Mixed, string? text = null,
        string input = "in.mp4", string output = "out.mp4", double start = 5, double end = 15)
        => new()
        {
            InputPath = input, OutputPath = output, Start = start, End = end, Mode = mode,
            Tracks = new[] { new ExportTrack(0, "Spiel", 100, false) },
            Frame = frame, Text = text,
        };

    private static string Fc(List<string> args) => args[args.IndexOf("-filter_complex") + 1];

    private static List<string> Maps(List<string> args)
        => args.Select((a, i) => (a, i)).Where(x => x.a == "-map").Select(x => args[x.i + 1]).ToList();

    // ---------- Rechnungen ----------

    [Theory]
    [InlineData(0, 1920, 1080)]
    [InlineData(90, 1080, 1920)]
    [InlineData(180, 1920, 1080)]
    [InlineData(270, 1080, 1920)]
    [InlineData(-90, 1080, 1920)]
    [InlineData(450, 1080, 1920)]
    public void RotatedSize_tauscht_bei_90_Grad(int rot, int w, int h)
        => Assert.Equal((w, h), FrameMath.RotatedSize(1920, 1080, rot));

    [Fact]
    public void DefaultCrop_916_ist_mittig_und_volle_Hoehe()
    {
        var c = FrameMath.DefaultCrop(9.0 / 16, 1920, 1080);
        Assert.Equal(1, c.H, 6);
        Assert.Equal(1080 * 9.0 / 16 / 1920, c.W, 6);
        Assert.Equal((1 - c.W) / 2, c.X, 6);
    }

    [Fact]
    public void DefaultCrop_169_auf_Hochkant_ist_volle_Breite()
    {
        var c = FrameMath.DefaultCrop(16.0 / 9, 1080, 1920);
        Assert.Equal(1, c.W, 6);
        Assert.Equal(1080 * 9.0 / 16 / 1920, c.H, 6);
    }

    [Fact]
    public void Move_bleibt_im_Bild()
    {
        var c = FrameMath.Move(new CropBox(0.5, 0.5, 0.3, 0.3), 0.9, -0.9);
        Assert.Equal(0.7, c.X, 6);
        Assert.Equal(0, c.Y, 6);
        Assert.Equal(0.3, c.W, 6);
    }

    [Fact]
    public void ResizeFromCorner_haelt_Seitenverhaeltnis()
    {
        // Ecke oben links bleibt, nach rechts unten ziehen
        var c = FrameMath.ResizeFromCorner(0.1, 0.1, 0.4, 0.9, 9.0 / 16, 1920, 1080);
        Assert.Equal(9.0 / 16, c.W * 1920 / (c.H * 1080), 3);
        Assert.Equal(0.1, c.X, 6);
        Assert.Equal(0.1, c.Y, 6);
        Assert.True(c.Bottom <= 1 + 1e-9);
    }

    [Fact]
    public void ResizeFromCorner_nach_links_oben()
    {
        var c = FrameMath.ResizeFromCorner(0.8, 0.8, 0.2, 0.2, null, 1920, 1080);
        Assert.Equal(new CropBox(0.2, 0.2, 0.6, 0.6), c with { X = Math.Round(c.X, 6), Y = Math.Round(c.Y, 6), W = Math.Round(c.W, 6), H = Math.Round(c.H, 6) });
    }

    [Fact]
    public void ResizeFromCorner_wird_nicht_winzig()
    {
        var c = FrameMath.ResizeFromCorner(0.5, 0.5, 0.5001, 0.5001, 1, 1920, 1080);
        Assert.True(c.W * 1920 >= FrameMath.MinCropPixels - 1e-6);
    }

    [Fact]
    public void ResizeFromCorner_geht_nicht_ueber_den_Rand()
    {
        var c = FrameMath.ResizeFromCorner(0.9, 0.5, 2, 2, 1, 1920, 1080);
        Assert.True(c.Right <= 1 + 1e-9 && c.Bottom <= 1 + 1e-9);
        Assert.Equal(1, c.W * 1920 / (c.H * 1080), 3);
    }

    [Fact]
    public void Zoom_rein_und_raus_bleibt_im_Bild()
    {
        var full = FrameMath.DefaultCrop(16.0 / 9, 1920, 1080);
        var zin = FrameMath.Zoom(full, 0.5, 16.0 / 9, 1920, 1080);
        Assert.Equal(0.5, zin.W, 6);
        Assert.Equal(0.25, zin.X, 6);
        var zout = FrameMath.Zoom(zin, 10, 16.0 / 9, 1920, 1080);
        Assert.Equal(1, zout.W, 6);
        Assert.Equal(1, zout.H, 6);
    }

    [Fact]
    public void FitToRatio_macht_Quadrat()
    {
        var c = FrameMath.FitToRatio(CropBox.Full, 1, 1920, 1080);
        Assert.Equal(1, c.W * 1920 / (c.H * 1080), 3);
        Assert.True(c.H <= 1 + 1e-9);
    }

    [Fact]
    public void CropPixels_gerade_und_im_Bild()
    {
        var (x, y, w, h) = FrameMath.CropPixels(new CropBox(0.6789, 0.3333, 0.3211, 0.6667), 1920, 1080);
        Assert.True(w % 2 == 0 && h % 2 == 0);
        Assert.True(x + w <= 1920 && y + h <= 1080);
    }

    [Theory]
    [InlineData(FrameFormat.Original, 0, null, 1920, 1080)]
    [InlineData(FrameFormat.Original, 90, null, 1080, 1920)]
    [InlineData(FrameFormat.Original, 90, 720, 720, 1280)]
    [InlineData(FrameFormat.Vertical916, 0, null, 1080, 1920)]
    [InlineData(FrameFormat.Vertical916, 0, 720, 720, 1280)]
    [InlineData(FrameFormat.Square, 0, null, 1080, 1080)]
    [InlineData(FrameFormat.Portrait45, 0, null, 1080, 1350)]
    [InlineData(FrameFormat.Wide169, 90, null, 1920, 1080)]
    [InlineData(FrameFormat.Wide169, 0, 480, 854, 480)]
    public void OutputSize_je_Format(FrameFormat format, int rot, int? max, int w, int h)
    {
        var f = new VideoFrame { Format = format, Rotation = rot };
        Assert.Equal((w, h), FrameMath.OutputSize(f, 1920, 1080, max));
    }

    [Fact]
    public void OutputSize_Frei_ist_Ausschnittgroesse()
    {
        var f = new VideoFrame { Format = FrameFormat.Free, Crop = new CropBox(0, 0, 0.5, 0.5) };
        Assert.Equal((960, 540), FrameMath.OutputSize(f, 1920, 1080, null));
    }

    [Theory]
    [InlineData(0, false, false, "")]
    [InlineData(90, false, false, "transpose=clock")]
    [InlineData(270, false, false, "transpose=cclock")]
    [InlineData(180, false, false, "hflip,vflip")]
    [InlineData(180, true, false, "vflip")]
    [InlineData(0, true, true, "hflip,vflip")]
    [InlineData(90, true, false, "transpose=clock,hflip")]
    public void RotateFilters(int rot, bool fh, bool fv, string expected)
        => Assert.Equal(expected, string.Join(",", FrameMath.RotateFilters(new VideoFrame { Rotation = rot, FlipH = fh, FlipV = fv })));

    // ---------- Export-Argumente ----------

    [Fact]
    public void Drehen_ohne_Zuschneiden()
    {
        var args = FFmpegService.BuildExportArgs(Req(new VideoFrame { Rotation = 90 }), Probe1080, new ExportPlan());
        Assert.Contains("[0:v]transpose=clock[vfr]", Fc(args));
        Assert.Equal("[vfr]", Maps(args)[0]);
    }

    [Fact]
    public void Hochformat_mit_freiem_Ausschnitt()
    {
        var crop = new CropBox(0.1, 0.2, 0.25, 0.5); // 480×540 Pixel
        var frame = new VideoFrame { Format = FrameFormat.Vertical916, Crop = crop };
        var args = FFmpegService.BuildExportArgs(Req(frame), Probe1080, new ExportPlan());
        Assert.Contains("[0:v]crop=480:540:192:216,scale=1080:1920[vfr]", Fc(args));
    }

    [Fact]
    public void Unscharfer_Rand_hat_split_blur_und_overlay()
    {
        var frame = new VideoFrame { Format = FrameFormat.Vertical916, Fill = FillMode.Blur, Crop = new CropBox(0.3, 0, 0.3, 1) };
        var fc = Fc(FFmpegService.BuildExportArgs(Req(frame), Probe1080, new ExportPlan()));
        Assert.Contains("[0:v]split[fbg][ffg]", fc);
        Assert.Contains("boxblur", fc);
        Assert.Contains("[ffg]scale=1080:1920:force_original_aspect_ratio=decrease", fc);
        Assert.Contains("overlay=x=(W-w)/2:y=(H-h)/2[vfr]", fc);
        Assert.DoesNotContain("crop=162", fc); // Ausschnitt wird beim unscharfen Rand nicht benutzt
    }

    [Fact]
    public void Unscharfer_Rand_bei_Original_ist_normales_Zuschneiden()
    {
        var frame = new VideoFrame { Format = FrameFormat.Original, Fill = FillMode.Blur };
        Assert.False(frame.UsesBlur);
    }

    [Fact]
    public void Gif_mit_Drehen_hat_fps_vorne()
    {
        var args = FFmpegService.BuildExportArgs(
            Req(new VideoFrame { Rotation = 270 }, ExportMode.Gif, output: "out.gif"), Probe1080, new ExportPlan());
        Assert.Contains("[0:v]fps=15,transpose=cclock,scale=480:854:flags=lanczos[vfr]", Fc(args));
    }

    [Fact]
    public void Text_bei_Hochformat_benutzt_Hochformat_Groesse()
    {
        var plan = new ExportPlan { FontFile = "font.ttf", TextFile = "t.txt" };
        var fc = Fc(FFmpegService.BuildExportArgs(
            Req(new VideoFrame { Format = FrameFormat.Vertical916, Crop = FrameMath.DefaultCrop(9.0 / 16, 1920, 1080) }, text: "Hi"),
            Probe1080, plan));
        int fs = FFmpegService.ComputeFontSize("Hi", true, TextSize.Medium, 1080, 1920);
        Assert.Contains($"[vfr]drawtext=", fc);
        Assert.Contains($"fontsize={fs}:", fc);
    }

    // ---------- Echt mit FFmpeg (nur wenn installiert) ----------

    private static string? Which(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var p = Path.Combine(dir, exe);
            if (File.Exists(p)) return p;
            if (File.Exists(p + ".exe")) return p + ".exe";
        }
        return null;
    }

    private static (int code, string output) Run(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var errTask = p.StandardError.ReadToEndAsync();
        var outText = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, outText + errTask.Result);
    }

    public static IEnumerable<object[]> RealCases() => new[]
    {
        new object[] { new VideoFrame { Rotation = 90, FlipH = true }, 1080, 1920 },
        new object[] { new VideoFrame { Format = FrameFormat.Vertical916, Crop = new CropBox(0.6, 0.1, 0.2, 0.6) }, 1080, 1920 },
        new object[] { new VideoFrame { Format = FrameFormat.Vertical916, Fill = FillMode.Blur }, 1080, 1920 },
        new object[] { new VideoFrame { Format = FrameFormat.Square, Rotation = 180, Crop = FrameMath.DefaultCrop(1, 1920, 1080) }, 1080, 1080 },
        new object[] { new VideoFrame { Format = FrameFormat.Free, Crop = new CropBox(0.1, 0.1, 0.33, 0.47) }, 634, 508 },
    };

    [Theory]
    [MemberData(nameof(RealCases))]
    public void Echter_Export_hat_richtige_Groesse(VideoFrame frame, int expW, int expH)
    {
        var ffmpeg = Which("ffmpeg");
        var ffprobe = Which("ffprobe");
        if (ffmpeg == null || ffprobe == null) return; // ohne FFmpeg nur die Argument-Tests

        var dir = Path.Combine(Path.GetTempPath(), "cliptool_frame_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, "in.mp4");
            var (c0, o0) = Run(ffmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=30:duration=2",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
                "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", input,
            });
            Assert.True(c0 == 0, o0);

            var output = Path.Combine(dir, "out.mp4");
            var probe = new ClipProbe { HasVideo = true, Width = 1920, Height = 1080, Fps = 30, Duration = 2, AudioTrackCount = 1 };
            var args = FFmpegService.BuildExportArgs(Req(frame, input: input, output: output, start: 0, end: 1), probe,
                new ExportPlan { VideoEncoder = "libx264" });
            args.Remove("-progress"); args.Remove("pipe:1");
            var (c1, o1) = Run(ffmpeg, args);
            Assert.True(c1 == 0, o1);

            var (c2, size) = Run(ffprobe, new[]
            {
                "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "csv=p=0", output,
            });
            Assert.True(c2 == 0, size);
            Assert.Equal($"{expW},{expH}", size.Trim());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
