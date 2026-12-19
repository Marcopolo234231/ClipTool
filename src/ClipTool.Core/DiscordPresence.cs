using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClipTool.Core;

/// <summary>Was ClipTool gerade macht (daraus wird der Discord-Status gebaut).</summary>
public sealed record PresenceState
{
    public bool Recording { get; init; }
    public DateTime? RecordStartedAt { get; init; }
    public bool InEditor { get; init; }
    public bool ReplayActive { get; init; }
    public string? Game { get; init; }
    /// <summary>Spielname anzeigen (in den Einstellungen abschaltbar).</summary>
    public bool ShowGame { get; init; } = true;
    /// <summary>Seit wann ClipTool läuft (für die Zeitanzeige, wenn nicht aufgenommen wird).</summary>
    public DateTime AppStartedAt { get; init; }
    /// <summary>Eigener Text, wenn kein Spiel offen ist (leer = Standardtext).</summary>
    public string? IdleText { get; init; }
    /// <summary>App-Name (eigener Name oder "ClipTool"), erscheint beim Drüberfahren übers Bild.</summary>
    public string? AppName { get; init; }
}

/// <summary>Der Status, so wie er in Discord erscheint.</summary>
/// <param name="Details">Erste Zeile unter dem App-Namen, z.B. "Nimmt auf".</param>
/// <param name="State">Zweite Zeile, z.B. der Spielname (null = keine).</param>
/// <param name="StartUnix">Ab wann Discord die Zeit zählt (Unix-Sekunden).</param>
/// <param name="ImageText">Text beim Drüberfahren übers grosse Bild (z.B. der eigene App-Name).</param>
public sealed record DiscordActivity(string Details, string? State, long StartUnix, string? ImageText = null);

public static class DiscordPresence
{
    /// <summary>
    /// Standard-Application-ID der ClipTool-Discord-App (discord.com/developers/applications). Nicht geheim.
    /// Der Name dieser Discord-App erscheint in Discord bei „Spielt …“.
    /// </summary>
    public const string DefaultApplicationId = "1583804074502131786";

    /// <summary>
    /// Welche ID benutzt wird: die eigene aus den Einstellungen (falls gültig), sonst die Standard-ID.
    /// Leer = keine ID → Rich Presence macht nichts.
    /// </summary>
    public static string EffectiveApplicationId(string? custom)
    {
        var c = (custom ?? "").Trim();
        return IsValidApplicationId(c) ? c : DefaultApplicationId;
    }

    /// <summary>Discord-IDs sind lange Zahlen (17–20 Ziffern).</summary>
    public static bool IsValidApplicationId(string? id)
        => id is { Length: >= 17 and <= 20 } && id.All(char.IsAsciiDigit);

    /// <summary>
    /// Baut den Status. Wichtigstes zuerst: Aufnahme, dann Editor, dann Replay-Puffer.
    /// </summary>
    public static DiscordActivity Build(PresenceState s)
        => BuildText(s) with { ImageText = string.IsNullOrWhiteSpace(s.AppName) ? UserProfile.DefaultAppName : s.AppName };

    /// <summary>
    /// Name des Bilds, das unter „Rich Presence → Art Assets“ der Discord-App hochgeladen sein muss.
    /// Das normale App Icon zeigt Discord im Status nicht als grosses Bild an.
    /// </summary>
    public const string LargeImageKey = "logo";

    private static DiscordActivity BuildText(PresenceState s)
    {
        var game = s.ShowGame && !string.IsNullOrWhiteSpace(s.Game) ? Clean(s.Game) : null;
        long appStart = ToUnix(s.AppStartedAt);

        if (s.Recording)
            return new DiscordActivity("Nimmt auf", game, ToUnix(s.RecordStartedAt ?? s.AppStartedAt));
        if (s.InEditor)
            return new DiscordActivity("Schneidet Clips im Editor", null, appStart);
        // Kein Spiel offen → eigener Text, falls eingestellt
        if (game == null && string.IsNullOrWhiteSpace(s.Game) && !string.IsNullOrWhiteSpace(s.IdleText))
            return new DiscordActivity(Clean(s.IdleText), s.ReplayActive ? "Replay-Puffer aktiv" : null, appStart);
        if (s.ReplayActive)
            return game != null
                ? new DiscordActivity($"Spielt {game}", "Replay-Puffer aktiv", appStart)
                : new DiscordActivity("Replay-Puffer aktiv", "Bereit zum Clippen", appStart);
        return new DiscordActivity("Schaut Clips an", null, appStart);
    }

    private static long ToUnix(DateTime t)
        => new DateTimeOffset(t.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(t, DateTimeKind.Local) : t).ToUnixTimeSeconds();

    /// <summary>Discord will 2–128 Zeichen pro Zeile.</summary>
    internal static string Clean(string text)
    {
        var t = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (t.Length > 128) t = t[..128];
        if (t.Length < 2) t = t.PadRight(2);
        return t;
    }

    // ---------------- Discord-IPC (lokal über eine Named Pipe) ----------------

    internal const int OpHandshake = 0, OpFrame = 1, OpClose = 2, OpPing = 3, OpPong = 4;

    /// <summary>Ein Paket: 4 Byte Opcode, 4 Byte Länge (beides Little Endian), dann JSON.</summary>
    internal static byte[] EncodeFrame(int opcode, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var buf = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), body.Length);
        body.CopyTo(buf, 8);
        return buf;
    }

    internal static string HandshakeJson(string clientId)
        => new JsonObject { ["v"] = 1, ["client_id"] = clientId }.ToJsonString();

    /// <summary>SET_ACTIVITY-Befehl. activity = null löscht den Status.</summary>
    internal static string SetActivityJson(int pid, DiscordActivity? activity, string nonce)
    {
        JsonNode? act = null;
        if (activity != null)
        {
            var a = new JsonObject
            {
                ["type"] = 0, // "Spielt"
                ["details"] = Clean(activity.Details),
                ["timestamps"] = new JsonObject { ["start"] = activity.StartUnix },
            };
            if (activity.State != null) a["state"] = Clean(activity.State);
            a["assets"] = new JsonObject
            {
                ["large_image"] = LargeImageKey,
                ["large_text"] = Clean(activity.ImageText ?? UserProfile.DefaultAppName),
            };
            act = a;
        }
        return new JsonObject
        {
            ["cmd"] = "SET_ACTIVITY",
            ["args"] = new JsonObject { ["pid"] = pid, ["activity"] = act },
            ["nonce"] = nonce,
        }.ToJsonString();
    }
}

/// <summary>
/// Redet direkt mit der Discord-App auf diesem PC (Named Pipe "discord-ipc-0" bis "-9").
/// Kein Internet, kein Server. Läuft im Hintergrund, verbindet sich selbst neu,
/// und schickt höchstens alle paar Sekunden etwas (Discord erlaubt nicht mehr).
/// </summary>
public sealed class DiscordRpcClient : IDisposable
{
    private readonly string _clientId;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private DiscordActivity? _wanted;
    private bool _hasWanted;
    private Task? _loop;

    public DiscordRpcClient(string clientId) => _clientId = clientId;

    /// <summary>Neuen Status setzen (null = Status löschen). Wird im Hintergrund geschickt.</summary>
    public void Set(DiscordActivity? activity)
    {
        lock (_lock)
        {
            _wanted = activity;
            _hasWanted = true;
            _loop ??= Task.Run(() => RunAsync(_cts.Token));
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        bool loggedMissing = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = await ConnectAsync(ct);
                if (pipe == null)
                {
                    if (!loggedMissing) Log.Write("Discord: nicht offen, versuche es später wieder");
                    loggedMissing = true;
                    await Task.Delay(TimeSpan.FromSeconds(20), ct);
                    continue;
                }
                loggedMissing = false;
                await RunConnectedAsync(pipe, ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Log.Write("Discord: " + ex.Message);
                try { await Task.Delay(TimeSpan.FromSeconds(20), ct); } catch { return; }
            }
        }
    }

    private static async Task<System.IO.Pipes.NamedPipeClientStream?> ConnectAsync(CancellationToken ct)
    {
        for (int i = 0; i < 10; i++)
        {
            var pipe = new System.IO.Pipes.NamedPipeClientStream(".", $"discord-ipc-{i}",
                System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(300, ct);
                return pipe;
            }
            catch (OperationCanceledException) { pipe.Dispose(); throw; }
            catch { pipe.Dispose(); }
        }
        return null;
    }

    private async Task RunConnectedAsync(Stream pipe, CancellationToken ct)
    {
        await WriteAsync(pipe, DiscordPresence.OpHandshake, DiscordPresence.HandshakeJson(_clientId), ct);
        var (op, json) = await ReadAsync(pipe, ct);
        if (op != DiscordPresence.OpFrame || !json.Contains("\"READY\""))
            throw new IOException("Discord hat die Verbindung abgelehnt: " + json);
        Log.Write("Discord: verbunden");

        var writeLock = new SemaphoreSlim(1, 1);
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Antworten von Discord lesen (sonst läuft die Pipe voll) und auf Ping antworten
        var reader = Task.Run(async () =>
        {
            try
            {
                while (!connCts.IsCancellationRequested)
                {
                    var (rop, rjson) = await ReadAsync(pipe, connCts.Token);
                    if (rop == DiscordPresence.OpPing)
                    {
                        await writeLock.WaitAsync(connCts.Token);
                        try { await WriteAsync(pipe, DiscordPresence.OpPong, rjson, connCts.Token); }
                        finally { writeLock.Release(); }
                    }
                    else if (rop == DiscordPresence.OpClose) break;
                    else if (rjson.Contains("\"ERROR\"")) Log.Write("Discord meldet: " + rjson);
                }
            }
            catch { }
            connCts.Cancel();
        });

        DiscordActivity? sent = null;
        bool sentAny = false;
        var lastSend = DateTime.MinValue;
        int pid = Environment.ProcessId;
        try
        {
            while (!connCts.IsCancellationRequested)
            {
                DiscordActivity? wanted;
                bool has;
                lock (_lock) { wanted = _wanted; has = _hasWanted; }

                // Discord erlaubt ca. 5 Änderungen pro 20 Sekunden → höchstens alle 4 Sekunden
                if (has && (!sentAny || !Equals(wanted, sent)) && DateTime.Now - lastSend >= TimeSpan.FromSeconds(4))
                {
                    var cmd = DiscordPresence.SetActivityJson(pid, wanted, Guid.NewGuid().ToString());
                    await writeLock.WaitAsync(connCts.Token);
                    try { await WriteAsync(pipe, DiscordPresence.OpFrame, cmd, connCts.Token); }
                    finally { writeLock.Release(); }
                    sent = wanted;
                    sentAny = true;
                    lastSend = DateTime.Now;
                }
                await Task.Delay(1000, connCts.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        finally
        {
            connCts.Cancel();
            try { await reader; } catch { }
        }
        if (!ct.IsCancellationRequested)
        {
            Log.Write("Discord: Verbindung weg, versuche es später wieder");
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        }
    }

    private static async Task WriteAsync(Stream s, int op, string json, CancellationToken ct)
    {
        await s.WriteAsync(DiscordPresence.EncodeFrame(op, json), ct);
        await s.FlushAsync(ct);
    }

    private static async Task<(int op, string json)> ReadAsync(Stream s, CancellationToken ct)
    {
        var head = new byte[8];
        await s.ReadExactlyAsync(head, ct);
        int op = BinaryPrimitives.ReadInt32LittleEndian(head);
        int len = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
        if (len < 0 || len > 1_000_000) throw new IOException("Ungültiges Paket von Discord");
        var body = new byte[len];
        await s.ReadExactlyAsync(body, ct);
        return (op, Encoding.UTF8.GetString(body));
    }

    /// <summary>
    /// Verbindung schliessen (beim Beenden oder Ausschalten).
    /// Discord löscht den Status von selbst, sobald die Pipe zu ist.
    /// </summary>
    public void Dispose()
    {
        Task? loop;
        lock (_lock) loop = _loop;
        _cts.Cancel();
        try { loop?.Wait(1000); } catch { }
        _cts.Dispose();
    }
}
