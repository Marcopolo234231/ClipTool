using System.Text.Json;

namespace ClipTool.Core.Tests;

public class MutedTracksTests
{
    [Fact]
    public void Mehrere_Spuren_nach_Nummer_egal_wie_sie_heissen()
    {
        var s = new AppSettings();
        s.SetNumberMuted(4, "Spotify", true);
        s.SetNumberMuted(1, "Discord", true);
        s.SetNumberMuted(1, "Discord", true);

        Assert.Equal(new[] { 2, 5 }, s.MutedTrackNumbers);
        Assert.True(s.IsAlwaysMuted(4, "Brave"));
        Assert.True(s.IsAlwaysMuted(1, "Discord"));
        Assert.False(s.IsAlwaysMuted(0, "Spotify"));
    }

    [Fact]
    public void Nach_Name_gilt_auf_jeder_Spur()
    {
        var s = new AppSettings();
        s.SetNameMuted(4, "Spotify", true);

        Assert.Empty(s.MutedTrackNumbers);
        Assert.True(s.IsAlwaysMuted(2, "spotify"));
        Assert.False(s.IsAlwaysMuted(4, "Brave"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ausschalten_hebt_Nummer_und_Name_auf(bool imEditor)
    {
        var s = new AppSettings { MutedTracks = { "SPOTIFY", "Brave" }, MutedTrackNumbers = { 3, 5 } };
        if (imEditor) s.SetNameMuted(4, "Spotify", false);
        else s.SetNumberMuted(4, "Spotify", false);

        Assert.False(s.IsAlwaysMuted(4, "Spotify"));
        Assert.Equal(new[] { 3 }, s.MutedTrackNumbers);
        Assert.Equal(new[] { "Brave" }, s.MutedTracks);
    }

    [Fact]
    public void Alte_Einstellungen_ohne_Nummern_bleiben_gueltig()
    {
        var s = JsonSerializer.Deserialize<AppSettings>("""{"MutedTracks":["Spotify"]}""")!;
        Assert.Empty(s.MutedTrackNumbers);
        Assert.True(s.IsAlwaysMuted(3, "Spotify"));
    }

    [Fact]
    public void Nummern_gehoeren_zum_PC_und_werden_nicht_abgeglichen()
        => Assert.DoesNotContain(nameof(AppSettings.MutedTrackNumbers), SyncedSettings.Keys);
}
