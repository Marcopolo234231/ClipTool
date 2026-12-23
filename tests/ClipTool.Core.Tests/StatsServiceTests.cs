using System.Text.Json;

namespace ClipTool.Core.Tests;

public class StatsServiceTests
{
    public StatsServiceTests() => TestEnvironment.ResetData();

    private static readonly DateTime Today = DateTime.Today;

    /// <summary>stats.json direkt schreiben, damit man auch vergangene Tage testen kann.</summary>
    private static void WriteStats(Dictionary<string, DayStats> days)
        => File.WriteAllText(AppPaths.StatsFile, JsonSerializer.Serialize(days, JsonStore.Options));

    [Fact]
    public void Tick_zaehlt_App_Puffer_und_Spielzeit()
    {
        var stats = new StatsService();
        stats.Tick(2, "Roblox", bufferActive: true, exe: "RobloxPlayerBeta.exe");
        stats.Tick(2, "roblox", bufferActive: false); // Gross/klein egal
        stats.Tick(2, null, bufferActive: true);

        var r = stats.GetRecap(Today, Today);
        Assert.Equal(6, r.AppSeconds);
        Assert.Equal(4, r.BufferSeconds);
        Assert.Equal(1, r.ActiveDays);
        var g = Assert.Single(r.Games);
        Assert.Equal("Roblox", g.Name);
        Assert.Equal(4, g.PlaySeconds);
        Assert.Equal(2, g.ClipReadySeconds);
        Assert.Equal("RobloxPlayerBeta.exe", g.Exe);
    }

    [Fact]
    public void AddClip_ohne_Spiel_zaehlt_als_Unbekannt()
    {
        var stats = new StatsService();
        stats.AddClip(null);
        stats.AddClip("");
        stats.AddClip("CS2");

        var r = stats.GetRecap(Today, Today);
        Assert.Equal(3, r.Clips);
        Assert.Equal(2, r.Games.Single(g => g.Name == "Unbekannt").Clips);
        // Nur Clips, aber keine App-Zeit → zählt nicht als aktiver Tag
        Assert.Equal(0, r.ActiveDays);
    }

    [Fact]
    public void Recap_sortiert_nach_Spielzeit_und_findet_meistgeclipptes_Spiel()
    {
        var stats = new StatsService();
        stats.Tick(100, "Minecraft", true);
        stats.Tick(50, "Valorant", true);
        stats.AddClip("Valorant");
        stats.AddClip("Valorant");
        stats.AddClip("Minecraft");

        var r = stats.GetRecap(Today, Today);
        Assert.Equal(new[] { "Minecraft", "Valorant" }, r.Games.Select(g => g.Name));
        Assert.Equal("Minecraft", r.TopGame!.Name);
        Assert.Equal("Valorant", r.MostClipped!.Name);
    }

    [Fact]
    public void Spielzeit_ist_nicht_die_Zeit_mit_ClipTool_offen()
    {
        var stats = new StatsService();
        stats.Tick(4 * 3600, null, true);
        stats.Tick(1800, "Roblox", true, "RobloxPlayerBeta.exe");
        stats.Tick(1800, "Minecraft", false, "javaw.exe");

        var r = stats.GetRecap(Today, Today);
        Assert.Equal(5 * 3600, r.AppSeconds);
        Assert.Equal(3600, r.PlaySeconds);
        Assert.Equal(1800, r.ClipReadySeconds);
        Assert.Equal(1, r.PlayedDays);
    }

    [Fact]
    public void Alte_Remotedesktop_Zeit_verschwindet_auch_an_Tagen_ohne_Programmname()
    {
        const string rdp = "Remotedesktopverbindung";
        WriteStats(new()
        {
            ["2025-01-01"] = new DayStats { AppSeconds = 9, Games = { [rdp] = new GameDayStats { PlaySeconds = 9, Exe = "mstsc.exe" } } },
            ["2025-01-02"] = new DayStats { AppSeconds = 9, Games = { [rdp] = new GameDayStats { Clips = 1 } } },
        });
        var s = new AppSettings();
        var r = new StatsService().GetRecap(new DateTime(2025, 1, 1), new DateTime(2025, 1, 2), e => GameDetector.IsExcluded(e, s));
        Assert.Empty(r.Games);
        Assert.Equal(0, r.PlaySeconds);
        Assert.Equal(0, r.PlayedDays);
        Assert.Equal(2, r.ActiveDays);
        Assert.Equal(1, r.Clips);
    }

    [Fact]
    public void Recap_ohne_Daten_ist_leer()
    {
        var r = new StatsService().GetRecap(Today.AddDays(-7), Today);
        Assert.Empty(r.Games);
        Assert.Null(r.TopGame);
        Assert.Null(r.MostClipped);
        Assert.Equal(0, r.ActiveDays);
    }

    [Fact]
    public void Recap_nimmt_nur_Tage_im_Zeitraum_inklusive_Grenzen()
    {
        DayStats Day(double app, int clips) => new()
        {
            AppSeconds = app,
            Games = { ["Fortnite"] = new GameDayStats { PlaySeconds = app, Clips = clips } },
        };
        WriteStats(new()
        {
            ["2025-01-01"] = Day(10, 1),
            ["2025-01-05"] = Day(20, 2),
            ["2025-01-10"] = Day(40, 4),
            ["2025-01-11"] = Day(80, 8),
        });

        var stats = new StatsService();
        var r = stats.GetRecap(new DateTime(2025, 1, 1, 15, 0, 0), new DateTime(2025, 1, 10));
        Assert.Equal(70, r.AppSeconds);
        Assert.Equal(7, r.Clips);
        Assert.Equal(3, r.ActiveDays);
        Assert.Equal(new DateTime(2025, 1, 1), stats.FirstDay());
    }

    [Fact]
    public void Geladene_Spielnamen_sind_nicht_gross_klein_empfindlich()
    {
        WriteStats(new() { [Today.ToString("yyyy-MM-dd")] = new DayStats { Games = { ["Roblox"] = new GameDayStats { Clips = 1 } } } });
        var stats = new StatsService();
        stats.AddClip("ROBLOX");
        Assert.Equal(2, Assert.Single(stats.GetRecap(Today, Today).Games).Clips);
    }

    [Fact]
    public void RemoveGame_loescht_Spiel_an_allen_Tagen()
    {
        WriteStats(new()
        {
            ["2025-01-01"] = new DayStats { AppSeconds = 1, Games = { ["Falsch"] = new GameDayStats { PlaySeconds = 5 } } },
            ["2025-01-02"] = new DayStats { AppSeconds = 1, Games = { ["Falsch"] = new GameDayStats { PlaySeconds = 5 }, ["Richtig"] = new GameDayStats() } },
        });
        var stats = new StatsService();
        stats.RemoveGame("falsch");

        var r = new StatsService().GetRecap(new DateTime(2025, 1, 1), new DateTime(2025, 1, 2));
        Assert.Equal(new[] { "Richtig" }, r.Games.Select(g => g.Name));
    }

    [Fact]
    public void Save_schreibt_und_neuer_Service_liest_es()
    {
        var stats = new StatsService();
        stats.Tick(30, "Terraria", true);
        stats.Save();
        Assert.Equal(30, new StatsService().GetRecap(Today, Today).AppSeconds);
    }

    [Fact]
    public void FirstDay_ohne_Daten_ist_heute()
        => Assert.Equal(DateTime.Today, new StatsService().FirstDay());

    [Theory]
    [InlineData(0, "0 s")]
    [InlineData(45, "45 s")]
    [InlineData(59.9, "59 s")]
    [InlineData(60, "1 min")]
    [InlineData(3599, "59 min")]
    [InlineData(3600, "1 h 00 min")]
    [InlineData(3 * 3600 + 5 * 60, "3 h 05 min")]
    [InlineData(30 * 3600, "30 h 00 min")]
    public void FormatDuration(double seconds, string expected)
        => Assert.Equal(expected, StatsService.FormatDuration(seconds));

    [Fact]
    public void Ausgeblendete_Programme_fehlen_im_Recap_aber_Clips_zaehlen()
    {
        var stats = new StatsService();
        stats.Tick(60, "WhatsApp.Root", bufferActive: true, exe: "WhatsApp.Root.exe");
        stats.Tick(60, "Zomboid", bufferActive: true, exe: "ProjectZomboid64.exe");
        stats.AddClip("WhatsApp.Root");

        var r = stats.GetRecap(Today, Today, exe => GameDetector.IsKnownNonGame(exe));
        Assert.Equal("Zomboid", Assert.Single(r.Games).Name);
        Assert.Equal(1, r.Clips);
    }

    [Fact]
    public void Clips_ohne_Spiel_sind_nicht_am_meisten_geclippt()
    {
        var stats = new StatsService();
        stats.Tick(60, "Zomboid", bufferActive: true, exe: "ProjectZomboid64.exe");
        stats.AddClip(null);
        stats.AddClip(null);
        stats.AddClip("Zomboid");

        var r = stats.GetRecap(Today, Today);
        Assert.Equal("Zomboid", r.MostClipped?.Name);
    }
}
