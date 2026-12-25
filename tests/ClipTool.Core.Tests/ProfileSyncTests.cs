using System.Text.Json;

namespace ClipTool.Core.Tests;

/// <summary>Mehrere nachgestellte PCs mit je eigenem Datenordner teilen sich einen „Drive“-Ordner.</summary>
public class ProfileSyncTests
{
    private readonly string _folder = Path.Combine(TestEnvironment.NewFolder(), "ClipTool-Profil");
    private DateTime _now = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

    private sealed class Pc
    {
        private readonly ProfileSyncTests _t;
        private readonly string _name;
        public string Dir { get; } = TestEnvironment.NewFolder();
        public AppSettings Settings { get; set; } = new();
        public StatsService Stats { get; private set; } = null!;
        public ProfileSync Sync { get; private set; } = null!;
        public List<string> Applied { get; } = new();

        public Pc(ProfileSyncTests t, string name)
        {
            _t = t;
            _name = name;
            Settings.Profile.Name = name;
            Restart();
        }

        public void Restart()
        {
            Stats = new StatsService(Path.Combine(Dir, "stats.json"));
            Sync = new ProfileSync(Stats, Dir, _name, () => _t._now);
        }

        /// <summary>Ein Durchgang, danach ist eine Minute vergangen.</summary>
        public async Task<string?> Run(bool online = true, bool closing = false)
        {
            Applied.Clear();
            var r = await Sync.RunAsync(online ? _t._folder : null, SyncedSettings.Read(Settings), closing ? null : changes =>
            {
                foreach (var (k, v) in changes)
                {
                    Assert.True(SyncedSettings.TrySet(Settings, k, v));
                    Applied.Add(k);
                }
                return Task.CompletedTask;
            });
            _t._now = _t._now.AddMinutes(1);
            return r;
        }

        public RecapResult Recap() => Stats.GetRecap(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1));
        public double Played(string game) => Recap().Games.SingleOrDefault(g => g.Name == game)?.PlaySeconds ?? 0;
    }

    private void Later() => _now += ProfileSync.StatsInterval;

    [Fact]
    public async Task Neuer_PC_uebernimmt_das_vorhandene_Profil_und_ueberschreibt_es_nicht()
    {
        var a = new Pc(this, "A");
        a.Settings.Profile.Name = "Marc";
        a.Settings.ClipHotkey = "F8";
        a.Settings.GameNames["javaw.exe"] = "Minecraft";
        await a.Run();
        var b = new Pc(this, "B");
        await b.Run();
        await a.Run();

        Assert.Equal("Marc", b.Settings.Profile.Name);
        Assert.Equal("F8", b.Settings.ClipHotkey);
        Assert.Equal("Minecraft", b.Settings.GameNames["JAVAW.EXE"]);
        Assert.Equal("Marc", a.Settings.Profile.Name);
        Assert.Empty(a.Applied);
        await b.Run();
        Assert.Empty(b.Applied); // pendelt nicht hin und her
    }

    [Fact]
    public async Task Drive_zeigt_das_alte_Profil_erst_spaeter_dann_gilt_es_trotzdem()
    {
        var a = new Pc(this, "A");
        a.Settings.Profile.Name = "Marc";
        await a.Run();
        var file = Directory.GetFiles(_folder, "pc-*.json").Single();
        var hidden = Path.Combine(a.Dir, "versteckt");
        File.Move(file, hidden);
        var b = new Pc(this, "B");
        await b.Run();
        File.Move(hidden, file);
        await a.Run();
        await b.Run();

        Assert.Equal("Marc", a.Settings.Profile.Name);
        Assert.Equal("Marc", b.Settings.Profile.Name);
    }

    [Fact]
    public async Task Letzte_Aenderung_gewinnt_pro_Einstellung()
    {
        var a = new Pc(this, "A");
        var b = new Pc(this, "B");
        await a.Run();
        await b.Run();
        a.Settings.Profile.AccentColor = "#111111";
        a.Settings.ClipHotkey = "F8";
        await a.Run();
        b.Settings.Profile.AccentColor = "#222222";
        await b.Run();
        await a.Run();

        foreach (var pc in new[] { a, b })
        {
            Assert.Equal("#222222", pc.Settings.Profile.AccentColor);
            Assert.Equal("F8", pc.Settings.ClipHotkey);
        }
    }

    [Fact]
    public async Task Offline_geaenderte_Einstellung_behaelt_ihre_Zeit()
    {
        var a = new Pc(this, "A");
        var b = new Pc(this, "B");
        await a.Run();
        await b.Run();
        b.Settings.ClipHotkey = "F7"; // früher
        Assert.Contains("nicht erreichbar", await b.Run(online: false));
        a.Settings.ClipHotkey = "F8"; // später
        await a.Run();
        await b.Run();
        await a.Run();

        Assert.Equal("F8", a.Settings.ClipHotkey);
        Assert.Equal("F8", b.Settings.ClipHotkey);
    }

    [Fact]
    public async Task Eigene_Aenderung_zaehlt_auch_wenn_die_Uhr_nachgeht()
    {
        var a = new Pc(this, "A");
        var b = new Pc(this, "B");
        await a.Run();
        await b.Run();
        _now = _now.AddYears(1);
        a.Settings.ClipHotkey = "F8";
        await a.Run();
        _now = _now.AddYears(-1);
        await b.Run();
        b.Settings.ClipHotkey = "F9";
        await b.Run();
        await a.Run();
        Assert.Equal("F9", a.Settings.ClipHotkey);
    }

    [Fact]
    public async Task Passwort_Ordner_und_OBS_kommen_nie_in_den_Drive_Ordner()
    {
        var a = new Pc(this, "A");
        a.Settings.WebSocketPassword = "geheim123";
        a.Settings.ClipFolder = @"D:\MeineClips";
        a.Settings.ObsPath = @"D:\obsordner\obs64.exe";
        await a.Run();
        var text = File.ReadAllText(Directory.GetFiles(_folder).Single());
        Assert.DoesNotContain("geheim123", text);
        Assert.DoesNotContain("MeineClips", text);
        Assert.DoesNotContain("obsordner", text);

        var b = new Pc(this, "B");
        b.Settings.WebSocketPassword = "anderes";
        b.Settings.ClipFolder = "E:\\";
        await b.Run();
        Assert.Equal("anderes", b.Settings.WebSocketPassword);
        Assert.Equal("E:\\", b.Settings.ClipFolder);
    }

    [Fact]
    public async Task Spielzeit_von_zwei_gleichzeitigen_PCs_wird_zusammengezaehlt_und_nie_doppelt()
    {
        var a = new Pc(this, "A");
        var b = new Pc(this, "B");
        a.Stats.Tick(100, "CS2", true);
        a.Stats.AddClip("CS2");
        b.Stats.Tick(50, "CS2", false);
        b.Stats.Tick(30, "Roblox", false);
        for (int i = 0; i < 4; i++)
        {
            await a.Run();
            await b.Run();
            Later();
        }
        foreach (var pc in new[] { a, b })
        {
            Assert.Equal(150, pc.Played("CS2"));
            Assert.Equal(30, pc.Played("Roblox"));
            Assert.Equal(1, pc.Recap().Clips);
            Assert.Equal(1, pc.Recap().ActiveDays);
        }
        // Nach einem Neustart ohne Internet immer noch
        a.Restart();
        Assert.Equal(150, a.Played("CS2"));
    }

    [Fact]
    public async Task Spielzeit_wird_nur_alle_paar_Minuten_hochgeladen_beim_Beenden_aber_sofort()
    {
        var a = new Pc(this, "A");
        await a.Run();
        var file = Directory.GetFiles(_folder).Single();
        var first = File.ReadAllText(file);
        a.Stats.Tick(10, "CS2", false);
        await a.Run();
        Assert.Equal(first, File.ReadAllText(file));
        await a.Run(closing: true);
        Assert.NotEqual(first, File.ReadAllText(file));
    }

    [Fact]
    public async Task Verlorene_Statistik_kommt_zurueck_und_loescht_die_Sicherung_nicht()
    {
        var a = new Pc(this, "A");
        a.Stats.Tick(100, "CS2", true);
        a.Stats.Save();
        await a.Run();
        File.Delete(Path.Combine(a.Dir, "stats.json"));
        a.Restart();
        Assert.Equal(0, a.Played("CS2"));
        Later();
        await a.Run();
        Assert.Equal(100, a.Played("CS2"));
    }

    [Fact]
    public async Task Neu_aufgesetzter_PC_hat_alles_wieder()
    {
        var old = new Pc(this, "ALT");
        old.Settings.Profile.Name = "Marc";
        old.Stats.Tick(100, "CS2", true);
        await old.Run();
        var fresh = new Pc(this, "NEU");
        fresh.Stats.Tick(5, "CS2", true);
        await fresh.Run();
        Assert.Equal("Marc", fresh.Settings.Profile.Name);
        Assert.Equal(105, fresh.Played("CS2"));
    }

    [Fact]
    public async Task Geloeschtes_Spiel_verschwindet_auf_allen_PCs_und_kommt_nicht_zurueck()
    {
        _now = DateTime.UtcNow; // das Löschen gilt bis heute
        var a = new Pc(this, "A");
        var b = new Pc(this, "B");
        a.Stats.Tick(10, "WhatsApp", false);
        b.Stats.Tick(20, "whatsapp", false);
        b.Stats.Tick(20, "CS2", false);
        await a.Run();
        await b.Run();
        await a.Run();
        Assert.Equal(30, a.Played("WhatsApp"));

        a.Sync.RemoveGame("WhatsApp");
        Assert.DoesNotContain(a.Recap().Games, g => g.Name.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase));
        for (int i = 0; i < 3; i++)
        {
            await a.Run();
            await b.Run();
        }
        foreach (var pc in new[] { a, b }) Assert.Equal("CS2", Assert.Single(pc.Recap().Games).Name);
        // Danach wieder gespielt → zählt wieder, auf beiden
        b.Stats.Tick(7, "WhatsApp", false);
        Later();
        await b.Run();
        await a.Run();
        Assert.Equal(7, a.Played("WhatsApp"));
        Assert.Equal(7, b.Played("WhatsApp"));
    }

    [Fact]
    public async Task Bild_kommt_mit_und_wird_erst_uebernommen_wenn_es_da_ist()
    {
        var a = new Pc(this, "A");
        var b = new Pc(this, "B");
        await a.Run();
        await b.Run();
        File.WriteAllText(Path.Combine(a.Dir, "avatar_1.png"), "bild");
        a.Settings.Profile.AvatarFile = "avatar_1.png";
        await a.Run();
        var cloud = Path.Combine(_folder, "Bilder", "avatar_1.png");
        File.Move(cloud, cloud + ".weg");
        await b.Run();
        Assert.Equal("", b.Settings.Profile.AvatarFile);
        File.Move(cloud + ".weg", cloud);
        await b.Run();
        Assert.Equal("avatar_1.png", b.Settings.Profile.AvatarFile);
        Assert.Equal("bild", File.ReadAllText(Path.Combine(b.Dir, "avatar_1.png")));

        b.Settings.Profile.AvatarFile = "";
        await b.Run();
        await a.Run();
        Assert.Equal("", a.Settings.Profile.AvatarFile);
    }

    [Fact]
    public async Task Kaputte_und_boesartige_Dateien_aendern_nichts()
    {
        var a = new Pc(this, "A");
        await a.Run();
        File.WriteAllText(Path.Combine(_folder, "pc-kaputt.json"), "{ halb");
        File.WriteAllText(Path.Combine(_folder, "pc-x.json"), JsonSerializer.Serialize(new DeviceFile
        {
            DeviceId = "x", DeviceName = "X", JoinedAt = _now, SavedAt = _now,
            Values = new()
            {
                ["Profile.AvatarFile"] = new("\"..\\\\..\\\\x.png\"", _now),
                ["WebSocketPassword"] = new("\"x\"", _now),
                ["GifFps"] = new("\"keine Zahl\"", _now),
                ["ClipHotkey"] = new("null", _now),
                ["GifHeight"] = new("720", _now),
            },
        }));
        await a.Run();
        Assert.Equal(new[] { "GifHeight" }, a.Applied);
        Assert.Equal(720, a.Settings.GifHeight);
    }

    [Fact]
    public async Task Ausschalten_zeigt_nur_diesen_PC_und_wieder_einschalten_uebernimmt_das_Profil()
    {
        var a = new Pc(this, "A");
        var b = new Pc(this, "B");
        a.Stats.Tick(10, "CS2", false);
        b.Stats.Tick(20, "CS2", false);
        await a.Run();
        await b.Run();
        b.Sync.Leave();
        Assert.Equal(20, b.Played("CS2"));

        a.Settings.ClipHotkey = "F8";
        await a.Run();
        b.Settings = new AppSettings(); // Einstellungen verloren
        await b.Run();
        await a.Run();
        Assert.Equal("F8", b.Settings.ClipHotkey);
        Assert.Equal("F8", a.Settings.ClipHotkey);
        Assert.Equal(30, b.Played("CS2"));
    }

    [Fact]
    public async Task Auf_Wunsch_gelten_beim_Einschalten_die_Einstellungen_von_diesem_PC()
    {
        var a = new Pc(this, "A");
        a.Settings.ClipHotkey = "F7";
        await a.Run();
        var b = new Pc(this, "B");
        b.Settings.ClipHotkey = "F8";
        Assert.Equal(("A", "A"), b.Sync.FindExisting(_folder) is { } e ? (e.DeviceName, e.ProfileName) : default);
        b.Sync.KeepMineOnJoin();
        await b.Run();
        await a.Run();
        Assert.Equal("F8", a.Settings.ClipHotkey);
        Assert.Equal("F8", b.Settings.ClipHotkey);
    }

    [Fact]
    public void Leerer_Ordner_hat_kein_vorhandenes_Profil() => Assert.Null(new Pc(this, "A").Sync.FindExisting(_folder));

    [Fact]
    public void FindMyDrive_nimmt_die_Ablage_vom_Clip_Ordner()
    {
        var drive = Path.Combine(TestEnvironment.NewFolder(), "Meine Ablage");
        Directory.CreateDirectory(Path.Combine(drive, "Clips"));
        Assert.Equal(drive, GoogleDrive.FindMyDrive(Path.Combine(drive, "Clips")));
    }
}
