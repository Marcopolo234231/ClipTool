using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace ClipTool.Core.Tests;

public class DiscordPresenceTests
{
    private static readonly DateTime Start = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Recording_WinsOverEverything_AndCountsFromRecordStart()
    {
        var rec = Start.AddMinutes(5);
        var a = DiscordPresence.Build(new PresenceState
        {
            Recording = true, RecordStartedAt = rec, InEditor = true, ReplayActive = true,
            Game = "Valorant", AppStartedAt = Start,
        });
        Assert.Equal("Nimmt auf", a.Details);
        Assert.Equal("Valorant", a.State);
        Assert.Equal(new DateTimeOffset(rec).ToUnixTimeSeconds(), a.StartUnix);
    }

    [Fact]
    public void Editor_BeforeReplay()
    {
        var a = DiscordPresence.Build(new PresenceState { InEditor = true, ReplayActive = true, Game = "Valorant", AppStartedAt = Start });
        Assert.Equal("Schneidet Clips im Editor", a.Details);
        Assert.Null(a.State);
    }

    [Fact]
    public void Replay_WithGame()
    {
        var a = DiscordPresence.Build(new PresenceState { ReplayActive = true, Game = "Valorant", AppStartedAt = Start });
        Assert.Equal("Spielt Valorant", a.Details);
        Assert.Equal("Replay-Puffer aktiv", a.State);
    }

    [Fact]
    public void Replay_GameHidden()
    {
        var a = DiscordPresence.Build(new PresenceState { ReplayActive = true, Game = "Valorant", ShowGame = false, AppStartedAt = Start });
        Assert.Equal("Replay-Puffer aktiv", a.Details);
        Assert.DoesNotContain("Valorant", a.State ?? "");
    }

    [Fact]
    public void IdleText_WhenNoGame()
    {
        var a = DiscordPresence.Build(new PresenceState { ReplayActive = true, IdleText = " Chillt  ", AppStartedAt = Start });
        Assert.Equal("Chillt", a.Details);
        Assert.Equal("Replay-Puffer aktiv", a.State);
        Assert.Null(DiscordPresence.Build(new PresenceState { IdleText = "Chillt", AppStartedAt = Start }).State);
    }

    [Fact]
    public void IdleText_NotWhenGameOpen_EvenIfGameHidden()
    {
        Assert.Equal("Spielt Valorant", DiscordPresence.Build(new PresenceState { ReplayActive = true, Game = "Valorant", IdleText = "Chillt", AppStartedAt = Start }).Details);
        Assert.Equal("Replay-Puffer aktiv", DiscordPresence.Build(new PresenceState { ReplayActive = true, Game = "Valorant", ShowGame = false, IdleText = "Chillt", AppStartedAt = Start }).Details);
    }

    [Fact]
    public void IdleText_RecordingAndEditorStillWin()
    {
        Assert.Equal("Nimmt auf", DiscordPresence.Build(new PresenceState { Recording = true, IdleText = "Chillt", AppStartedAt = Start }).Details);
        Assert.Equal("Schneidet Clips im Editor", DiscordPresence.Build(new PresenceState { InEditor = true, IdleText = "Chillt", AppStartedAt = Start }).Details);
    }

    [Fact]
    public void Idle()
        => Assert.Equal("Schaut Clips an", DiscordPresence.Build(new PresenceState { AppStartedAt = Start }).Details);

    [Fact]
    public void SameState_GivesEqualActivity()
    {
        var s = new PresenceState { ReplayActive = true, Game = "X Y", AppStartedAt = Start };
        Assert.Equal(DiscordPresence.Build(s), DiscordPresence.Build(s with { }));
    }

    [Theory]
    [InlineData("a", "a ")]
    [InlineData("  Rocket   League ", "Rocket League")]
    public void Clean_FitsDiscordLimits(string input, string expected)
        => Assert.Equal(expected, DiscordPresence.Clean(input));

    [Fact]
    public void Clean_CutsTo128()
        => Assert.Equal(128, DiscordPresence.Clean(new string('x', 300)).Length);

    [Fact]
    public void EncodeFrame_HeaderIsLittleEndian()
    {
        var f = DiscordPresence.EncodeFrame(1, "{\"ä\":1}");
        var body = Encoding.UTF8.GetBytes("{\"ä\":1}");
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(f));
        Assert.Equal(body.Length, BinaryPrimitives.ReadInt32LittleEndian(f.AsSpan(4)));
        Assert.Equal(body, f[8..]);
    }

    [Fact]
    public void Handshake()
    {
        var j = JsonDocument.Parse(DiscordPresence.HandshakeJson("123")).RootElement;
        Assert.Equal(1, j.GetProperty("v").GetInt32());
        Assert.Equal("123", j.GetProperty("client_id").GetString());
    }

    [Fact]
    public void SetActivity_Json()
    {
        var j = JsonDocument.Parse(DiscordPresence.SetActivityJson(42, new DiscordActivity("Nimmt auf", "Valorant", 1000), "n1")).RootElement;
        Assert.Equal("SET_ACTIVITY", j.GetProperty("cmd").GetString());
        Assert.Equal("n1", j.GetProperty("nonce").GetString());
        var args = j.GetProperty("args");
        Assert.Equal(42, args.GetProperty("pid").GetInt32());
        var act = args.GetProperty("activity");
        Assert.Equal("Nimmt auf", act.GetProperty("details").GetString());
        Assert.Equal("Valorant", act.GetProperty("state").GetString());
        Assert.Equal(1000, act.GetProperty("timestamps").GetProperty("start").GetInt64());
    }

    [Fact]
    public void SetActivity_HasLogoAndAppName()
    {
        var j = JsonDocument.Parse(DiscordPresence.SetActivityJson(1, new DiscordActivity("Nimmt auf", null, 1, "Mein Tool"), "n")).RootElement;
        var assets = j.GetProperty("args").GetProperty("activity").GetProperty("assets");
        Assert.Equal("logo", assets.GetProperty("large_image").GetString());
        Assert.Equal("Mein Tool", assets.GetProperty("large_text").GetString());
    }

    [Fact]
    public void Build_UsesAppNameForImageText()
    {
        Assert.Equal("Mein Tool", DiscordPresence.Build(new PresenceState { AppName = "Mein Tool", AppStartedAt = Start }).ImageText);
        Assert.Equal("ClipTool", DiscordPresence.Build(new PresenceState { AppStartedAt = Start }).ImageText);
    }

    [Fact]
    public void SetActivity_NullClears()
    {
        var j = JsonDocument.Parse(DiscordPresence.SetActivityJson(1, null, "n")).RootElement;
        Assert.Equal(JsonValueKind.Null, j.GetProperty("args").GetProperty("activity").ValueKind);
    }
}

public class DiscordAppIdTests
{
    [Theory]
    [InlineData("1234567890123456789", true)]
    [InlineData("12345678901234567", true)]
    [InlineData("123", false)]
    [InlineData("12345678901234567x", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValid(string? id, bool expected) => Assert.Equal(expected, DiscordPresence.IsValidApplicationId(id));

    [Fact]
    public void Effective_UsesOwnIdIfValid()
        => Assert.Equal("1234567890123456789", DiscordPresence.EffectiveApplicationId(" 1234567890123456789 "));

    [Theory]
    [InlineData("")]
    [InlineData("quatsch")]
    [InlineData(null)]
    public void Effective_FallsBackToDefault(string? id)
        => Assert.Equal(DiscordPresence.DefaultApplicationId, DiscordPresence.EffectiveApplicationId(id));
}
