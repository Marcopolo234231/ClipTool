using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClipTool.Core;

/// <summary>
/// Spricht mit OBS über den eingebauten WebSocket-Server (obs-websocket 5, ab OBS 28 dabei).
/// Verbindet sich nur mit 127.0.0.1, also nur mit deinem eigenen PC.
/// </summary>
public sealed class ObsWebSocketClient : IDisposable
{
    private ClientWebSocket? _ws;
    private CancellationTokenSource? _loopCts;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    /// <summary>OBS hat einen Replay gespeichert. Parameter = Pfad der Datei.</summary>
    public event Action<string>? ReplaySaved;
    /// <summary>Replay-Puffer wurde gestartet (true) oder gestoppt (false).</summary>
    public event Action<bool>? ReplayBufferStateChanged;
    /// <summary>
    /// Normale Aufnahme wurde gestartet (true) oder gestoppt (false).
    /// Beim Stoppen ist der zweite Parameter der Pfad der fertigen Datei (falls OBS ihn mitschickt).
    /// </summary>
    public event Action<bool, string?>? RecordStateChanged;
    /// <summary>Laufende Aufnahme wurde pausiert (true) oder fortgesetzt (false).</summary>
    public event Action<bool>? RecordPauseChanged;
    /// <summary>In OBS wurde ein anderes Profil gewählt. Parameter = Name des Profils.</summary>
    public event Action<string>? ProfileChanged;
    /// <summary>Verbindung zu OBS ist weg (z.B. OBS geschlossen).</summary>
    public event Action? Disconnected;

    public bool IsConnected => _ws?.State == WebSocketState.Open;

    // Event-Gruppe "Outputs" (1 << 6) enthält ReplayBufferSaved, ReplayBufferStateChanged und RecordStateChanged
    private const int EventSubscriptionOutputs = 1 << 6;
    // Event-Gruppe "Config" enthält CurrentProfileChanged
    private const int EventSubscriptionConfig = 1 << 1;

    public async Task ConnectAsync(int port, string password, CancellationToken ct = default)
    {
        Close();
        var ws = new ClientWebSocket();
        ws.Options.AddSubProtocol("obswebsocket.json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), timeout.Token);

        // 1) Hello von OBS lesen
        var hello = await ReceiveMessageAsync(ws, timeout.Token)
                    ?? throw new ObsException("OBS hat nicht geantwortet.");
        using var helloDoc = JsonDocument.Parse(hello);
        var helloD = helloDoc.RootElement.GetProperty("d");

        var identify = new JsonObject
        {
            ["rpcVersion"] = 1,
            ["eventSubscriptions"] = EventSubscriptionOutputs | EventSubscriptionConfig,
        };

        if (helloD.TryGetProperty("authentication", out var auth))
        {
            if (string.IsNullOrEmpty(password))
                throw new ObsException("OBS will ein WebSocket-Passwort. Trag es in den Einstellungen ein " +
                                       "(OBS → Werkzeuge → WebSocket-Servereinstellungen → Verbindungsinfo anzeigen).");
            identify["authentication"] = ComputeAuth(password,
                auth.GetProperty("salt").GetString()!, auth.GetProperty("challenge").GetString()!);
        }

        // 2) Identify schicken
        await SendRawAsync(ws, new JsonObject { ["op"] = 1, ["d"] = identify }.ToJsonString(), timeout.Token);

        // 3) Identified abwarten (bei falschem Passwort schliesst OBS die Verbindung)
        string? identified;
        try { identified = await ReceiveMessageAsync(ws, timeout.Token); }
        catch (WebSocketException) { identified = null; }

        if (identified == null)
        {
            var reason = ws.CloseStatusDescription;
            var status = ws.CloseStatus;
            ws.Dispose();
            throw new ObsException(status == (WebSocketCloseStatus)4009
                ? "Das WebSocket-Passwort ist falsch."
                : $"OBS hat die Verbindung abgelehnt. {reason}");
        }

        _ws = ws;
        _loopCts = new CancellationTokenSource();
        _ = Task.Run(() => ReceiveLoopAsync(ws, _loopCts.Token));
        Log.Write("Mit OBS verbunden.");
    }

    /// <summary>Schickt eine Anfrage an OBS und wartet auf die Antwort.</summary>
    public async Task<JsonElement> RequestAsync(string requestType, JsonObject? data = null, CancellationToken ct = default)
    {
        var ws = _ws;
        if (ws == null || ws.State != WebSocketState.Open)
            throw new ObsException("Nicht mit OBS verbunden.");

        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var d = new JsonObject { ["requestType"] = requestType, ["requestId"] = id };
        if (data != null) d["requestData"] = data;

        try
        {
            await SendRawAsync(ws, new JsonObject { ["op"] = 6, ["d"] = d }.ToJsonString(), ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using (timeout.Token.Register(() => tcs.TrySetException(new ObsException($"OBS antwortet nicht auf {requestType}."))))
                return await tcs.Task;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task<bool> GetReplayBufferActiveAsync()
    {
        var r = await RequestAsync("GetReplayBufferStatus");
        return r.TryGetProperty("outputActive", out var a) && a.GetBoolean();
    }

    public Task StartReplayBufferAsync() => RequestAsync("StartReplayBuffer");
    public Task StopReplayBufferAsync() => RequestAsync("StopReplayBuffer");
    public Task SaveReplayBufferAsync() => RequestAsync("SaveReplayBuffer");

    /// <summary>Läuft gerade eine normale Aufnahme, und wie lange schon?</summary>
    public async Task<(bool Active, bool Paused, TimeSpan Duration)> GetRecordStatusAsync()
    {
        var r = await RequestAsync("GetRecordStatus");
        bool active = r.TryGetProperty("outputActive", out var a) && a.GetBoolean();
        double ms = r.TryGetProperty("outputDuration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
        bool paused = r.TryGetProperty("outputPaused", out var p) && p.GetBoolean();
        return (active, paused, TimeSpan.FromMilliseconds(ms));
    }

    public Task StartRecordAsync() => RequestAsync("StartRecord");
    public Task StopRecordAsync() => RequestAsync("StopRecord");
    public Task ToggleRecordPauseAsync() => RequestAsync("ToggleRecordPause");

    /// <summary>Läuft gerade ein Stream?</summary>
    public async Task<bool> GetStreamActiveAsync()
    {
        var r = await RequestAsync("GetStreamStatus");
        return r.TryGetProperty("outputActive", out var a) && a.GetBoolean();
    }

    public Task StopStreamAsync() => RequestAsync("StopStream");

    /// <summary>Name des Profils, das in OBS gerade aktiv ist.</summary>
    public async Task<string?> GetCurrentProfileAsync()
    {
        var r = await RequestAsync("GetProfileList");
        return r.TryGetProperty("currentProfileName", out var n) ? n.GetString() : null;
    }

    public async Task<string?> GetRecordDirectoryAsync()
    {
        var r = await RequestAsync("GetRecordDirectory");
        return r.TryGetProperty("recordDirectory", out var d) ? d.GetString() : null;
    }

    /// <summary>
    /// Alle Audio-Quellen mit ihren Spuren. Quellen ohne Ton (z.B. Bilder) werden übersprungen.
    /// </summary>
    public async Task<List<ObsAudioSource>> GetAudioSourcesAsync()
    {
        var result = new List<ObsAudioSource>();
        var list = await RequestAsync("GetInputList");
        foreach (var input in list.GetProperty("inputs").EnumerateArray())
        {
            var name = input.GetProperty("inputName").GetString() ?? "";
            var kind = input.TryGetProperty("unversionedInputKind", out var uk) ? uk.GetString() ?? ""
                     : input.TryGetProperty("inputKind", out var k) ? k.GetString() ?? "" : "";

            bool[] tracks;
            try
            {
                var at = await RequestAsync("GetInputAudioTracks", new JsonObject { ["inputName"] = name });
                var t = at.GetProperty("inputAudioTracks");
                tracks = Enumerable.Range(1, 6)
                    .Select(i => t.TryGetProperty(i.ToString(), out var v) && v.ValueKind == JsonValueKind.True)
                    .ToArray();
            }
            catch (ObsException) { continue; } // Quelle ohne Ton

            string? window = null;
            try
            {
                var st = await RequestAsync("GetInputSettings", new JsonObject { ["inputName"] = name });
                if (st.TryGetProperty("inputSettings", out var set) && set.TryGetProperty("window", out var w))
                    window = w.GetString();
            }
            catch (ObsException) { }

            result.Add(new ObsAudioSource(name, kind, window, tracks));
        }
        return result;
    }

    /// <summary>Schöne Spurnamen 1–6 aus OBS.</summary>
    public async Task<List<string>> GetTrackNamesAsync() => TrackNaming.Build(await GetAudioSourcesAsync());

    /// <summary>Name der Szene, die gerade aufgenommen wird.</summary>
    public async Task<string> GetCurrentSceneAsync()
    {
        var r = await RequestAsync("GetCurrentProgramScene");
        if (r.TryGetProperty("currentProgramSceneName", out var n) && n.GetString() is { } name) return name;
        return r.GetProperty("sceneName").GetString() ?? "";
    }

    /// <summary>Speichert ein Bild der aktuellen Szene als PNG (OBS schreibt die Datei selbst).</summary>
    public async Task SaveScreenshotAsync(string filePath)
    {
        var scene = await GetCurrentSceneAsync();
        await RequestAsync("SaveSourceScreenshot", new JsonObject
        {
            ["sourceName"] = scene,
            ["imageFormat"] = "png",
            ["imageFilePath"] = filePath,
        });
    }

    public async Task<string> GetObsVersionAsync()
    {
        var r = await RequestAsync("GetVersion");
        return r.TryGetProperty("obsVersion", out var v) ? v.GetString() ?? "?" : "?";
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var msg = await ReceiveMessageAsync(ws, ct);
                if (msg == null) break;
                HandleMessage(msg);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("OBS-Verbindung Fehler: " + ex.Message);
        }

        foreach (var p in _pending.Values)
            p.TrySetException(new ObsException("Verbindung zu OBS verloren."));
        _pending.Clear();

        if (!ct.IsCancellationRequested)
        {
            Log.Write("Verbindung zu OBS getrennt.");
            Disconnected?.Invoke();
        }
    }

    /// <summary>Wertet eine Meldung von OBS aus (intern statt privat, damit die Tests sie füttern können).</summary>
    internal void HandleMessage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        int op = root.GetProperty("op").GetInt32();
        var d = root.GetProperty("d");

        if (op == 7) // RequestResponse
        {
            var id = d.GetProperty("requestId").GetString() ?? "";
            if (!_pending.TryGetValue(id, out var tcs)) return;

            var status = d.GetProperty("requestStatus");
            if (status.GetProperty("result").GetBoolean())
            {
                var data = d.TryGetProperty("responseData", out var rd) ? rd.Clone() : default;
                tcs.TrySetResult(data);
            }
            else
            {
                int code = status.TryGetProperty("code", out var c) ? c.GetInt32() : 0;
                string comment = status.TryGetProperty("comment", out var cm) ? cm.GetString() ?? "" : "";
                tcs.TrySetException(new ObsException(TranslateError(d.GetProperty("requestType").GetString(), code, comment), code));
            }
        }
        else if (op == 5) // Event
        {
            var type = d.GetProperty("eventType").GetString();
            var data = d.TryGetProperty("eventData", out var ed) ? ed : default;

            if (type == "ReplayBufferSaved" && data.ValueKind == JsonValueKind.Object)
            {
                var path = data.GetProperty("savedReplayPath").GetString();
                if (!string.IsNullOrEmpty(path))
                {
                    Log.Write("Replay gespeichert: " + path);
                    ReplaySaved?.Invoke(path);
                }
            }
            else if (type == "ReplayBufferStateChanged" && data.ValueKind == JsonValueKind.Object)
            {
                var state = data.TryGetProperty("outputState", out var s) ? s.GetString() : "";
                // Nur die "fertigen" Zustände melden
                if (state == "OBS_WEBSOCKET_OUTPUT_STARTED") ReplayBufferStateChanged?.Invoke(true);
                else if (state == "OBS_WEBSOCKET_OUTPUT_STOPPED") ReplayBufferStateChanged?.Invoke(false);
            }
            else if (type == "RecordStateChanged" && data.ValueKind == JsonValueKind.Object)
            {
                var state = data.TryGetProperty("outputState", out var s) ? s.GetString() : "";
                var path = data.TryGetProperty("outputPath", out var p) && p.ValueKind == JsonValueKind.String
                    ? p.GetString() : null;
                if (state == "OBS_WEBSOCKET_OUTPUT_STARTED")
                {
                    Log.Write("Aufnahme gestartet.");
                    RecordStateChanged?.Invoke(true, null);
                }
                else if (state == "OBS_WEBSOCKET_OUTPUT_STOPPED")
                {
                    Log.Write("Aufnahme gestoppt: " + (path ?? "?"));
                    RecordStateChanged?.Invoke(false, string.IsNullOrEmpty(path) ? null : path);
                }
                else if (state == "OBS_WEBSOCKET_OUTPUT_PAUSED") RecordPauseChanged?.Invoke(true);
                else if (state == "OBS_WEBSOCKET_OUTPUT_RESUMED") RecordPauseChanged?.Invoke(false);
            }
            else if (type == "CurrentProfileChanged" && data.ValueKind == JsonValueKind.Object)
            {
                if (data.TryGetProperty("profileName", out var n) && n.GetString() is { Length: > 0 } name)
                    ProfileChanged?.Invoke(name);
            }
        }
    }

    private static string TranslateError(string? request, int code, string comment) => code switch
    {
        500 when request == "StartRecord" => "Die Aufnahme läuft schon.",
        501 when request is "StopRecord" => "Es läuft gerade keine Aufnahme.",
        500 => "Läuft schon.",
        501 => "Der Replay-Puffer läuft nicht.",
        604 => "Der Replay-Puffer ist in OBS nicht aktiviert (OBS → Einstellungen → Ausgabe → Wiederholungspuffer).",
        _ => $"OBS-Fehler bei {request} (Code {code}): {comment}",
    };

    /// <summary>
    /// Passwort-Hash nach obs-websocket 5:
    /// secret = base64(sha256(passwort + salt)), auth = base64(sha256(secret + challenge))
    /// </summary>
    public static string ComputeAuth(string password, string salt, string challenge)
    {
        var secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
    }

    private async Task SendRawAsync(ClientWebSocket ws, string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        await _sendLock.WaitAsync(ct);
        try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct); }
        finally { _sendLock.Release(); }
    }

    private static async Task<string?> ReceiveMessageAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) break;
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public void Close()
    {
        _loopCts?.Cancel();
        _loopCts = null;
        var ws = _ws;
        _ws = null;
        if (ws != null)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                    ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).Wait(500);
            }
            catch { }
            ws.Dispose();
        }
    }

    public void Dispose() => Close();
}

public class ObsException : Exception
{
    public int Code { get; }
    public ObsException(string message, int code = 0) : base(message) => Code = code;
}
