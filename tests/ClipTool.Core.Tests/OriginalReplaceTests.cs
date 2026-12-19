namespace ClipTool.Core.Tests;

public class OriginalReplaceTests
{
    public OriginalReplaceTests() => TestEnvironment.ResetData();

    [Fact]
    public void FinalPath_bleibt_bei_mp4_und_wird_sonst_mp4()
    {
        Assert.Equal(Path.Combine("C:", "a.mp4"), OriginalReplace.FinalPath(Path.Combine("C:", "a.mp4")));
        Assert.Equal(Path.Combine("C:", "a.MP4"), OriginalReplace.FinalPath(Path.Combine("C:", "a.MP4")));
        Assert.Equal(Path.Combine("C:", "a.mp4"), OriginalReplace.FinalPath(Path.Combine("C:", "a.mkv")));
    }

    [Fact]
    public void TempPath_liegt_im_gleichen_Ordner_und_wird_nicht_als_Clip_erkannt()
    {
        var dir = TestEnvironment.NewFolder();
        var original = TestEnvironment.CreateFile(dir, "clip.mp4");
        var temp = OriginalReplace.TempPath(original);
        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(original)), Path.GetDirectoryName(temp));
        Assert.EndsWith(".cliptool-neu.mp4", temp);

        File.WriteAllText(temp, "neu");
        var found = new ClipLibrary().Scan(dir).Select(c => c.FileName).ToList();
        Assert.Equal(new[] { "clip.mp4" }, found);
    }

    [Fact]
    public void Check_meldet_fehlende_Spuren_und_zu_kurze_Datei()
    {
        var ok = new ClipProbe { HasVideo = true, Duration = 9.9, AudioTrackCount = 3 };
        Assert.Null(OriginalReplace.Check(ok, 1000, true, 3, 10));
        Assert.NotNull(OriginalReplace.Check(ok, 0, true, 3, 10));
        Assert.NotNull(OriginalReplace.Check(ok, 1000, true, 1, 10));
        Assert.NotNull(OriginalReplace.Check(new ClipProbe { HasVideo = true, Duration = 3, AudioTrackCount = 3 }, 1000, true, 3, 10));
        Assert.NotNull(OriginalReplace.Check(new ClipProbe { HasVideo = false, Duration = 10, AudioTrackCount = 3 }, 1000, true, 3, 10));
    }

    [Fact]
    public void Replace_raeumt_Original_weg_und_schiebt_neue_Datei_hin()
    {
        var dir = TestEnvironment.NewFolder();
        var original = TestEnvironment.CreateFile(dir, "clip.mp4");
        File.WriteAllText(original, "alt");
        var temp = OriginalReplace.TempPath(original);
        File.WriteAllText(temp, "neu");
        var removed = new List<string>();

        var result = OriginalReplace.Replace(original, temp, p => { removed.Add(p); File.Delete(p); return true; });

        Assert.Equal(original, result);
        Assert.Equal(new[] { original }, removed);
        Assert.Equal("neu", File.ReadAllText(original));
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void Replace_aendert_nichts_wenn_Original_nicht_weg_kann()
    {
        var dir = TestEnvironment.NewFolder();
        var original = TestEnvironment.CreateFile(dir, "clip.mp4");
        File.WriteAllText(original, "alt");
        var temp = OriginalReplace.TempPath(original);
        File.WriteAllText(temp, "neu");

        Assert.Throws<IOException>(() => OriginalReplace.Replace(original, temp, _ => false));
        Assert.Equal("alt", File.ReadAllText(original));
        Assert.True(File.Exists(temp)); // aufräumen macht der Aufrufer (DeleteTemp)
        OriginalReplace.DeleteTemp(temp);
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void Replace_mkv_wird_mp4_aber_nie_ueber_eine_andere_Datei()
    {
        var dir = TestEnvironment.NewFolder();
        var original = TestEnvironment.CreateFile(dir, "clip.mkv");
        var temp = OriginalReplace.TempPath(original);
        File.WriteAllText(temp, "neu");

        var result = OriginalReplace.Replace(original, temp, p => { File.Delete(p); return true; });
        Assert.Equal(Path.Combine(Path.GetDirectoryName(original)!, "clip.mp4"), result);
        Assert.False(File.Exists(original));

        // Zweites Mal: clip.mp4 gibt es schon, dann lieber abbrechen
        var original2 = TestEnvironment.CreateFile(dir, "clip.mkv");
        File.WriteAllText(temp, "neu2");
        Assert.Throws<IOException>(() => OriginalReplace.Replace(original2, temp, p => { File.Delete(p); return true; }));
        Assert.True(File.Exists(original2));
    }

    [Fact]
    public void MoveMeta_nimmt_Spiel_und_Titel_mit()
    {
        var lib = new ClipLibrary();
        lib.SetMeta("C:\\Clips\\a.mkv", new ClipMeta { Game = "Valorant", Title = "Ace" });
        lib.MoveMeta("C:\\Clips\\a.mkv", "C:\\Clips\\a.mp4");
        Assert.Null(lib.GetMeta("C:\\Clips\\a.mkv"));
        Assert.Equal("Ace", lib.GetMeta("C:\\Clips\\a.mp4")!.Title);
    }
}
