namespace ClipTool.Core.Tests;

public class AppBrandingTests
{
    [Theory]
    [InlineData("", "ClipTool")]
    [InlineData("   ", "ClipTool")]
    [InlineData(null, "ClipTool")]
    [InlineData("Mein Tool", "Mein Tool")]
    [InlineData("  Mein   Tool \n", "Mein Tool")]
    [InlineData("123456789012345678901234567890XYZ", "123456789012345678901234567890")]
    public void DisplayAppName(string? name, string expected)
        => Assert.Equal(expected, new UserProfile { AppName = name! }.DisplayAppName);

    [Fact]
    public void NoIconByDefault()
    {
        var p = new UserProfile();
        Assert.Null(p.AppIconPath);
        p.AppIconFile = "appicon_1.png";
        Assert.EndsWith("appicon_1.png", p.AppIconPath);
    }
}
