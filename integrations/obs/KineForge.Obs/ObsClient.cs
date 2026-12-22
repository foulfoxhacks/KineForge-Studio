// SPDX-License-Identifier: Apache-2.0
// MEDIA-05: OBS control through obs-websocket 5 (built into OBS Studio 28 and later).
// Protocol: github.com/obsproject/obs-websocket/blob/master/docs/generated/protocol.md
// - Connects only when the user asks, only to this PC (loopback), with OBS's own password.
// - The password never leaves this process in clear text: obs-websocket uses challenge-response.
// - Recording and streaming change only on an explicit call; nothing starts by itself.
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KineForge.Spatial.Contracts;

namespace KineForge.Obs;

public sealed record ObsStatus(bool Connected, string? Problem, string? Version, string? CurrentScene,
    IReadOnlyList<string> Scenes, bool? Recording, bool? Streaming)
{
    public static readonly ObsStatus Disconnected = new(false, null, null, null, [], null, null);
}

public sealed class ObsClient : IAsyncDisposable
{
    public const int DefaultPort = 4455;          // OBS's default (Tools → WebSocket Server Settings)
    public const string SubProtocol = "obswebsocket.json";
    private const int OpHello = 0, OpIdentify = 1, OpIdentified = 2, OpEvent = 5, OpRequest = 6, OpResponse = 7;
    private const int SubscribeScenes = 1 << 2, SubscribeOutputs = 1 << 6;
    private const int CloseAuthenticationFailed = 4009;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, TaskCompletionSource<JsonObject>> _pending = [];
    private readonly SemaphoreSlim _send = new(1, 1);
    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private ObsStatus _status = ObsStatus.Disconnected;
    private long _nextId;

    public ObsStatus Status { get { lock (_gate) return _status; } }
    public event Action? Changed;

    /// <summary>Only addresses on this PC are allowed: obs-websocket is unencrypted (ws://).</summary>
    public static bool IsLocalHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));

    /// <summary>base64(SHA256(base64(SHA256(password + salt)) + challenge)), as the protocol specifies.</summary>
    internal static string AuthString(string password, string salt, string challenge)
    {
        string secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
    }

    public async Task<CommandResult> ConnectAsync(string host, int port, string? password, CancellationToken ct = default)
    {
        if (!IsLocalHost(host)) return CommandResult.Denied("Only OBS on this PC can be controlled (localhost / 127.0.0.1).");
        if (port is < 1 or > 65535) return CommandResult.Denied("The port must be 1..65535.");
        await DisconnectAsync().ConfigureAwait(false);
        var ws = new ClientWebSocket();
        ws.Options.AddSubProtocol(SubProtocol);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            await ws.ConnectAsync(new Uri($"ws://{(host.Contains(':') ? $"[{host}]" : host)}:{port}"), timeout.Token).ConfigureAwait(false);
            var hello = await ReceiveAsync(ws, timeout.Token).ConfigureAwait(false);
            if (hello?["op"]?.GetValue<int>() != OpHello) return Fail(ws, "OBS did not greet as obs-websocket 5.");
            var d = hello["d"] as JsonObject;
            var identify = new JsonObject { ["rpcVersion"] = 1, ["eventSubscriptions"] = SubscribeScenes | SubscribeOutputs };
            if (d?["authentication"] is JsonObject auth)
            {
                if (string.IsNullOrEmpty(password)) return Fail(ws, "OBS asks for a password. Enter the one shown in OBS → Tools → WebSocket Server Settings.");
                identify["authentication"] = AuthString(password, auth["salt"]!.GetValue<string>(), auth["challenge"]!.GetValue<string>());
            }
            await SendRawAsync(ws, new JsonObject { ["op"] = OpIdentify, ["d"] = identify }, timeout.Token).ConfigureAwait(false);
            var identified = await ReceiveAsync(ws, timeout.Token).ConfigureAwait(false);
            if (identified is null)
                return Fail(ws, ws.CloseStatus is { } cs && (int)cs == CloseAuthenticationFailed ? "OBS rejected the password." : "OBS closed the connection: " + ws.CloseStatusDescription);
            if (identified["op"]?.GetValue<int>() != OpIdentified) return Fail(ws, "OBS did not accept the connection.");
            _ws = ws;
            _cts = new CancellationTokenSource();
            lock (_gate) _status = ObsStatus.Disconnected with { Connected = true, Version = d?["obsWebSocketVersion"]?.GetValue<string>() };
            _loop = Task.Run(() => ReadLoopAsync(ws, _cts.Token));
            await RefreshAsync().ConfigureAwait(false);
            return CommandResult.Ok;
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return Fail(ws, ct.IsCancellationRequested ? "Cancelled." :
                e is OperationCanceledException ? "OBS did not answer in time." :
                $"Could not reach OBS on {host}:{port}. Is OBS running with its WebSocket server enabled?");
        }
    }

    private CommandResult Fail(ClientWebSocket ws, string why)
    {
        ws.Abort(); ws.Dispose();
        Set(ObsStatus.Disconnected with { Problem = why });
        return CommandResult.Unavailable(why);
    }

    public async Task DisconnectAsync()
    {
        var ws = _ws; var cts = _cts; var loop = _loop;
        _ws = null; _cts = null; _loop = null;
        if (ws is null) return;
        cts?.Cancel();
        try { if (ws.State == WebSocketState.Open) await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).ConfigureAwait(false); }
        catch (WebSocketException) { }
        ws.Abort(); ws.Dispose();
        if (loop is not null) try { await loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        cts?.Dispose();
        FailPending("Disconnected.");
        Set(ObsStatus.Disconnected);
    }

    public Task<CommandResult> SetSceneAsync(string scene) => Do("SetCurrentProgramScene", new JsonObject { ["sceneName"] = scene });
    public Task<CommandResult> SetRecordingAsync(bool on) => Do(on ? "StartRecord" : "StopRecord", null);
    public Task<CommandResult> SetStreamingAsync(bool on) => Do(on ? "StartStream" : "StopStream", null);

    public async Task RefreshAsync()
    {
        try
        {
            var scenes = await RequestAsync("GetSceneList", null).ConfigureAwait(false);
            var rec = await RequestAsync("GetRecordStatus", null).ConfigureAwait(false);
            var str = await RequestAsync("GetStreamStatus", null).ConfigureAwait(false);
            // GetSceneList lists scenes bottom-up (sceneIndex); show them in OBS's top-down order.
            var names = (scenes?["scenes"] as JsonArray ?? []).OfType<JsonObject>()
                .OrderByDescending(s => s["sceneIndex"]?.GetValue<int>() ?? 0).Select(s => s["sceneName"]?.GetValue<string>() ?? "").Where(n => n.Length > 0).ToList();
            Update(s => s with
            {
                Scenes = names, CurrentScene = scenes?["currentProgramSceneName"]?.GetValue<string>(),
                Recording = rec?["outputActive"]?.GetValue<bool>(), Streaming = str?["outputActive"]?.GetValue<bool>(),
            });
        }
        catch (InvalidOperationException) { }
    }

    private async Task<CommandResult> Do(string type, JsonObject? data)
    {
        try { await RequestAsync(type, data).ConfigureAwait(false); return CommandResult.Ok; }
        catch (InvalidOperationException e) { return CommandResult.Failed(e.Message); }
    }

    /// <summary>Sends a request and waits for its response. Throws InvalidOperationException on failure.</summary>
    internal async Task<JsonObject?> RequestAsync(string type, JsonObject? data)
    {
        var ws = _ws ?? throw new InvalidOperationException("Not connected to OBS.");
        string id = Interlocked.Increment(ref _nextId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _pending[id] = tcs;
        try
        {
            var d = new JsonObject { ["requestType"] = type, ["requestId"] = id };
            if (data is not null) d["requestData"] = data;
            await SendRawAsync(ws, new JsonObject { ["op"] = OpRequest, ["d"] = d }, CancellationToken.None).ConfigureAwait(false);
            var r = await tcs.Task.WaitAsync(RequestTimeout).ConfigureAwait(false);
            var status = r["requestStatus"] as JsonObject;
            if (status?["result"]?.GetValue<bool>() != true)
                throw new InvalidOperationException($"OBS refused {type}: {status?["comment"]?.GetValue<string>() ?? "code " + status?["code"]}");
            return r["responseData"] as JsonObject;
        }
        catch (Exception e) when (e is TimeoutException or WebSocketException or ObjectDisposedException)
        { throw new InvalidOperationException($"OBS did not answer {type}.", e); }
        finally { lock (_gate) _pending.Remove(id); }
    }

    private async Task ReadLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && await ReceiveAsync(ws, ct).ConfigureAwait(false) is { } msg)
            {
                int op = msg["op"]?.GetValue<int>() ?? -1;
                var d = msg["d"] as JsonObject;
                if (op == OpResponse && d?["requestId"]?.GetValue<string>() is { } id)
                {
                    TaskCompletionSource<JsonObject>? tcs;
                    lock (_gate) _pending.TryGetValue(id, out tcs);
                    tcs?.TrySetResult(d);
                }
                else if (op == OpEvent && d is not null) OnEvent(d["eventType"]?.GetValue<string>(), d["eventData"] as JsonObject);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or System.Text.Json.JsonException or ObjectDisposedException) { }
        if (ct.IsCancellationRequested) return;
        FailPending("OBS closed the connection.");
        Set(ObsStatus.Disconnected with { Problem = "OBS closed the connection." });
    }

    private void OnEvent(string? type, JsonObject? data)
    {
        switch (type)
        {
            case "CurrentProgramSceneChanged": Update(s => s with { CurrentScene = data?["sceneName"]?.GetValue<string>() }); break;
            case "RecordStateChanged": Update(s => s with { Recording = data?["outputActive"]?.GetValue<bool>() }); break;
            case "StreamStateChanged": Update(s => s with { Streaming = data?["outputActive"]?.GetValue<bool>() }); break;
            case "SceneListChanged" or "SceneCreated" or "SceneRemoved" or "SceneNameChanged": _ = RefreshAsync(); break;
        }
    }

    private void FailPending(string why)
    {
        List<TaskCompletionSource<JsonObject>> all;
        lock (_gate) { all = [.. _pending.Values]; _pending.Clear(); }
        foreach (var t in all) t.TrySetException(new WebSocketException(why));
    }

    private void Update(Func<ObsStatus, ObsStatus> f) { lock (_gate) { if (!_status.Connected) return; _status = f(_status); } Changed?.Invoke(); }
    private void Set(ObsStatus s) { lock (_gate) _status = s; Changed?.Invoke(); }

    private async Task SendRawAsync(ClientWebSocket ws, JsonObject msg, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await _send.WaitAsync(ct).ConfigureAwait(false);
        try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false); }
        finally { _send.Release(); }
    }

    private const int MaxMessage = 4 * 1024 * 1024;

    private static async Task<JsonObject?> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[16384];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, r.Count);
            if (ms.Length > MaxMessage) throw new WebSocketException("Message from OBS is too large.");
            if (r.EndOfMessage) break;
        }
        return JsonNode.Parse(ms.ToArray()) as JsonObject;
    }

    public async ValueTask DisposeAsync() { await DisconnectAsync().ConfigureAwait(false); _send.Dispose(); }
}
