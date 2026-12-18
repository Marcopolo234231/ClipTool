namespace ClipTool.Core.Tests;

public class EditRangesTests
{
    private static ExportRequest Req(double start, double end, params EditRange[] ranges) => new()
    {
        InputPath = "in.mp4", OutputPath = "out.mp4", Start = start, End = end,
        Tracks = new[] { new ExportTrack(0, "Spiel", 100, false) },
        Ranges = ranges,
    };

    private static readonly ClipProbe Probe = new()
    {
        HasVideo = true, Width = 1920, Height = 1080, Fps = 60, Duration = 30, AudioTrackCount = 1,
    };

    private static string Filter(ExportRequest req)
    {
        var args = FFmpegService.BuildExportArgs(req, Probe, new ExportPlan());
        return args[args.IndexOf("-filter_complex") + 1];
    }

    // ---------- Liste ----------

    [Fact]
    public void Add_neuer_Bereich_schneidet_alten_auseinander()
    {
        var list = EditRanges.Add(new[] { new EditRange(2, 8, 0.5) }, new EditRange(4, 5, 2));
        Assert.Equal(new[] { new EditRange(2, 4, 0.5), new EditRange(4, 5, 2), new EditRange(5, 8, 0.5) }, list);
    }

    [Fact]
    public void Add_mit_Faktor_1_setzt_auf_normal_zurueck()
    {
        var list = EditRanges.Add(new[] { new EditRange(2, 8, 0.5) }, new EditRange(1, 5, 1));
        Assert.Equal(new[] { new EditRange(5, 8, 0.5) }, list);
    }

    [Fact]
    public void Add_umgedrehte_Zeiten_und_Sortierung()
    {
        var list = EditRanges.Add(new[] { new EditRange(6, 7, EditRange.Cut) }, new EditRange(3, 1, 1.5));
        Assert.Equal(new[] { new EditRange(1, 3, 1.5), new EditRange(6, 7, 0) }, list);
    }

    [Fact]
    public void CutAt_findet_Schnitt()
    {
        var list = new[] { new EditRange(2, 4, 0.5), new EditRange(5, 6, EditRange.Cut) };
        Assert.Null(EditRanges.CutAt(list, 3));
        Assert.Equal(6, EditRanges.CutAt(list, 5.5)!.End);
    }

    // ---------- Segmente ----------

    [Fact]
    public void Rausschneiden_laesst_Stueck_weg()
    {
        var segs = FFmpegService.GetSegments(Req(5, 15, new EditRange(8, 10, EditRange.Cut)));
        Assert.Equal(new[] { new ExportSegment(0, 3, 1), new ExportSegment(5, 10, 1) }, segs);
        Assert.Equal(8, FFmpegService.OutputDuration(Req(5, 15, new EditRange(8, 10, EditRange.Cut))), 6);
    }

    [Fact]
    public void Mehrere_Bereiche_mit_Zeitlupe_Zeitraffer_und_Schnitt()
    {
        var req = Req(0, 10, new EditRange(1, 2, 0.5), new EditRange(4, 6, 2), new EditRange(8, 9, EditRange.Cut));
        Assert.Equal(new[]
        {
            new ExportSegment(0, 1, 1), new ExportSegment(1, 2, 0.5), new ExportSegment(2, 4, 1),
            new ExportSegment(4, 6, 2), new ExportSegment(6, 8, 1), new ExportSegment(9, 10, 1),
        }, FFmpegService.GetSegments(req));
        // 1 + 2 + 2 + 1 + 2 + 1
        Assert.Equal(9, FFmpegService.OutputDuration(req), 6);
    }

    [Fact]
    public void Ranges_gilt_statt_alter_Zeitlupe()
    {
        var req = new ExportRequest
        {
            InputPath = "in.mp4", OutputPath = "out.mp4", Start = 0, End = 10,
            Tracks = Array.Empty<ExportTrack>(),
            SlowMotion = true, SlowStart = 1, SlowEnd = 3,
            Ranges = Array.Empty<EditRange>(),
        };
        Assert.Equal(new[] { new ExportSegment(0, 10, 1) }, FFmpegService.GetSegments(req));
    }

    [Fact]
    public void Alles_rausgeschnitten_gibt_Fehler()
    {
        var req = Req(5, 15, new EditRange(0, 30, EditRange.Cut));
        Assert.Empty(FFmpegService.GetSegments(req));
        Assert.Throws<InvalidOperationException>(() => FFmpegService.BuildExportArgs(req, Probe, new ExportPlan()));
    }

    // ---------- FFmpeg-Argumente ----------

    [Fact]
    public void Schnell_ueber_ganzen_Ausschnitt_ohne_split()
    {
        var fc = Filter(Req(5, 15, new EditRange(0, 30, 2)));
        Assert.Contains("[0:v]setpts=(PTS-STARTPTS)/2[vsl]", fc);
        Assert.Contains("[0:a:0]atempo=2,volume=1[a0]", fc);
        Assert.DoesNotContain("split", fc);
    }

    [Fact]
    public void Schnitt_am_Anfang_trimmt_auch_bei_nur_einem_Stueck()
    {
        var fc = Filter(Req(5, 15, new EditRange(5, 7, EditRange.Cut)));
        Assert.Contains("[0:v]split=1[vin0]", fc);
        Assert.Contains("[vin0]trim=start=2:end=10,setpts=(PTS-STARTPTS)/1[vseg0]", fc);
        Assert.Contains("[ain0_0]atrim=start=2:end=10,asetpts=PTS-STARTPTS[aseg0_0]", fc);
    }

    [Fact]
    public void Schnitt_in_der_Mitte_fuegt_Rest_zusammen()
    {
        var fc = Filter(Req(5, 15, new EditRange(8, 10, EditRange.Cut)));
        Assert.Contains("[0:v]split=2[vin0][vin1]", fc);
        Assert.Contains("[vin1]trim=start=5:end=10,", fc);
        Assert.Contains("[vseg0][vseg1]concat=n=2:v=1:a=0[vcat]", fc);
        Assert.Contains("[aseg0_0][aseg0_1]concat=n=2:v=0:a=1,volume=1[a0]", fc);
    }

    [Fact]
    public void Vierfach_schnell_braucht_zweimal_atempo()
    {
        var fc = Filter(Req(0, 10, new EditRange(0, 10, 4)));
        Assert.Contains("atempo=2,atempo=2", fc);
    }
}
