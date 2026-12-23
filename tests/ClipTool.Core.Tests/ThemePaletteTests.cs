namespace ClipTool.Core.Tests;

public class ThemePaletteTests
{
    [Theory]
    [InlineData("#7C5CFF", "#7C5CFF")]
    [InlineData(" 7c5cff ", "#7C5CFF")]
    [InlineData("#0af", "#00AAFF")]
    public void ParsesHex(string input, string expected)
    {
        Assert.True(Rgb.TryParse(input, out var c));
        Assert.Equal(expected, c.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("rot")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("+12345")]
    public void RejectsInvalidHex(string? input) => Assert.False(Rgb.TryParse(input, out _));

    [Fact]
    public void NewProfileLooksLikeBefore()
    {
        var p = ThemePalette.Create(new UserProfile());
        Assert.False(p.IsLight);
        Assert.Equal("#0F1115", p.Bg.ToString());
        Assert.Equal("#161920", p.Panel.ToString());
        Assert.Equal("#1E222B", p.Card.ToString());
        Assert.Equal("#262B36", p.CardHover.ToString());
        Assert.Equal("#2C313D", p.Line.ToString());
        Assert.Equal("#9AA3B2", p.SubText.ToString());
        Assert.Equal("#7C5CFF", p.Accent.ToString());
        Assert.Equal(Rgb.White, p.OnAccent);
    }

    [Fact]
    public void EveryPresetKeepsItsBackground()
    {
        foreach (var t in ThemePalette.Presets)
            Assert.Equal(t.Background, ThemePalette.Create(new UserProfile { Theme = t.Id }).Bg.ToString());
    }

    /// <summary>Egal welche Farbe jemand wählt, die Schrift bleibt lesbar.</summary>
    [Fact]
    public void TextIsReadableOnAnyBackground()
    {
        for (int r = 0; r <= 255; r += 51)
        for (int g = 0; g <= 255; g += 51)
        for (int b = 0; b <= 255; b += 51)
        {
            var bg = new Rgb((byte)r, (byte)g, (byte)b);
            var p = ThemePalette.Create(bg, bg.ToString());
            foreach (var surface in new[] { p.Bg, p.Panel, p.Card, p.CardHover })
            {
                Assert.True(Rgb.Contrast(p.Text, surface) >= 7, $"Text auf {bg}");
                Assert.True(Rgb.Contrast(p.SubText, surface) >= 4.5, $"Nebentext auf {bg}");
            }
            Assert.True(Rgb.Contrast(p.Accent, p.Bg) >= 1.5, $"Akzent auf {bg}");
        }
    }

    [Fact]
    public void VeryBrightAccentGetsDarkText()
        => Assert.NotEqual(Rgb.White, ThemePalette.Create(new UserProfile { AccentColor = "#FFFF66" }).OnAccent);

    [Theory]
    [InlineData("gibtsnicht", "")]
    [InlineData("custom", "kaputt")]
    [InlineData(null, null)]
    public void BrokenSettingsFallBackToDark(string? theme, string? custom)
    {
        var p = ThemePalette.Create(new UserProfile { Theme = theme!, CustomBackground = custom!, AccentColor = "xyz" });
        Assert.Equal("#0F1115", p.Bg.ToString());
        Assert.Equal("#7C5CFF", p.Accent.ToString());
    }
}
