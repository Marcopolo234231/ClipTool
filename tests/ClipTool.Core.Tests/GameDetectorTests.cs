namespace ClipTool.Core.Tests;

public class GameDetectorTests
{
    public GameDetectorTests() => TestEnvironment.ResetData();

    [Theory]
    [InlineData("WhatsApp.Root.exe")]
    [InlineData("whatsapp.root.exe")]
    [InlineData("WhatsApp.exe")]
    [InlineData("Telegram.exe")]
    [InlineData("chrome.exe")]
    [InlineData("Discord.exe")]
    public void Chat_und_Browser_sind_keine_Spiele(string exe)
        => Assert.True(GameDetector.IsKnownNonGame(exe));

    [Fact]
    public void Spiele_stehen_nicht_auf_der_Liste()
    {
        Assert.False(GameDetector.IsKnownNonGame("ProjectZomboid64.exe"));
        Assert.False(GameDetector.IsKnownNonGame(""));
        Assert.False(GameDetector.IsKnownNonGame(null));
    }

    [Fact]
    public void Nie_Liste_aus_den_Einstellungen_zaehlt()
    {
        var s = new AppSettings();
        s.NeverGames.Add("Irgendwas.exe");
        Assert.True(GameDetector.IsExcluded("irgendwas.exe", s));
        Assert.False(GameDetector.IsExcluded("Spiel.exe", s));
    }

    [Theory]
    [InlineData(0x16CF0000u, true)]  // normales maximiertes Fenster (Titelleiste + Rahmen)
    [InlineData(0x16040000u, true)]  // eigener Titel, aber veränderbarer Rahmen (z.B. WhatsApp)
    [InlineData(0x96000000u, false)] // randloses Vollbild-Spiel (WS_POPUP)
    public void Maximiertes_Fenster_mit_Rahmen_ist_kein_Vollbild(uint style, bool normal)
        => Assert.Equal(normal, GameDetector.LooksLikeNormalMaximizedWindow(style));
}
