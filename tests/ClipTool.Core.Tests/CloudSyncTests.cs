using System.Security.Cryptography;
using System.Text;

namespace ClipTool.Core.Tests;

public class CloudSyncTests
{
    private readonly string _clips = TestEnvironment.NewFolder();
    private readonly string _cloud = TestEnvironment.NewFolder();
    private readonly ClipLibrary _lib;
    private readonly AppSettings _s;
    /// <summary>Was „Google Drive“ meldet. Standard: alles fertig hochgeladen.</summary>
    private Func<string, UploadState> _drive = Done;
    private bool _inUse;

    public CloudSyncTests()
    {
        TestEnvironment.ResetData();
        _lib = new ClipLibrary();
        _s = new AppSettings { CloudEnabled = true, CloudFolder = _cloud, CloudSince = DateTime.Now.AddDays(-30) };
    }

    private static string Md5(string file) => Convert.ToHexString(MD5.HashData(File.ReadAllBytes(file)));
    private static UploadState Done(string file) => new(true, "1AbC", Md5(file));

    private string AddClip(string name, int ageDays, string game = "", int bytes = 10)
    {
        var date = DateTime.Now.AddDays(-ageDays).AddMinutes(-1);
        var path = TestEnvironment.CreateFile(_clips, name, bytes, date);
        _lib.SetMeta(path, new ClipMeta { Game = game, SavedAt = date, FileSize = bytes, Duration = 5, Favorite = true });
        return path;
    }

    private async Task<(CloudStatus Status, bool Changed)> Run()
        => (await new CloudSync(_lib, f => _drive(f)) { IsInUse = _ => _inUse }.RunAsync(_s, _clips))!.Value;

    [Fact]
    public async Task Neuer_Clip_wird_kopiert_und_bleibt_auf_dem_PC()
    {
        var clip = AddClip("a.mp4", ageDays: 1);
        var (status, changed) = await Run();
        Assert.True(File.Exists(clip));
        Assert.True(File.Exists(Path.Combine(_cloud, "a.mp4")));
        Assert.False(changed);
        Assert.Equal(new CloudStatus(1, 0, 0, ""), status);
    }

    [Fact]
    public async Task Alter_bestaetigter_Clip_liegt_danach_nur_noch_bei_Google()
    {
        var clip = AddClip("a.mp4", ageDays: 8, game: "Valorant");
        File.WriteAllText(ClipLibrary.ThumbPathFor(clip, 10), "bild");
        var (status, changed) = await Run();

        Assert.False(File.Exists(clip));
        Assert.True(changed);
        Assert.Equal(1, status.OnlyCloud);
        var info = Assert.Single(_lib.ScanOffloaded(_cloud));
        Assert.True(info.InCloud);
        Assert.True(info.Favorite);
        Assert.Equal("Valorant", info.Game);
        Assert.Equal(5, info.Duration);
        Assert.True(File.Exists(info.ThumbnailPath));
        // Auch nach einem Neustart noch da
        Assert.Single(new ClipLibrary().ScanOffloaded(_cloud));
    }

    public static TheoryData<bool?, string, string?> NichtBestaetigt => new()
    {
        { false, "1AbC", null },        // Upload läuft noch
        { null, "", null },             // kein Google-Drive-Laufwerk
        { true, "", null },             // keine ID
        { true, "local-123", null },    // nur vorläufige ID
        { true, "1AbC", "" },           // keine Prüfsumme
        { true, "1AbC", "00000000000000000000000000000000" }, // andere Prüfsumme
    };

    [Theory]
    [MemberData(nameof(NichtBestaetigt))]
    public async Task Ohne_sichere_Bestaetigung_wird_nie_geloescht(bool? committed, string id, string? md5)
    {
        var clip = AddClip("a.mp4", ageDays: 100);
        _s.CloudIncludeOld = true;
        _drive = f => new UploadState(committed, id, md5 ?? Md5(f));
        await Run();
        var (status, _) = await Run();
        Assert.True(File.Exists(clip));
        Assert.Equal(1, status.Waiting);
        Assert.Equal(committed == false, status.Problem == "");
    }

    [Fact]
    public async Task Offener_Clip_wird_erst_spaeter_geloescht()
    {
        var clip = AddClip("a.mp4", ageDays: 8);
        _inUse = true;
        await Run();
        Assert.True(File.Exists(clip));
        _inUse = false;
        await Run();
        Assert.False(File.Exists(clip));
    }

    [Fact]
    public async Task Loeschen_laesst_sich_ausschalten()
    {
        var clip = AddClip("a.mp4", ageDays: 8);
        _s.CloudDeleteLocal = false;
        await Run();
        Assert.True(File.Exists(clip));
    }

    [Fact]
    public async Task Clips_von_vor_dem_Einschalten_nur_auf_Wunsch()
    {
        var clip = AddClip("a.mp4", ageDays: 60);
        await Run();
        Assert.True(File.Exists(clip));
        Assert.Empty(Directory.GetFiles(_cloud));
        _s.CloudIncludeOld = true;
        await Run();
        Assert.False(File.Exists(clip));
    }

    [Fact]
    public async Task Geaenderter_Clip_wird_neu_hochgeladen_statt_geloescht_mit_altem_Stand()
    {
        var clip = AddClip("a.mp4", ageDays: 8);
        _drive = f => new UploadState(false, "1", Md5(f));
        await Run();
        File.WriteAllBytes(clip, new byte[] { 1, 2, 3 }); // z.B. im Editor „Original ersetzen“
        File.SetLastWriteTime(clip, DateTime.Now.AddMinutes(-1));
        _drive = Done;
        await Run();
        Assert.False(File.Exists(clip));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_cloud))));
    }

    [Fact]
    public async Task Umbenannter_Clip_heisst_bei_Google_auch_so()
    {
        var clip = AddClip("a.mp4", ageDays: 1);
        await Run();
        _lib.Rename(_lib.CreateInfo(clip), "Ace");
        await Run();
        Assert.Equal("Ace.mp4", Path.GetFileName(Assert.Single(Directory.GetFiles(_cloud))));
    }

    [Fact]
    public async Task Fremde_Datei_mit_gleichem_Namen_wird_nicht_ueberschrieben()
    {
        TestEnvironment.CreateFile(_cloud, "a.mp4", 99);
        AddClip("a.mp4", ageDays: 1);
        await Run();
        await Run();
        Assert.Equal(99, new FileInfo(Path.Combine(_cloud, "a.mp4")).Length);
        Assert.Equal(2, Directory.GetFiles(_cloud).Length);
    }

    [Fact]
    public async Task Hoechstens_ein_paar_offene_Uploads_gleichzeitig()
    {
        for (int i = 0; i < 6; i++) AddClip($"{i}.mp4", ageDays: 1);
        _drive = _ => new UploadState(false, "", "");
        var (status, _) = await Run();
        Assert.Equal(CloudSync.MaxPending, Directory.GetFiles(_cloud).Length);
        Assert.Equal(6, status.Waiting);
    }

    [Fact]
    public async Task Ohne_Google_Drive_passiert_nichts_und_die_Bibliothek_zeigt_die_Clips_trotzdem()
    {
        AddClip("a.mp4", ageDays: 8);
        await Run();
        var other = AddClip("b.mp4", ageDays: 8);
        var weg = Path.Combine(TestEnvironment.Root, "weg_" + Guid.NewGuid().ToString("N"), "Meine Ablage");
        Directory.CreateDirectory(Path.GetDirectoryName(weg)!);
        Directory.Move(_cloud, weg);
        _s.CloudFolder = Path.Combine(_cloud, "ClipTool"); // übergeordneter Ordner fehlt = Laufwerk weg
        var (status, _) = await Run();
        Assert.NotEqual("", status.Problem);
        Assert.True(File.Exists(other));
        Assert.Equal(10, Assert.Single(_lib.ScanOffloaded(_s.CloudFolder)).Size);

        // Laufwerk hat einen anderen Buchstaben bekommen
        _lib.RebaseCloud(_cloud, weg);
        Assert.True(File.Exists(Assert.Single(_lib.ScanOffloaded(weg)).Path));
    }

    [Fact]
    public async Task Bei_Google_geloeschter_Clip_verschwindet_aus_der_Bibliothek()
    {
        AddClip("a.mp4", ageDays: 8);
        await Run();
        File.Delete(Path.Combine(_cloud, "a.mp4"));
        Assert.Empty(_lib.ScanOffloaded(_cloud));
    }

    [Fact]
    public void Absturz_waehrend_dem_Loeschen_wird_nachgeholt()
    {
        var weg = AddClip("weg.mp4", ageDays: 8);
        var da = AddClip("da.mp4", ageDays: 8);
        foreach (var p in new[] { weg, da })
            _lib.UpdateMeta(p, m => { m.CloudPath = Path.Combine(_cloud, Path.GetFileName(p)); m.CloudSize = 10; m.CloudDeleting = true; });
        File.Delete(weg);
        Assert.True(_lib.FinishOffloads());
        Assert.False(_lib.FinishOffloads());
        Assert.True(_lib.GetMeta(Path.Combine(_cloud, "weg.mp4"))!.Offloaded);
        Assert.False(_lib.GetMeta(da)!.Offloaded);
    }

    private CloudSync Sync() => new(_lib, f => _drive(f));

    [Fact]
    public async Task Teilen_legt_nur_diesen_Clip_in_den_freigegebenen_Ordner()
    {
        var a = AddClip("a.mp4", ageDays: 1, game: "Valorant");
        AddClip("b.mp4", ageDays: 1);
        await Run();
        Assert.Equal("https://drive.google.com/file/d/1AbC/view", await Sync().ShareAsync(a, _cloud));
        Assert.Equal("a.mp4", Path.GetFileName(Assert.Single(Directory.GetFiles(CloudSync.ShareFolder(_cloud)))));
        Assert.True(File.Exists(Path.Combine(_cloud, "b.mp4")));

        // Umbenannt auf dem PC → bleibt geteilt
        var neu = _lib.Rename(_lib.CreateInfo(a), "Ace");
        await Run();
        Assert.Equal("Ace.mp4", Path.GetFileName(Assert.Single(Directory.GetFiles(CloudSync.ShareFolder(_cloud)))));

        await Sync().UnshareAsync(neu, _clips, _cloud);
        Assert.Empty(Directory.GetFiles(CloudSync.ShareFolder(_cloud)));
        Assert.True(File.Exists(Path.Combine(_cloud, "Ace.mp4")));
        Assert.False(_lib.GetMeta(neu)!.CloudShared);
    }

    [Fact]
    public async Task Ausgelagerter_Clip_laesst_sich_teilen_und_zuruecknehmen()
    {
        AddClip("a.mp4", ageDays: 8, game: "Valorant");
        await Run();
        var before = Assert.Single(_lib.ScanOffloaded(_cloud));
        File.WriteAllText(before.ThumbnailPath, "bild");
        await Sync().ShareAsync(before.Path, _cloud);
        var shared = Assert.Single(_lib.ScanOffloaded(_cloud));
        Assert.Equal(Path.Combine(CloudSync.ShareFolder(_cloud), "a.mp4"), shared.Path);
        Assert.Equal("Valorant", shared.Game);
        Assert.True(File.Exists(shared.ThumbnailPath));
        await Sync().UnshareAsync(shared.Path, _clips, _cloud);
        Assert.Equal(Path.Combine(_cloud, "Valorant", "a.mp4"), Assert.Single(_lib.ScanOffloaded(_cloud)).Path);
    }

    [Theory]
    [InlineData(false, "local-1")]
    [InlineData(false, "1AbC")]
    [InlineData(true, "local-1")]
    [InlineData(true, "a/b?c")]
    public async Task Teilen_erst_wenn_der_Upload_fertig_ist(bool committed, string id)
    {
        var a = AddClip("a.mp4", ageDays: 1);
        await Run();
        _drive = f => new UploadState(committed, id, Md5(f));
        await Assert.ThrowsAsync<IOException>(() => Sync().ShareAsync(a, _cloud));
        Assert.True(File.Exists(Path.Combine(_cloud, "a.mp4")));
    }

    [Fact]
    public void Ordner_duerfen_nicht_ineinander_liegen()
    {
        Assert.Null(CloudSync.CheckFolder(_cloud, _clips));
        Assert.NotNull(CloudSync.CheckFolder("", _clips));
        Assert.NotNull(CloudSync.CheckFolder(Path.Combine(_clips, "x"), _clips));
        Assert.NotNull(CloudSync.CheckFolder(_clips, Path.Combine(_clips, "x")));
        Assert.Null(CloudSync.CheckFolder(_clips + "2", _clips));
    }

    [Fact]
    public void Pruefsumme_wird_als_Hex_Base64_oder_roh_erkannt()
    {
        var raw = MD5.HashData(new byte[] { 1 });
        var hex = Convert.ToHexString(raw);
        Assert.Equal(hex, GoogleDrive.NormalizeMd5(raw));
        Assert.Equal(hex, GoogleDrive.NormalizeMd5(Encoding.UTF8.GetBytes(hex.ToLowerInvariant() + "\n")));
        Assert.Equal(hex, GoogleDrive.NormalizeMd5(Encoding.UTF8.GetBytes(Convert.ToBase64String(raw))));
        Assert.Equal("", GoogleDrive.NormalizeMd5(Encoding.UTF8.GetBytes("unbekannt")));
        Assert.Equal("", GoogleDrive.NormalizeMd5(null));
    }

    [Fact]
    public void Normale_Datei_gilt_nie_als_hochgeladen()
        => Assert.False(GoogleDrive.ReadState(TestEnvironment.CreateFile(_cloud, "x.mp4")).Confirms("AB"));
}
