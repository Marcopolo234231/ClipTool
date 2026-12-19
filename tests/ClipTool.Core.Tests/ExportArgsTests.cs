using System.Globalization;

namespace ClipTool.Core.Tests;

public class ExportArgsTests
{
    private static readonly ClipProbe Probe1080 = new()
    {
        HasVideo = true, Width = 1920, Height = 1080, Fps = 60, Duration = 30, AudioTrackCount = 3,
    };

    private static ExportRequest Req(
        double start = 5, double end = 15,
        ExportMode mode = ExportMode.Mixed,
        IReadOnlyList<ExportTrack>? tracks = null,
        bool vertical = false, double cropX = 0.5,
        bool slow = false, double slowStart = 0, double slowEnd = 0, double slowFactor = 0.5,
        string? text = null)
        => new()
        {
            InputPath = "in.mp4", OutputPath = "out.mp4",
            Start = start, End = end, Mode = mode,
            Tracks = tracks ?? new[] { new ExportTrack(0, "Spiel", 100, false) },
            Vertical = vertical, CropX = cropX,
            SlowMotion = slow, SlowStart = slowStart, SlowEnd = slowEnd, SlowFactor = slowFactor,
            Text = text,
        };

    private static List<string> Build(ExportRequest req, ClipProbe? probe = null, ExportPlan? plan = null)
        => FFmpegService.BuildExportArgs(req, probe ?? Probe1080, plan ?? new ExportPlan());

    /// <summary>Wert nach einem Schalter, z.B. ValueOf(args, "-ss").</summary>
    private static string ValueOf(List<string> args, string flag)
    {
        var i = args.IndexOf(flag);
        Assert.True(i >= 0 && i + 1 < args.Count, $"{flag} fehlt in: {string.Join(' ', args)}");
        return args[i + 1];
    }

    private static List<string> Maps(List<string> args)
        => args.Select((a, i) => (a, i)).Where(x => x.a == "-map").Select(x => args[x.i + 1]).ToList();

    // ---------- Segmente / Zeitlupe ----------

    [Fact]
    public void GetSegments_ohne_Zeitlupe_ein_Stueck()
    {
        var segs = FFmpegService.GetSegments(Req(start: 5, end: 15));
        Assert.Equal(new[] { new ExportSegment(0, 10, 1) }, segs);
    }

    [Fact]
    public void GetSegments_Zeitlupe_in_der_Mitte_drei_Stuecke()
    {
        var segs = FFmpegService.GetSegments(Req(start: 5, end: 15, slow: true, slowStart: 8, slowEnd: 10));
        Assert.Equal(new[] { new ExportSegment(0, 3, 1), new ExportSegment(3, 5, 0.5), new ExportSegment(5, 10, 1) }, segs);
    }

    [Fact]
    public void GetSegments_Zeitlupe_wird_auf_den_Ausschnitt_begrenzt()
    {
        var segs = FFmpegService.GetSegments(Req(start: 5, end: 15, slow: true, slowStart: 0, slowEnd: 7));
        Assert.Equal(new[] { new ExportSegment(0, 2, 0.5), new ExportSegment(2, 10, 1) }, segs);
    }

    [Theory]
    [InlineData(8, 8.01, 0.5)] // zu kurz
    [InlineData(8, 10, 1)]     // Faktor 1 = keine Zeitlupe
    [InlineData(8, 10, 0)]     // ungültiger Faktor
    [InlineData(20, 25, 0.5)]  // ausserhalb vom Ausschnitt
    public void GetSegments_ungueltige_Zeitlupe_wird_ignoriert(double s, double e, double f)
    {
        var segs = FFmpegService.GetSegments(Req(start: 5, end: 15, slow: true, slowStart: s, slowEnd: e, slowFactor: f));
        Assert.Equal(new[] { new ExportSegment(0, 10, 1) }, segs);
    }

    [Fact]
    public void OutputDuration_rechnet_Zeitlupe_ein()
    {
        Assert.Equal(10, FFmpegService.OutputDuration(Req()), 6);
        // 2 s mit halber Geschwindigkeit → 4 s, also 2 s länger
        Assert.Equal(12, FFmpegService.OutputDuration(Req(slow: true, slowStart: 8, slowEnd: 10)), 6);
        Assert.Equal(16, FFmpegService.OutputDuration(Req(slow: true, slowStart: 8, slowEnd: 10, slowFactor: 0.25)), 6);
    }

    [Fact]
    public void OutputDuration_ist_nie_null()
        => Assert.True(FFmpegService.OutputDuration(Req(start: 10, end: 5)) > 0);

    // ---------- Auflösung ----------

    [Theory]
    [InlineData(false, 1920, 1080, null, 1920, 1080)]
    [InlineData(false, 1920, 1080, 720, 1280, 720)]
    [InlineData(false, 1280, 720, 1080, 1280, 720)]   // nie hochskalieren
    [InlineData(false, 2560, 1080, 540, 1280, 540)]   // Ultrawide
    [InlineData(false, 0, 0, null, 1920, 1080)]       // ffprobe wusste nichts
    [InlineData(true, 1920, 1080, null, 1080, 1920)]
    [InlineData(true, 1920, 1080, 720, 720, 1280)]
    [InlineData(true, 1920, 1080, 4000, 1080, 1920)]  // Hochformat höchstens 1080×1920
    public void OutputSize(bool vertical, int w, int h, int? maxH, int expW, int expH)
    {
        var size = FFmpegService.OutputSize(Req(vertical: vertical), new ClipProbe { Width = w, Height = h }, maxH);
        Assert.Equal((expW, expH), size);
        Assert.True(size.W % 2 == 0 && size.H % 2 == 0, "Grössen müssen gerade sein (für H.264)");
    }

    // ---------- Grundaufbau ----------

    [Fact]
    public void Einfacher_Export_hat_Zeiten_Eingang_Encoder_und_Ausgang()
    {
        var args = Build(Req(start: 5.25, end: 15.5));

        Assert.Equal("5.25", ValueOf(args, "-ss"));
        Assert.Equal("15.5", ValueOf(args, "-to"));
        Assert.Equal("in.mp4", ValueOf(args, "-i"));
        Assert.True(args.IndexOf("-ss") < args.IndexOf("-i"), "-ss muss vor -i stehen (schnelles Springen)");
        Assert.Equal("libx264", ValueOf(args, "-c:v"));
        Assert.Equal("20", ValueOf(args, "-crf"));
        Assert.Equal("aac", ValueOf(args, "-c:a"));
        Assert.Equal("192k", ValueOf(args, "-b:a"));
        Assert.Equal("+faststart", ValueOf(args, "-movflags"));
        Assert.Equal("out.mp4", args[^1]);
        Assert.Equal(new[] { "0:v:0", "[aout]" }, Maps(args));
        Assert.Equal("[0:a:0]volume=1[a0];[a0]alimiter=limit=0.98:level=0[aout]", ValueOf(args, "-filter_complex"));
    }

    [Fact]
    public void Negativer_Start_und_Ende_vor_Start_werden_korrigiert()
    {
        var args = Build(Req(start: -3, end: -5));
        Assert.Equal("0", ValueOf(args, "-ss"));
        Assert.Equal("0.1", ValueOf(args, "-to"));
    }

    [Fact]
    public void Zahlen_immer_mit_Punkt_auch_mit_deutscher_Spracheinstellung()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-CH");
            var args = Build(Req(start: 1.5, end: 9.75,
                tracks: new[] { new ExportTrack(0, "Spiel", 150, false) },
                slow: true, slowStart: 3, slowEnd: 4.5, slowFactor: 0.75));
            Assert.Equal("1.5", ValueOf(args, "-ss"));
            Assert.Equal("9.75", ValueOf(args, "-to"));
            var fc = ValueOf(args, "-filter_complex");
            Assert.Contains("volume=1.5", fc);
            Assert.Contains("atempo=0.75", fc);
            Assert.DoesNotContain(",5", fc.Replace("[", " ").Replace("]", " ")); // kein 1,5 o.ä.
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    // ---------- Ton ----------

    [Fact]
    public void Mixed_mischt_aktive_Spuren_mit_amix_ohne_Normalisieren()
    {
        var args = Build(Req(tracks: new[]
        {
            new ExportTrack(0, "Spiel", 100, false),
            new ExportTrack(1, "Discord", 200, false),
            new ExportTrack(2, "Mikro", 80, true),      // stumm
        }));

        var fc = ValueOf(args, "-filter_complex");
        Assert.Contains("[0:a:0]volume=1[a0]", fc);
        Assert.Contains("[0:a:1]volume=2[a1]", fc);
        Assert.DoesNotContain("0:a:2", fc);
        Assert.Contains("[a0][a1]amix=inputs=2:duration=longest:normalize=0,alimiter=limit=0.98:level=0[aout]", fc);
        Assert.Equal(new[] { "0:v:0", "[aout]" }, Maps(args));
    }

    [Fact]
    public void Spuren_mit_0_Prozent_oder_die_es_nicht_gibt_fallen_weg()
    {
        var args = Build(Req(tracks: new[]
        {
            new ExportTrack(0, "Spiel", 0, false),
            new ExportTrack(5, "Gibt es nicht", 100, false),
        }));
        Assert.Contains("-an", args);
        Assert.DoesNotContain("-filter_complex", args);
        Assert.DoesNotContain("-c:a", args);
        Assert.Equal(new[] { "0:v:0" }, Maps(args));
    }

    [Fact]
    public void Separate_behaelt_Spuren_getrennt_und_schreibt_Namen()
    {
        var args = Build(Req(mode: ExportMode.Separate, tracks: new[]
        {
            new ExportTrack(0, "Spiel", 100, false),
            new ExportTrack(1, "Mikro", 100, true),
            new ExportTrack(2, "Discord", 50, false),
        }));

        var fc = ValueOf(args, "-filter_complex");
        Assert.Contains("[0:a:0]volume=1[o0]", fc);
        Assert.Contains("[0:a:2]volume=0.5[o1]", fc);
        Assert.DoesNotContain("amix", fc);
        Assert.Equal(new[] { "0:v:0", "[o0]", "[o1]" }, Maps(args));
        Assert.Equal("title=Spiel", ValueOf(args, "-metadata:s:a:0"));
        Assert.Equal("title=Discord", ValueOf(args, "-metadata:s:a:1"));
        Assert.Contains("handler_name=Discord", args);
    }

    [Fact]
    public void Separate_KeepAllTracks_behaelt_alle_Spuren_in_Reihenfolge_stumme_werden_leise()
    {
        var req = new ExportRequest
        {
            InputPath = "in.mp4", OutputPath = "out.mp4", Start = 5, End = 15,
            Mode = ExportMode.Separate, KeepAllTracks = true,
            Tracks = new[]
            {
                new ExportTrack(2, "Discord", 50, false),
                new ExportTrack(0, "Mix", 100, false),
                new ExportTrack(1, "Mikro", 100, true),
                new ExportTrack(7, "Gibt es nicht", 100, false),
            },
        };
        var args = Build(req);

        var fc = ValueOf(args, "-filter_complex");
        Assert.Contains("[0:a:0]volume=1[o0]", fc);
        Assert.Contains("[0:a:1]volume=0[o1]", fc);
        Assert.Contains("[0:a:2]volume=0.5[o2]", fc);
        Assert.DoesNotContain("0:a:7", fc);
        Assert.Equal(new[] { "0:v:0", "[o0]", "[o1]", "[o2]" }, Maps(args));
        Assert.Equal("title=Mix", ValueOf(args, "-metadata:s:a:0"));
        Assert.Contains("title=Mikro", args);
        Assert.Contains("title=Discord", args);
    }

    [Fact]
    public void KeepAllTracks_gilt_nur_bei_Separate()
    {
        var req = new ExportRequest
        {
            InputPath = "in.mp4", OutputPath = "out.mp4", Start = 5, End = 15,
            Mode = ExportMode.Mixed, KeepAllTracks = true,
            Tracks = new[] { new ExportTrack(0, "Mix", 100, true), new ExportTrack(1, "Spiel", 100, false) },
        };
        var fc = ValueOf(Build(req), "-filter_complex");
        Assert.DoesNotContain("0:a:0", fc);
        Assert.Contains("[0:a:1]", fc);
    }

    [Fact]
    public void AudioOnly_macht_MP3_ohne_Video()
    {
        var args = Build(Req(mode: ExportMode.AudioOnly));
        Assert.Contains("-vn", args);
        Assert.Equal("libmp3lame", ValueOf(args, "-c:a"));
        Assert.DoesNotContain("-c:v", args);
        Assert.DoesNotContain("-movflags", args);
        Assert.DoesNotContain("0:v:0", args);
        Assert.Equal("out.mp4", args[^1]);
    }

    [Fact]
    public void Datei_ohne_Video_hat_keine_Videoargumente()
    {
        var probe = new ClipProbe { HasVideo = false, AudioTrackCount = 1 };
        var args = Build(Req(), probe);
        Assert.DoesNotContain("-c:v", args);
        Assert.Equal(new[] { "[aout]" }, Maps(args));
    }

    // ---------- Zeitlupe ----------

    [Fact]
    public void Zeitlupe_ueber_ganzen_Ausschnitt_ohne_split()
    {
        var args = Build(Req(start: 5, end: 15, slow: true, slowStart: 0, slowEnd: 30, slowFactor: 0.25));
        var fc = ValueOf(args, "-filter_complex");
        Assert.Contains("[0:v]setpts=(PTS-STARTPTS)/0.25[vsl]", fc);
        Assert.Contains("[vsl]fps=60[vout]", fc);
        // atempo kann nur bis 0.5, darum zweimal
        Assert.Contains("[0:a:0]atempo=0.5,atempo=0.5,volume=1[a0]", fc);
        Assert.DoesNotContain("split", fc);
        Assert.Equal(new[] { "[vout]", "[aout]" }, Maps(args));
    }

    [Fact]
    public void Zeitlupe_in_der_Mitte_teilt_Video_und_Ton_in_drei_Stuecke()
    {
        var args = Build(Req(start: 5, end: 15, slow: true, slowStart: 8, slowEnd: 10));
        var fc = ValueOf(args, "-filter_complex");

        Assert.Contains("[0:v]split=3[vin0][vin1][vin2]", fc);
        Assert.Contains("[vin1]trim=start=3:end=5,setpts=(PTS-STARTPTS)/0.5[vseg1]", fc);
        Assert.Contains("[vseg0][vseg1][vseg2]concat=n=3:v=1:a=0[vcat]", fc);
        Assert.Contains("[vcat]fps=60[vout]", fc);

        Assert.Contains("[0:a:0]asplit=3[ain0_0][ain0_1][ain0_2]", fc);
        Assert.Contains("[ain0_0]atrim=start=0:end=3,asetpts=PTS-STARTPTS[aseg0_0]", fc);
        Assert.Contains("[ain0_1]atrim=start=3:end=5,asetpts=PTS-STARTPTS,atempo=0.5[aseg0_1]", fc);
        Assert.Contains("[aseg0_0][aseg0_1][aseg0_2]concat=n=3:v=0:a=1,volume=1[a0]", fc);
    }

    // ---------- Bild ----------

    [Fact]
    public void Hochformat_schneidet_zu_und_skaliert()
    {
        var args = Build(Req(vertical: true, cropX: 1.7)); // wird auf 1 begrenzt
        var fc = ValueOf(args, "-filter_complex");
        Assert.Contains("[0:v]crop=w=trunc(ih*9/16/2)*2:h=ih:x=(iw-trunc(ih*9/16/2)*2)*1:y=0,scale=1080:1920[vout]", fc);
    }

    [Fact]
    public void MaxHeight_skaliert_herunter()
    {
        var args = Build(Req(), plan: new ExportPlan { MaxHeight = 720 });
        Assert.Contains("[0:v]scale=1280:720[vout]", ValueOf(args, "-filter_complex"));
    }

    [Fact]
    public void Text_nur_mit_Schrift_und_Textdatei()
    {
        Assert.DoesNotContain("drawtext", ValueOf(Build(Req(text: "GG")), "-filter_complex"));

        var plan = new ExportPlan { FontFile = @"C:\Windows\Fonts\arialbd.ttf", TextFile = @"C:\Temp\text_1.txt" };
        var fc = ValueOf(Build(Req(text: "GG"), plan: plan), "-filter_complex");
        Assert.Contains("drawtext=fontfile='C\\:/Windows/Fonts/arialbd.ttf':textfile='C\\:/Temp/text_1.txt':expansion=none", fc);
        Assert.Contains(":y=h-text_h-h*0.09", fc);
    }

    [Theory]
    [InlineData(@"C:\Windows\Fonts\arial.ttf", @"C\:/Windows/Fonts/arial.ttf")]
    [InlineData("/usr/share/fonts/a.ttf", "/usr/share/fonts/a.ttf")]
    [InlineData(@"C:\Users\O'Neil\t.txt", @"C\:/Users/O\'Neil/t.txt")]
    public void EscapeFilterPath(string input, string expected)
        => Assert.Equal(expected, FFmpegService.EscapeFilterPath(input));

    // ---------- Encoder ----------

    [Theory]
    [InlineData("h264_nvenc", "-cq")]
    [InlineData("h264_amf", "-qp_i")]
    [InlineData("h264_qsv", "-global_quality")]
    [InlineData("libx264", "-crf")]
    [InlineData("irgendwas", "-crf")]
    public void Encoder_mit_Qualitaetsstufe(string enc, string qualityFlag)
    {
        var args = Build(Req(), plan: new ExportPlan { VideoEncoder = enc });
        Assert.Contains(qualityFlag, args);
        Assert.DoesNotContain("-maxrate", args);
    }

    [Theory]
    [InlineData("h264_nvenc")]
    [InlineData("h264_amf")]
    [InlineData("h264_qsv")]
    [InlineData("libx264")]
    public void Encoder_mit_fester_Bitrate_fuer_Discord(string enc)
    {
        var args = Build(Req(), plan: new ExportPlan { VideoEncoder = enc, VideoKbps = 2500, AudioKbps = 96 });
        Assert.Equal(enc, ValueOf(args, "-c:v"));
        Assert.Equal("2500k", ValueOf(args, "-b:v"));
        Assert.Equal("2500k", ValueOf(args, "-maxrate"));
        Assert.Equal("5000k", ValueOf(args, "-bufsize"));
        Assert.Equal("96k", ValueOf(args, "-b:a"));
    }

    // ---------- Schriftgrösse ----------

    [Fact]
    public void FitFontSize_wird_bei_langem_Text_kleiner_aber_nie_unter_10()
    {
        Assert.Equal(70, FFmpegService.FitFontSize("GG", 70, 1920));
        Assert.True(FFmpegService.FitFontSize(new string('W', 80), 70, 1920) < 70);
        Assert.Equal(10, FFmpegService.FitFontSize(new string('W', 5000), 70, 1920));
    }

    [Fact]
    public void ComputeFontSize_gross_ist_groesser_als_klein()
    {
        int small = FFmpegService.ComputeFontSize("Hi", false, TextSize.Small, 1920, 1080);
        int medium = FFmpegService.ComputeFontSize("Hi", false, TextSize.Medium, 1920, 1080);
        int large = FFmpegService.ComputeFontSize("Hi", false, TextSize.Large, 1920, 1080);
        Assert.True(small < medium && medium < large);
        Assert.Equal(70, medium); // 0.065 × 1080
    }
}
