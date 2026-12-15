namespace ClipTool.Core.Tests;

public class TrackNamingTests
{
    [Theory]
    [InlineData("RobloxPlayerBeta.exe", "Roblox")]
    [InlineData("discord.exe", "Discord")]
    [InlineData("MyGame-Win64-Shipping.exe", "MyGame")]
    [InlineData("coolgame_dx12.exe", "Coolgame")]
    [InlineData("  Spiel.exe ", "Spiel")]
    public void PrettyExe(string exe, string expected) => Assert.Equal(expected, TrackNaming.PrettyExe(exe));

    [Theory]
    [InlineData("Discord#3A Chat:Chrome_WidgetWin_1:Discord.exe", "Discord.exe")]
    [InlineData("Titel:Klasse:", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ExeFromWindow(string? window, string? expected) => Assert.Equal(expected, TrackNaming.ExeFromWindow(window));

    [Fact]
    public void Build_macht_Namen_fuer_alle_Spuren()
    {
        bool[] On(params int[] tracks) => Enumerable.Range(1, 6).Select(t => tracks.Contains(t)).ToArray();
        var sources = new List<ObsAudioSource>
        {
            new("Desktop Audio", "wasapi_output_capture", null, On(1, 2)),
            new("Mic/Aux", "wasapi_input_capture", null, On(1, 3)),
            new("Application Audio Capture (BETA)", "wasapi_process_output_capture", "Discord:Chrome:Discord.exe", On(1, 4)),
            new("Mein Spiel", "game_capture", "x:y:cs2.exe", On(4)),
        };

        var names = TrackNaming.Build(sources);

        Assert.Equal(new[] { "Desktop + 2 weitere", "Desktop", "Mikrofon", "Discord + Mein Spiel", "Spur 5", "Spur 6" }, names);
    }

    [Fact]
    public void Build_erkennt_Gesamtmix()
    {
        bool[] all = { true, false };
        var sources = new List<ObsAudioSource>
        {
            new("A", "x", null, all), new("B", "x", null, all), new("C", "x", null, all),
        };
        Assert.Equal(new[] { "Mix (alles)", "Spur 2" }, TrackNaming.Build(sources, 2));
    }

    private static bool[] On(params int[] tracks) => Enumerable.Range(1, 6).Select(t => tracks.Contains(t)).ToArray();

    [Fact]
    public void Spur1_ist_Mix_wenn_alles_drauf_liegt()
    {
        var sources = new List<ObsAudioSource>
        {
            new("Desktop Audio", "wasapi_output_capture", null, On(1, 2)),
            new("Mic/Aux", "wasapi_input_capture", null, On(1, 3)),
        };
        Assert.True(TrackNaming.IsFirstTrackMix(sources));
    }

    [Fact]
    public void Spur1_ist_kein_Mix_wenn_eine_Quelle_fehlt()
    {
        var sources = new List<ObsAudioSource>
        {
            new("Desktop Audio", "wasapi_output_capture", null, On(1, 2)),
            new("Mic/Aux", "wasapi_input_capture", null, On(1, 3)),
            new("Discord", "wasapi_process_output_capture", null, On(4)),
        };
        Assert.False(TrackNaming.IsFirstTrackMix(sources));
    }

    [Fact]
    public void Spur1_ist_kein_Mix_bei_nur_einer_Quelle()
    {
        var sources = new List<ObsAudioSource>
        {
            new("Spiel", "game_capture", null, On(1)),
            new("Mic/Aux", "wasapi_input_capture", null, On(2)),
        };
        Assert.False(TrackNaming.IsFirstTrackMix(sources));
    }
}
