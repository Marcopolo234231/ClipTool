namespace ClipTool.Core.Tests;

/// <summary>Prüft, ob ClipTool die Aufnahme-Meldungen von OBS richtig versteht.</summary>
public class ObsRecordEventTests
{
    private static string Event(string state, string? path) =>
        "{\"op\":5,\"d\":{\"eventType\":\"RecordStateChanged\",\"eventIntent\":64,\"eventData\":{" +
        "\"outputActive\":" + (state == "OBS_WEBSOCKET_OUTPUT_STARTED" ? "true" : "false") +
        ",\"outputState\":\"" + state + "\"" +
        ",\"outputPath\":" + (path == null ? "null" : "\"" + path.Replace("\\", "\\\\") + "\"") +
        "}}}";

    private static List<(bool Active, string? Path)> Feed(params string[] messages)
    {
        var got = new List<(bool, string?)>();
        using var obs = new ObsWebSocketClient();
        obs.RecordStateChanged += (a, p) => got.Add((a, p));
        foreach (var m in messages) obs.HandleMessage(m);
        return got;
    }

    [Fact]
    public void StartUndStopp_werdenGemeldet()
    {
        var got = Feed(
            Event("OBS_WEBSOCKET_OUTPUT_STARTING", null),
            Event("OBS_WEBSOCKET_OUTPUT_STARTED", null),
            Event("OBS_WEBSOCKET_OUTPUT_STOPPING", null),
            Event("OBS_WEBSOCKET_OUTPUT_STOPPED", @"C:\Videos\2026-12-14 12-00-00.mkv"));

        Assert.Equal(2, got.Count);
        Assert.Equal((true, (string?)null), got[0]);
        Assert.Equal((false, (string?)@"C:\Videos\2026-12-14 12-00-00.mkv"), got[1]);
    }

    [Fact]
    public void StoppOhnePfad_gibtNull()
    {
        var got = Feed(Event("OBS_WEBSOCKET_OUTPUT_STOPPED", null));
        Assert.Single(got);
        Assert.False(got[0].Active);
        Assert.Null(got[0].Path);
    }

    [Fact]
    public void ReplayMeldungen_sindKeineAufnahme()
    {
        var got = Feed("{\"op\":5,\"d\":{\"eventType\":\"ReplayBufferStateChanged\",\"eventData\":" +
                       "{\"outputActive\":true,\"outputState\":\"OBS_WEBSOCKET_OUTPUT_STARTED\"}}}");
        Assert.Empty(got);
    }
}
