namespace ClipTool.Core.Tests;

public class ObsLauncherTests
{
    [Theory]
    [InlineData("OBS 31.0.0 - Profil: Unbenannt - Szenen: Unbenannt", "Qt683QWindowIcon", true)]
    [InlineData("OBS Studio 30.2.3 - Profile: A - Scenes: B", "Qt662QWindowIcon", true)]
    [InlineData("", "Qt683QWindowIcon", false)]
    [InlineData("Einstellungen", "Qt683QWindowIcon", false)]
    [InlineData("QTrayIconMessageWindow", "Qt683TrayIconMessageWindowClass", false)]
    [InlineData("OBS 31.0.0 - Notizen", "Notepad", false)]
    public void Erkennt_nur_das_Hauptfenster(string title, string windowClass, bool expected) =>
        Assert.Equal(expected, ObsLauncher.IsMainWindow(title, windowClass));

    [Fact]
    public void Mitschliessen_ist_standardmaessig_an() => Assert.True(new AppSettings().CloseObsOnExit);
}
