namespace ClipTool.Core.Tests;

public class ClipLibraryTests
{
    public ClipLibraryTests() => TestEnvironment.ResetData();

    // ---------- Dateinamen ----------

    [Theory]
    [InlineData("Ace in Ranked", "Ace in Ranked")]
    [InlineData("  Clutch  ", "Clutch")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a_b_c_d_e_f_g_h_i_j")]
    [InlineData("Ende...", "Ende")]
    [InlineData("Zeile\tmit Tab", "Zeile_mit Tab")]
    [InlineData("   ", "")]
    public void SanitizeFileName_ersetzt_ungueltige_Zeichen(string input, string expected)
        => Assert.Equal(expected, ClipLibrary.SanitizeFileName(input));

    [Fact]
    public void ThumbPathFor_ist_stabil_und_haengt_von_Pfad_und_Groesse_ab()
    {
        var a = ClipLibrary.ThumbPathFor("C:\\Clips\\A.mp4", 100);
        Assert.Equal(a, ClipLibrary.ThumbPathFor("C:\\Clips\\A.mp4", 100));
        Assert.Equal(a, ClipLibrary.ThumbPathFor("c:\\clips\\a.MP4", 100)); // Gross/klein egal
        Assert.NotEqual(a, ClipLibrary.ThumbPathFor("C:\\Clips\\A.mp4", 101));
        Assert.NotEqual(a, ClipLibrary.ThumbPathFor("C:\\Clips\\B.mp4", 100));
        Assert.EndsWith(".jpg", a);
        Assert.Equal(16, Path.GetFileNameWithoutExtension(a).Length);
    }

    // ---------- Scan ----------

    [Fact]
    public void Scan_findet_nur_Videos_ohne_Export_Ordner_neueste_zuerst()
    {
        var dir = TestEnvironment.NewFolder();
        TestEnvironment.CreateFile(dir, "alt.mp4", lastWrite: new DateTime(2025, 1, 1));
        TestEnvironment.CreateFile(dir, "neu.MKV", lastWrite: new DateTime(2025, 3, 1));
        TestEnvironment.CreateFile(dir, "mitte.mov", lastWrite: new DateTime(2025, 2, 1));
        TestEnvironment.CreateFile(dir, "notiz.txt");
        TestEnvironment.CreateFile(dir, "bild.jpg");
        var sub = Directory.CreateDirectory(Path.Combine(dir, "Exportiert")).FullName;
        TestEnvironment.CreateFile(sub, "export.mp4");

        var clips = new ClipLibrary().Scan(dir);

        Assert.Equal(new[] { "neu.MKV", "mitte.mov", "alt.mp4" }, clips.Select(c => c.FileName));
        Assert.All(clips, c => Assert.Equal("Unbekannt", c.Game));
    }

    [Fact]
    public void Scan_findet_Clips_in_Spiel_Ordnern_aber_nicht_in_Export_und_Screenshot_Ordnern()
    {
        var dir = TestEnvironment.NewFolder();
        TestEnvironment.CreateFile(dir, "oben.mp4");
        var game = Directory.CreateDirectory(Path.Combine(dir, "Valorant")).FullName;
        TestEnvironment.CreateFile(game, "ace.mp4");
        var shots = Directory.CreateDirectory(Path.Combine(dir, "Screenshots")).FullName;
        TestEnvironment.CreateFile(shots, "komisch.mp4");
        var ownExport = Directory.CreateDirectory(Path.Combine(dir, "MeineExporte")).FullName;
        TestEnvironment.CreateFile(ownExport, "export.mp4");
        var deep = Directory.CreateDirectory(Path.Combine(game, "tiefer")).FullName;
        TestEnvironment.CreateFile(deep, "zu-tief.mp4");

        var clips = new ClipLibrary().Scan(dir, new[] { ownExport });

        Assert.Equal(new[] { "ace.mp4", "oben.mp4" }, clips.Select(c => c.FileName).OrderBy(n => n));
    }

    // ---------- Ordner pro Spiel ----------

    [Theory]
    [InlineData("Valorant", "Valorant")]
    [InlineData("Counter-Strike 2", "Counter-Strike 2")]
    [InlineData("Halo: Infinite", "Halo_ Infinite")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("Unbekannt", "")]
    [InlineData("Screenshots", "Screenshots (Spiel)")]
    [InlineData("exportiert", "exportiert (Spiel)")]
    public void GameFolderName_ist_ein_gueltiger_Ordnername(string game, string expected)
        => Assert.Equal(expected, ClipLibrary.GameFolderName(game));

    [Fact]
    public void MoveToGameFolder_verschiebt_Datei_und_nimmt_Meta_und_Vorschaubild_mit()
    {
        var dir = TestEnvironment.NewFolder();
        var path = TestEnvironment.CreateFile(dir, "Replay 1.mp4", bytes: 42);
        var lib = new ClipLibrary();
        lib.SetMeta(path, new ClipMeta { Game = "Valorant", Exe = "VALORANT.exe", Favorite = true, FileSize = 42 });
        var thumb = ClipLibrary.ThumbPathFor(path, 42);
        File.WriteAllBytes(thumb, new byte[3]);

        var newPath = lib.MoveToGameFolder(path, dir);

        Assert.Equal(Path.Combine(dir, "Valorant", "Replay 1.mp4"), newPath);
        Assert.True(File.Exists(newPath));
        Assert.False(File.Exists(path));
        Assert.Null(lib.GetMeta(path));
        Assert.True(new ClipLibrary().GetMeta(newPath)!.Favorite);
        Assert.True(File.Exists(ClipLibrary.ThumbPathFor(newPath, 42)));
        Assert.False(File.Exists(thumb));

        // Schon am richtigen Ort → nichts tun
        Assert.Equal(newPath, lib.MoveToGameFolder(newPath, dir));
    }

    [Fact]
    public void MoveToGameFolder_laesst_Clips_ohne_Spiel_liegen()
    {
        var dir = TestEnvironment.NewFolder();
        var lib = new ClipLibrary();
        var ohneMeta = TestEnvironment.CreateFile(dir, "a.mp4");
        var ohneSpiel = TestEnvironment.CreateFile(dir, "b.mp4");
        lib.SetMeta(ohneSpiel, new ClipMeta { Game = "" });

        Assert.Equal(ohneMeta, lib.MoveToGameFolder(ohneMeta, dir));
        Assert.Equal(ohneSpiel, lib.MoveToGameFolder(ohneSpiel, dir));
        Assert.True(File.Exists(ohneMeta));
        Assert.True(File.Exists(ohneSpiel));
    }

    [Fact]
    public void MoveToGameFolder_ueberschreibt_nie_einen_vorhandenen_Clip()
    {
        var dir = TestEnvironment.NewFolder();
        var game = Directory.CreateDirectory(Path.Combine(dir, "CS2")).FullName;
        TestEnvironment.CreateFile(game, "clip.mp4", bytes: 5);
        var path = TestEnvironment.CreateFile(dir, "clip.mp4", bytes: 7);
        var lib = new ClipLibrary();
        lib.SetMeta(path, new ClipMeta { Game = "CS2" });

        var newPath = lib.MoveToGameFolder(path, dir);

        Assert.Equal(Path.Combine(game, "clip (2).mp4"), newPath);
        Assert.Equal(5, new FileInfo(Path.Combine(game, "clip.mp4")).Length);
        Assert.Equal(7, new FileInfo(newPath).Length);
    }

    [Fact]
    public void SortIntoGameFolders_sortiert_nur_Clips_mit_Spiel()
    {
        var dir = TestEnvironment.NewFolder();
        var lib = new ClipLibrary();
        var v = TestEnvironment.CreateFile(dir, "v.mp4");
        var r = TestEnvironment.CreateFile(dir, "r.mkv");
        TestEnvironment.CreateFile(dir, "unbekannt.mp4");
        TestEnvironment.CreateFile(dir, "notiz.txt");
        lib.SetMeta(v, new ClipMeta { Game = "Valorant" });
        lib.SetMeta(r, new ClipMeta { Game = "Roblox" });

        var (moved, failed) = lib.SortIntoGameFolders(dir);

        Assert.Equal(2, moved);
        Assert.Equal(0, failed);
        Assert.True(File.Exists(Path.Combine(dir, "Valorant", "v.mp4")));
        Assert.True(File.Exists(Path.Combine(dir, "Roblox", "r.mkv")));
        Assert.True(File.Exists(Path.Combine(dir, "unbekannt.mp4")));

        // Bibliothek sieht weiterhin alle drei Clips, mit Spiel
        var clips = lib.Scan(dir);
        Assert.Equal(3, clips.Count);
        Assert.Equal("Valorant", clips.Single(c => c.FileName == "v.mp4").Game);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Scan_mit_leerem_Ordner_gibt_leere_Liste(string folder)
        => Assert.Empty(new ClipLibrary().Scan(folder));

    [Fact]
    public void Scan_mit_fehlendem_Ordner_gibt_leere_Liste()
        => Assert.Empty(new ClipLibrary().Scan(Path.Combine(TestEnvironment.Root, "gibt-es-nicht")));

    // ---------- Meta ----------

    [Fact]
    public void CreateInfo_uebernimmt_Meta_und_Details_nur_bei_gleicher_Dateigroesse()
    {
        var dir = TestEnvironment.NewFolder();
        var path = TestEnvironment.CreateFile(dir, "clip.mp4", bytes: 50);
        var lib = new ClipLibrary();
        var saved = new DateTime(2025, 6, 1, 20, 15, 0);
        lib.SetMeta(path, new ClipMeta
        {
            Game = "Valorant", Title = "Ace", SavedAt = saved, Favorite = true,
            FileSize = 50, Duration = 30, AudioTracks = 3, Width = 1920, Height = 1080,
            Collections = { "Beste" }, TrackNames = { "Spiel", "Discord" },
        });

        var clip = lib.CreateInfo(path);
        Assert.Equal("Valorant", clip.Game);
        Assert.Equal("Ace", clip.DisplayTitle);
        Assert.Equal(saved, clip.Date);
        Assert.True(clip.Favorite);
        Assert.Equal(30, clip.Duration);
        Assert.Equal(3, clip.AudioTracks);
        Assert.Equal(new[] { "Beste" }, clip.Collections);
        Assert.Equal(new[] { "Spiel", "Discord" }, clip.TrackNames);

        // Datei wurde ersetzt (andere Grösse) → Länge usw. nicht mehr trauen
        File.WriteAllBytes(path, new byte[60]);
        var changed = lib.CreateInfo(path);
        Assert.Equal("Valorant", changed.Game);
        Assert.Equal(0, changed.Duration);
        Assert.Equal(0, changed.AudioTracks);
    }

    [Fact]
    public void DisplayTitle_nimmt_Spiel_wenn_kein_eigener_Name()
    {
        var clip = new ClipInfo { Path = "x.mp4", Game = "Roblox", Title = " " };
        Assert.Equal("Roblox", clip.DisplayTitle);
    }

    [Fact]
    public void Meta_wird_gespeichert_und_wieder_geladen()
    {
        var dir = TestEnvironment.NewFolder();
        var path = TestEnvironment.CreateFile(dir, "clip.mp4");
        var lib = new ClipLibrary();
        lib.SetFavorite(lib.CreateInfo(path), true);
        lib.SetMeta(Path.Combine(dir, "anderer.mp4"), new ClipMeta { Game = "CS2", Exe = "cs2.exe" });

        var reloaded = new ClipLibrary();
        Assert.True(reloaded.CreateInfo(path).Favorite);
        Assert.Equal("cs2.exe", reloaded.ExeForGame("CS2"));
        Assert.Null(reloaded.ExeForGame("Fortnite"));

        reloaded.RemoveMeta(path);
        Assert.Null(new ClipLibrary().GetMeta(path));
    }

    [Fact]
    public void Kaputte_clips_json_wird_gesichert_und_ignoriert()
    {
        File.WriteAllText(AppPaths.ClipsFile, "{ das ist kein json");
        var lib = new ClipLibrary();
        Assert.Null(lib.GetMeta("irgendwas.mp4"));
        Assert.True(File.Exists(AppPaths.ClipsFile + ".kaputt"));
    }

    // ---------- Umbenennen ----------

    [Fact]
    public void Rename_verschiebt_Datei_und_nimmt_Meta_mit()
    {
        var dir = TestEnvironment.NewFolder();
        var path = TestEnvironment.CreateFile(dir, "Replay 2025-06-01.mp4");
        var lib = new ClipLibrary();
        var clip = lib.CreateInfo(path);
        lib.SetFavorite(clip, true);

        var newPath = lib.Rename(clip, "  Ace: in Ranked  ");

        Assert.Equal(Path.Combine(dir, "Ace_ in Ranked.mp4"), newPath);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(newPath));
        Assert.Null(lib.GetMeta(path));
        var meta = new ClipLibrary().GetMeta(newPath)!;
        Assert.Equal("Ace: in Ranked", meta.Title); // Titel behält das Originalzeichen
        Assert.True(meta.Favorite);
    }

    [Fact]
    public void Rename_nur_Gross_Kleinschreibung_geht()
    {
        var dir = TestEnvironment.NewFolder();
        var path = TestEnvironment.CreateFile(dir, "clutch.mp4");
        var lib = new ClipLibrary();

        var newPath = lib.Rename(lib.CreateInfo(path), "Clutch");

        Assert.Equal(Path.Combine(dir, "Clutch.mp4"), newPath);
        Assert.Equal(new[] { "Clutch.mp4" }, Directory.GetFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public void Rename_mit_leerem_Namen_wirft()
    {
        var dir = TestEnvironment.NewFolder();
        var lib = new ClipLibrary();
        var clip = lib.CreateInfo(TestEnvironment.CreateFile(dir, "a.mp4"));
        Assert.Throws<ArgumentException>(() => lib.Rename(clip, " ... "));
    }

    [Fact]
    public void Rename_auf_bestehenden_Namen_wirft_und_laesst_Dateien_in_Ruhe()
    {
        var dir = TestEnvironment.NewFolder();
        var a = TestEnvironment.CreateFile(dir, "a.mp4");
        TestEnvironment.CreateFile(dir, "b.mp4");
        var lib = new ClipLibrary();

        Assert.Throws<IOException>(() => lib.Rename(lib.CreateInfo(a), "b"));
        Assert.True(File.Exists(a));
    }

    // ---------- Sammlungen ----------

    [Fact]
    public void AddCollection_ignoriert_Leeres_und_Doppelte()
    {
        var lib = new ClipLibrary();
        lib.AddCollection(" Beste ");
        lib.AddCollection("beste");
        lib.AddCollection("   ");
        lib.AddCollection("Lustig");
        Assert.Equal(new[] { "Beste", "Lustig" }, lib.Collections);
        Assert.Equal(new[] { "Beste", "Lustig" }, new ClipLibrary().Collections);
    }

    [Fact]
    public void RenameCollection_aendert_auch_die_Clips()
    {
        var dir = TestEnvironment.NewFolder();
        var path = TestEnvironment.CreateFile(dir, "a.mp4");
        var lib = new ClipLibrary();
        lib.AddCollection("Beste");
        lib.SetInCollection(lib.CreateInfo(path), "Beste", true);

        lib.RenameCollection("Beste", "Highlights");

        Assert.Equal(new[] { "Highlights" }, lib.Collections);
        Assert.Equal(new[] { "Highlights" }, new ClipLibrary().CreateInfo(path).Collections);
    }

    [Fact]
    public void RenameCollection_auf_bestehenden_Namen_wirft()
    {
        var lib = new ClipLibrary();
        lib.AddCollection("A");
        lib.AddCollection("B");
        Assert.Throws<ArgumentException>(() => lib.RenameCollection("A", "b"));
        // Nur Gross/klein ändern ist erlaubt
        lib.RenameCollection("A", "a");
        Assert.Equal(new[] { "a", "B" }, lib.Collections);
    }

    [Fact]
    public void DeleteCollection_entfernt_sie_aus_allen_Clips_aber_loescht_keine_Clips()
    {
        var dir = TestEnvironment.NewFolder();
        var path = TestEnvironment.CreateFile(dir, "a.mp4");
        var lib = new ClipLibrary();
        lib.AddCollection("Weg");
        lib.AddCollection("Bleibt");
        var clip = lib.CreateInfo(path);
        lib.SetInCollection(clip, "Weg", true);
        lib.SetInCollection(clip, "Bleibt", true);

        lib.DeleteCollection("Weg");

        Assert.Equal(new[] { "Bleibt" }, lib.Collections);
        Assert.Equal(new[] { "Bleibt" }, lib.CreateInfo(path).Collections);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void SetInCollection_doppelt_hinzufuegen_gibt_keinen_doppelten_Eintrag()
    {
        var dir = TestEnvironment.NewFolder();
        var lib = new ClipLibrary();
        var clip = lib.CreateInfo(TestEnvironment.CreateFile(dir, "a.mp4"));
        lib.SetInCollection(clip, "X", true);
        lib.SetInCollection(clip, "X", true);
        Assert.Equal(new[] { "X" }, clip.Collections);
        lib.SetInCollection(clip, "X", false);
        Assert.Empty(clip.Collections);
    }
}
