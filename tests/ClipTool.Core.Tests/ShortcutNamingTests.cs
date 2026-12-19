namespace ClipTool.Core.Tests;

public class ShortcutNamingTests
{
    [Theory]
    [InlineData("Mein Tool", "Mein Tool")]
    [InlineData("Clips: Best/Of?", "Clips BestOf")]
    [InlineData("  a  <b>  ", "a b")]
    [InlineData("Tool...", "Tool")]
    [InlineData("***", "ClipTool")]
    [InlineData("", "ClipTool")]
    [InlineData(null, "ClipTool")]
    [InlineData("con", "con App")]
    public void FileName(string? input, string expected)
        => Assert.Equal(expected, ShortcutNaming.FileName(input));

    [Fact]
    public void BuildIco_WritesHeaderAndEntries()
    {
        var small = new byte[] { 1, 2, 3 };
        var big = new byte[] { 4, 5, 6, 7, 8 };
        var ico = ShortcutNaming.BuildIco(new[] { (16, small), (256, big) });

        Assert.Equal(6 + 16 * 2 + 3 + 5, ico.Length);
        Assert.Equal(1, BitConverter.ToUInt16(ico, 2)); // Typ Icon
        Assert.Equal(2, BitConverter.ToUInt16(ico, 4)); // 2 Bilder

        // Eintrag 1: 16x16, 3 Bytes ab Offset 38
        Assert.Equal(16, ico[6]);
        Assert.Equal(32, BitConverter.ToUInt16(ico, 6 + 6));
        Assert.Equal(3, BitConverter.ToInt32(ico, 6 + 8));
        Assert.Equal(38, BitConverter.ToInt32(ico, 6 + 12));
        // Eintrag 2: 256 wird als 0 geschrieben
        Assert.Equal(0, ico[22]);
        Assert.Equal(41, BitConverter.ToInt32(ico, 22 + 12));
        Assert.Equal(big, ico[41..]);
    }

    [Fact]
    public void BuildIco_NeedsImages()
        => Assert.Throws<ArgumentException>(() => ShortcutNaming.BuildIco(Array.Empty<(int, byte[])>()));
}
