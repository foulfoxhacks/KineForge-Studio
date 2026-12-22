// SPDX-License-Identifier: Apache-2.0
// The client against a small obs-websocket 5 server written from the protocol document (not OBS itself).
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KineForge.Obs;

namespace KineForge.Obs.Tests;

public sealed class ObsClientTests
{
    [Fact]
    public void AuthStringFollowsTheProtocol()
    {
        // Computed step by step, independently of the client.
        var secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("supersecretpassword" + "lM1GncleQOaCu9lT1yeUZhFYnqhsLLP1G5lAGo3ixaI=")));
        var expected = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + "+IxH4CnCiqpX1rM9scsNynZzbOe4KhDeYcTNS3PDaeY=")));
        Assert.Equal(expected, ObsClient.AuthString("supersecretpassword", "lM1GncleQOaCu9lT1yeUZhFYnqhsLLP1G5lAGo3ixaI=", "+IxH4CnCiqpX1rM9scsNynZzbOe4KhDeYcTNS3PDaeY="));
    }

    [Theory]
    [InlineData("localhost", true)] [InlineData("127.0.0.1", true)] [InlineData("::1", true)]
    [InlineData("192.168.1.20", false)] [InlineData("obs.example.com", false)]
    public void OnlyThisPcIsAllowed(string host, bool ok) => Assert.Equal(ok, ObsClient.IsLocalHost(host));

    [Fact]
    public async Task RemoteHostIsRefusedWithoutConnecting()
    {
        await using var c = new ObsClient();
        var r = await c.ConnectAsync("192.168.1.20", 4455, null);
        Assert.Equal(CommandStatusName.Denied, r.Status.ToString());
    }

    [Fact]
    public async Task ConnectsWithPasswordReadsStateAndFollowsEvents()
    {
        await using var server = new FakeObs("hunter2");
        await using var c = new ObsClient();
        var r = await c.ConnectAsync("127.0.0.1", server.Port, "hunter2");
        Assert.True(r.Succeeded, r.Message);
        var s = c.Status;
        Assert.True(s.Connected);
        Assert.Equal("5.5.0", s.Version);
        Assert.Equal(["Gameplay", "Starting"], s.Scenes);   // top-down, like OBS shows them
        Assert.Equal("Gameplay", s.CurrentScene);
        Assert.False(s.Recording);
        Assert.False(s.Streaming);
        Assert.Equal(0, server.Starts);                     // connecting never starts anything

        Assert.True((await c.SetSceneAsync("Starting")).Succeeded);
        await Until(() => c.Status.CurrentScene == "Starting");
        Assert.True((await c.SetRecordingAsync(true)).Succeeded);
        await Until(() => c.Status.Recording == true);
        Assert.Equal(1, server.Starts);

        var bad = await c.SetSceneAsync("Missing");
        Assert.False(bad.Succeeded);
        Assert.Contains("No scene", bad.Message);
    }

    [Fact]
    public async Task WrongPasswordIsReported()
    {
        await using var server = new FakeObs("hunter2");
        await using var c = new ObsClient();
        var r = await c.ConnectAsync("127.0.0.1", server.Port, "wrong");
        Assert.False(r.Succeeded);
        Assert.Contains("password", r.Message);
        Assert.False(c.Status.Connected);
    }

    [Fact]
    public async Task MissingPasswordIsReportedBeforeSending()
    {
        await using var server = new FakeObs("hunter2");
        await using var c = new ObsClient();
        var r = await c.ConnectAsync("127.0.0.1", server.Port, null);
        Assert.False(r.Succeeded);
        Assert.Contains("asks for a password", r.Message);
    }

    [Fact]
    public async Task NoServerGivesAClearMessage()
    {
        int port = FreePort();
        await using var c = new ObsClient();
        var r = await c.ConnectAsync("127.0.0.1", port, null);
        Assert.False(r.Succeeded);
        Assert.Contains("Is OBS running", r.Message);
    }

    [Fact]
    public async Task ServerClosingMarksDisconnected()
    {
        var server = new FakeObs(null);
        await using var c = new ObsClient();
        Assert.True((await c.ConnectAsync("localhost", server.Port, null)).Succeeded);
        await server.DisposeAsync();
        await Until(() => !c.Status.Connected);
        Assert.False((await c.SetStreamingAsync(true)).Succeeded);
    }

    private static class CommandStatusName { public const string Denied = "Denied"; }

    private static async Task Until(Func<bool> f)
    {
        for (int i = 0; i < 100 && !f(); i++) await Task.Delay(30);
        Assert.True(f());
    }

    internal static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }

    /// <summary>Minimal obs-websocket 5 server: Hello/Identify with auth, a few requests, and their events.</summary>
    private sealed class FakeObs : IAsyncDisposable
    {
        private readonly HttpListener _http = new();
        private readonly string? _password;
        private readonly CancellationTokenSource _cts = new();
        private readonly List<WebSocket> _sockets = [];
        private string _scene = "Gameplay";
        private bool _recording;
        public int Port { get; }
        public int Starts;

        public FakeObs(string? password)
        {
            _password = password;
            Port = FreePort();
            _http.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _http.Start();
            _ = Task.Run(AcceptAsync);
        }

        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _http.GetContextAsync(); } catch (Exception) { return; }
                _ = Task.Run(() => ServeAsync(ctx));
            }
        }

        private async Task ServeAsync(HttpListenerContext ctx)
        {
            var wsc = await ctx.AcceptWebSocketAsync("obswebsocket.json");
            var ws = wsc.WebSocket;
            lock (_sockets) _sockets.Add(ws);
            const string salt = "c2FsdA==", challenge = "Y2hhbGxlbmdl";
            var hello = new JsonObject { ["obsWebSocketVersion"] = "5.5.0", ["rpcVersion"] = 1 };
            if (_password is not null) hello["authentication"] = new JsonObject { ["challenge"] = challenge, ["salt"] = salt };
            await Send(ws, 0, hello);
            try
            {
                var identify = await Receive(ws);
                if (_password is not null && identify?["d"]?["authentication"]?.GetValue<string>() != ObsClient.AuthString(_password, salt, challenge))
                { await ws.CloseAsync((WebSocketCloseStatus)4009, "Authentication failed.", default); return; }
                await Send(ws, 2, new JsonObject { ["negotiatedRpcVersion"] = 1 });
                while (await Receive(ws) is { } m)
                {
                    var d = m["d"]!;
                    string type = d["requestType"]!.GetValue<string>(), id = d["requestId"]!.GetValue<string>();
                    JsonObject? data = null; bool ok = true; string? comment = null; JsonObject? ev = null; string? evType = null;
                    switch (type)
                    {
                        case "GetSceneList":
                            data = new JsonObject { ["currentProgramSceneName"] = _scene, ["scenes"] = new JsonArray(
                                new JsonObject { ["sceneName"] = "Starting", ["sceneIndex"] = 0 }, new JsonObject { ["sceneName"] = "Gameplay", ["sceneIndex"] = 1 }) };
                            break;
                        case "GetRecordStatus": data = new JsonObject { ["outputActive"] = _recording }; break;
                        case "GetStreamStatus": data = new JsonObject { ["outputActive"] = false }; break;
                        case "SetCurrentProgramScene":
                            var name = d["requestData"]!["sceneName"]!.GetValue<string>();
                            if (name is "Gameplay" or "Starting") { _scene = name; evType = "CurrentProgramSceneChanged"; ev = new JsonObject { ["sceneName"] = name }; }
                            else { ok = false; comment = "No scene was found by the name of `" + name + "`."; }
                            break;
                        case "StartRecord":
                            Interlocked.Increment(ref Starts); _recording = true;
                            evType = "RecordStateChanged"; ev = new JsonObject { ["outputActive"] = true, ["outputState"] = "OBS_WEBSOCKET_OUTPUT_STARTED" };
                            break;
                        default: ok = false; comment = "Unknown request"; break;
                    }
                    var status = new JsonObject { ["result"] = ok, ["code"] = ok ? 100 : 600 };
                    if (comment is not null) status["comment"] = comment;
                    var resp = new JsonObject { ["requestType"] = type, ["requestId"] = id, ["requestStatus"] = status };
                    if (data is not null) resp["responseData"] = data;
                    await Send(ws, 7, resp);
                    if (ev is not null) await Send(ws, 5, new JsonObject { ["eventType"] = evType, ["eventIntent"] = 64, ["eventData"] = ev });
                }
            }
            catch (Exception) { }
        }

        private static Task Send(WebSocket ws, int op, JsonObject d) =>
            ws.SendAsync(Encoding.UTF8.GetBytes(new JsonObject { ["op"] = op, ["d"] = d }.ToJsonString()), WebSocketMessageType.Text, true, default);

        private static async Task<JsonObject?> Receive(WebSocket ws)
        {
            var buf = new byte[65536];
            var r = await ws.ReceiveAsync(buf, default);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            return JsonNode.Parse(Encoding.UTF8.GetString(buf, 0, r.Count)) as JsonObject;
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            lock (_sockets) foreach (var s in _sockets) s.Abort();
            _http.Close();
            return ValueTask.CompletedTask;
        }
    }
}
