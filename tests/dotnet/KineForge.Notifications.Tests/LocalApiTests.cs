// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using KineForge.Notifications.Api;
using KineForge.Spatial.Contracts;

namespace KineForge.Notifications.Tests;

public sealed class LocalApiTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private readonly List<string> _log = new();
    private LocalApiServer _server = null!;
    private NotificationHub _hub = null!;
    private NotificationApi _notifApi = null!;
    private int Port => _server.BoundPort!.Value;

    private LocalApiServer NewServer(Action<LocalApiOptionsBuilder>? tweak = null)
    {
        var b = new LocalApiOptionsBuilder();
        tweak?.Invoke(b);
        return new LocalApiServer(new LocalApiOptions
        {
            Enabled = true,
            Port = b.Port,
            AllowEphemeralPort = true,
            DataDirectory = _dir.Path,
            RequestBurst = b.RequestBurst,
            RequestsPerSecond = b.RequestsPerSecond,
            MaxMessageBytes = b.MaxMessageBytes,
            AllowedOrigins = b.AllowedOrigins,
            PairingTimeout = b.PairingTimeout,
            Log = m => { lock (_log) _log.Add(m); },
        });
    }

    public sealed class LocalApiOptionsBuilder
    {
        public int Port = 0;
        public int RequestBurst = 40;
        public double RequestsPerSecond = 20;
        public int MaxMessageBytes = 1024 * 1024;
        public string[] AllowedOrigins = [];
        public TimeSpan PairingTimeout = TimeSpan.FromSeconds(10);
    }

    public async Task InitializeAsync() => await StartAsync(null);

    private async Task StartAsync(Action<LocalApiOptionsBuilder>? tweak)
    {
        _server = NewServer(tweak);
        _hub = new NotificationHub(new NotificationHubOptions { RateLimitBurst = 100 });
        await _hub.StartAsync(default);
        _notifApi = NotificationApi.Register(_server, _hub);
        await _server.StartAsync(default);
        Assert.True(_server.Capability.IsAvailable, _server.Capability.Reason);
    }

    private async Task RestartAsync(Action<LocalApiOptionsBuilder> tweak)
    {
        _notifApi.Dispose();
        await _server.StopAsync(default);
        await StartAsync(tweak);
    }

    public async Task DisposeAsync()
    {
        _notifApi.Dispose();
        await _server.DisposeAsync();
        _dir.Dispose();
    }

    private static JsonArray Arr(params string[] s) => new(s.Select(x => (JsonNode)x).ToArray());

    /// <summary>Pairs with the given scopes (the test plays the user approving) and returns (clientId, token).</summary>
    private async Task<(string Id, string Token)> PairAsync(string[] scopes, string[]? grant = null)
    {
        void Approve(PairingRequest p) => _server.ApprovePairing(p.Id, grant);
        _server.PairingRequested += Approve;
        try
        {
            await using var c = await ApiTestClient.ConnectAsync(Port);
            var r = await c.CallAsync("auth.pair", new JsonObject { ["name"] = "Test client", ["scopes"] = Arr(scopes) });
            Assert.True((bool)r["ok"]!, r.ToJsonString());
            return ((string)r["result"]!["clientId"]!, (string)r["result"]!["token"]!);
        }
        finally { _server.PairingRequested -= Approve; }
    }

    private async Task<ApiTestClient> AuthedAsync(string id, string token)
    {
        var c = await ApiTestClient.ConnectAsync(Port);
        var r = await c.CallAsync("auth.token", new JsonObject { ["clientId"] = id, ["token"] = token });
        Assert.True((bool)r["ok"]!, r.ToJsonString());
        return c;
    }

    private static string Code(JsonObject r) => (string)r["error"]!["code"]!;

    // ---- startup -------------------------------------------------------------------------------

    [Fact]
    public async Task DisabledByDefault()
    {
        await using var s = new LocalApiServer(new LocalApiOptions { DataDirectory = _dir.Path });
        await s.StartAsync(default);
        Assert.Equal(CapabilityState.Disabled, s.Capability.State);
        Assert.Null(s.BoundPort);
    }

    [Fact]
    public async Task NeverTakesOverAPortInUse()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var busy = ((IPEndPoint)other.LocalEndpoint).Port;
        await using var s = new LocalApiServer(new LocalApiOptions { Enabled = true, Port = busy, DataDirectory = _dir.Path });
        await s.StartAsync(default);
        Assert.Equal(CapabilityState.Unavailable, s.Capability.State);
        Assert.Contains("in use", s.Capability.Reason);
        Assert.Null(s.BoundPort);
    }

    [Fact]
    public async Task ListensOnLoopbackOnly()
    {
        var addrs = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Where(e => e.Port == Port).Select(e => e.Address).ToList();
        Assert.NotEmpty(addrs);
        Assert.All(addrs, a => Assert.True(IPAddress.IsLoopback(a)));
        await Task.CompletedTask;
    }

    // ---- authentication ------------------------------------------------------------------------

    [Fact]
    public async Task UnauthenticatedRequestsAreRefusedAndClosed()
    {
        await using var c = await ApiTestClient.ConnectAsync(Port);
        var r = await c.CallAsync("runtime.health");
        Assert.False((bool)r["ok"]!);
        Assert.Equal(ApiErrorCodes.Unauthenticated, Code(r));
        Assert.True(await c.WaitClosedAsync());
    }

    [Fact]
    public async Task WrongTokenFailsAndCloses()
    {
        var (id, token) = await PairAsync(["send.notifications"]);
        await using var c = await ApiTestClient.ConnectAsync(Port);
        var r = await c.CallAsync("auth.token", new JsonObject { ["clientId"] = id, ["token"] = token + "x" });
        Assert.Equal(ApiErrorCodes.AuthFailed, Code(r));
        Assert.True(await c.WaitClosedAsync());

        await using var c2 = await ApiTestClient.ConnectAsync(Port);
        r = await c2.CallAsync("auth.token", new JsonObject { ["clientId"] = "nope", ["token"] = token });
        Assert.Equal(ApiErrorCodes.AuthFailed, Code(r));
    }

    [Fact]
    public async Task PairingNeedsTheUserAndCanBeDenied()
    {
        // No UI subscribed: nothing can approve, so pairing is unavailable (never auto-approved).
        await using (var c = await ApiTestClient.ConnectAsync(Port))
        {
            var r = await c.CallAsync("auth.pair", new JsonObject { ["name"] = "x", ["scopes"] = Arr("send.notifications") });
            Assert.Equal(ApiErrorCodes.PairingUnavailable, Code(r));
        }

        PairingRequest? seen = null;
        void Deny(PairingRequest p) { seen = p; _server.DenyPairing(p.Id); }
        _server.PairingRequested += Deny;
        await using (var c = await ApiTestClient.ConnectAsync(Port))
        {
            var r = await c.CallAsync("auth.pair", new JsonObject { ["name"] = "Overlay tool", ["scopes"] = Arr("send.notifications") });
            Assert.Equal(ApiErrorCodes.PairingDenied, Code(r));
        }
        _server.PairingRequested -= Deny;
        Assert.Equal("Overlay tool", seen!.ClientName);
        Assert.Empty(_server.Clients);
    }

    [Fact]
    public async Task PairingTimesOutWhenUserDoesNotAnswer()
    {
        await RestartAsync(b => b.PairingTimeout = TimeSpan.FromMilliseconds(300));
        void Ignore(PairingRequest p) { }
        _server.PairingRequested += Ignore;
        await using var c = await ApiTestClient.ConnectAsync(Port);
        var r = await c.CallAsync("auth.pair", new JsonObject { ["name"] = "x", ["scopes"] = Arr("send.notifications") });
        Assert.Equal(ApiErrorCodes.PairingTimeout, Code(r));
        Assert.Empty(_server.PendingPairings);
    }

    [Fact]
    public async Task PairedTokenWorksOnNewConnectionAndUserCanNarrowScopes()
    {
        var (id, token) = await PairAsync(["send.notifications", "read.notifications"], grant: ["send.notifications", "admin.everything"]);
        await using var c = await AuthedAsync(id, token);
        var h = await c.CallAsync("runtime.health");
        Assert.True((bool)h["ok"]!, h.ToJsonString());
        Assert.Equal(id, (string)h["result"]!["clientId"]!);
        var scopes = h["result"]!["scopes"]!.AsArray().Select(x => (string)x!).ToArray();
        Assert.Equal(new[] { "send.notifications" }, scopes);   // not read, and never a scope that was not requested
    }

    [Fact]
    public async Task TokensAreStoredProtectedNotInPlainText()
    {
        var (_, token) = await PairAsync(["send.notifications"]);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(_dir.Path, ApiClientStore.FileName));
        var text = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain(token, text);
        Assert.DoesNotContain("send.notifications", text);   // whole file is DPAPI encrypted
        lock (_log) Assert.DoesNotContain(_log, l => l.Contains(token));
    }

    [Fact]
    public async Task RevokedTokenStopsWorkingAndLiveConnectionCloses()
    {
        var (id, token) = await PairAsync(["send.notifications"]);
        var (id2, token2) = await PairAsync(["send.notifications"]);
        await using var live = await AuthedAsync(id, token);
        Assert.True(_server.RevokeClient(id));
        Assert.True(await live.WaitClosedAsync());

        await using var c = await ApiTestClient.ConnectAsync(Port);
        var r = await c.CallAsync("auth.token", new JsonObject { ["clientId"] = id, ["token"] = token });
        Assert.Equal(ApiErrorCodes.AuthFailed, Code(r));

        // Other clients are unaffected; revocation survives a restart.
        await using (var other = await AuthedAsync(id2, token2)) { }
        await RestartAsync(_ => { });
        await using var c3 = await ApiTestClient.ConnectAsync(Port);
        r = await c3.CallAsync("auth.token", new JsonObject { ["clientId"] = id, ["token"] = token });
        Assert.Equal(ApiErrorCodes.AuthFailed, Code(r));
        await using var still = await AuthedAsync(id2, token2);
    }

    [Fact]
    public async Task BrowserOriginsAreRefusedUnlessAllowed()
    {
        await Assert.ThrowsAnyAsync<WebSocketException>(() => ApiTestClient.ConnectAsync(Port, origin: "https://evil.example"));
        await RestartAsync(b => b.AllowedOrigins = ["http://localhost:5173"]);
        await using var ok = await ApiTestClient.ConnectAsync(Port, origin: "http://localhost:5173");
        await Assert.ThrowsAnyAsync<WebSocketException>(() => ApiTestClient.ConnectAsync(Port, origin: "http://localhost:5174"));
    }

    [Fact]
    public async Task WrongPathOrHostIsRefused()
    {
        await Assert.ThrowsAnyAsync<WebSocketException>(() => ApiTestClient.ConnectAsync(Port, path: "/other"));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, Port);
        var s = tcp.GetStream();
        var req = $"GET /kineforge/v1 HTTP/1.1\r\nHost: attacker.example:{Port}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                  "Sec-WebSocket-Version: 13\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(req));
        var buf = new byte[256];
        var n = await s.ReadAsync(buf);
        Assert.StartsWith("HTTP/1.1 403", Encoding.ASCII.GetString(buf, 0, n));
    }

    // ---- scopes --------------------------------------------------------------------------------

    [Fact]
    public async Task ScopeIsEnforcedForMethodsAndEvents()
    {
        var (id, token) = await PairAsync(["send.notifications"]);
        await using var c = await AuthedAsync(id, token);
        Assert.Equal(ApiErrorCodes.Forbidden, Code(await c.CallAsync("notification.list")));
        Assert.Equal(ApiErrorCodes.Forbidden, Code(await c.CallAsync("notification.clear")));
        Assert.Equal(ApiErrorCodes.Forbidden, Code(await c.CallAsync("events.subscribe", new JsonObject { ["families"] = Arr("notification") })));
        Assert.Equal(ApiErrorCodes.UnknownEventFamily, Code(await c.CallAsync("events.subscribe", new JsonObject { ["families"] = Arr("nothing") })));
        var ok = await c.CallAsync("notification.send", new JsonObject { ["title"] = "hi" });
        Assert.True((bool)ok["ok"]!, ok.ToJsonString());
        Assert.Single(_hub.History);
        Assert.Equal("api:" + id, _hub.History[0].SourceId);
    }

    // ---- message validation ----------------------------------------------------------------------

    [Fact]
    public async Task MalformedUnknownAndNonFiniteRequestsGetStructuredErrors()
    {
        var (id, token) = await PairAsync(["send.notifications"]);
        await using var c = await AuthedAsync(id, token);

        await c.SendRawAsync("{ this is not json");
        Assert.Equal(ApiErrorCodes.MalformedRequest, Code((await c.ReceiveAsync())!));
        await c.SendRawAsync("[1,2,3]");
        Assert.Equal(ApiErrorCodes.MalformedRequest, Code((await c.ReceiveAsync())!));
        await c.SendRawAsync("""{"version":2,"requestId":"a","method":"runtime.health"}""");
        var v = (await c.ReceiveAsync())!;
        Assert.Equal(ApiErrorCodes.UnsupportedVersion, Code(v));
        Assert.Equal("a", (string)v["requestId"]!);
        await c.SendRawAsync("""{"version":1,"requestId":"b","method":"notification.send","params":{"title":"t","timeoutSeconds":1e400}}""");
        Assert.Equal(ApiErrorCodes.InvalidNumber, Code((await c.ReceiveAsync())!));
        await c.SendRawAsync("""{"version":1,"requestId":"c","method":"notification.send","params":{"title":"t","timeoutSeconds":NaN}}""");
        Assert.Equal(ApiErrorCodes.MalformedRequest, Code((await c.ReceiveAsync())!));
        await c.SendRawAsync("""{"version":1,"requestId":"d","method":"runtime.health","extra":1}""");
        Assert.Equal(ApiErrorCodes.MalformedRequest, Code((await c.ReceiveAsync())!));

        var u = await c.CallAsync("overlay.explode");
        Assert.Equal(ApiErrorCodes.UnknownMethod, Code(u));
        Assert.Equal(ApiErrorCodes.InvalidParams, Code(await c.CallAsync("notification.send", new JsonObject { ["title"] = "t", ["iconPath"] = "C:\\x.png" })));
        Assert.Equal(ApiErrorCodes.InvalidParams, Code(await c.CallAsync("notification.send", new JsonObject { ["title"] = "" })));

        // The connection survives all of that.
        Assert.True((bool)(await c.CallAsync("runtime.health"))["ok"]!);
    }

    [Fact]
    public async Task IconsAreValidatedThroughTheApi()
    {
        var (id, token) = await PairAsync(["send.notifications"]);
        await using var c = await AuthedAsync(id, token);
        var good = await c.CallAsync("notification.send", new JsonObject { ["title"] = "t", ["iconPngBase64"] = Convert.ToBase64String(Png.Make(32, 32)) });
        Assert.True((bool)good["ok"]!, good.ToJsonString());
        var bad = await c.CallAsync("notification.send", new JsonObject { ["title"] = "t", ["iconPngBase64"] = Convert.ToBase64String(new byte[200]) });
        Assert.Equal(ApiErrorCodes.InvalidParams, Code(bad));
        Assert.Contains("icon rejected", (string)bad["error"]!["message"]!);
    }

    [Fact]
    public async Task OversizedMessageIsRefusedAndConnectionClosed()
    {
        await RestartAsync(b => b.MaxMessageBytes = 4096);
        var (id, token) = await PairAsync(["send.notifications"]);
        await using var c = await AuthedAsync(id, token);
        var big = new JsonObject { ["version"] = 1, ["requestId"] = "big", ["method"] = "notification.send",
            ["params"] = new JsonObject { ["title"] = "t", ["body"] = new string('x', 10_000) } };
        await c.SendRawAsync(big.ToJsonString());
        var r = (await c.ReceiveAsync())!;
        Assert.Equal(ApiErrorCodes.MessageTooLarge, Code(r));
        Assert.True(await c.WaitClosedAsync());
    }

    [Fact]
    public async Task PerClientRateLimitApplies()
    {
        await RestartAsync(b => { b.RequestBurst = 3; b.RequestsPerSecond = 0.01; });
        var (id, token) = await PairAsync(["send.notifications"]);
        await using var c = await AuthedAsync(id, token);
        for (int i = 0; i < 3; i++) Assert.True((bool)(await c.CallAsync("runtime.health"))["ok"]!);
        var r = await c.CallAsync("runtime.health");
        Assert.Equal(ApiErrorCodes.RateLimited, Code(r));
        Assert.True((bool)r["error"]!["retryable"]!);
        // The budget is per client, not per connection.
        await using var c2 = await AuthedAsync(id, token);
        Assert.Equal(ApiErrorCodes.RateLimited, Code(await c2.CallAsync("runtime.health")));
    }

    // ---- notifications and events --------------------------------------------------------------

    [Fact]
    public async Task SubscribedReaderReceivesNotificationEvents()
    {
        var (rid, rtoken) = await PairAsync(["read.notifications"]);
        var (sid, stoken) = await PairAsync(["send.notifications"]);
        await using var reader = await AuthedAsync(rid, rtoken);
        var sub = await reader.CallAsync("events.subscribe", new JsonObject { ["families"] = Arr("notification") });
        Assert.True((bool)sub["ok"]!, sub.ToJsonString());

        await using var sender = await AuthedAsync(sid, stoken);
        var sent = await sender.CallAsync("notification.send", new JsonObject { ["title"] = "Build done", ["urgency"] = "high", ["dedupeKey"] = "b1" });
        Assert.Equal("accepted", (string)sent["result"]!["outcome"]!);
        var dup = await sender.CallAsync("notification.send", new JsonObject { ["title"] = "Build done", ["dedupeKey"] = "b1" });
        Assert.Equal("duplicate", (string)dup["result"]!["outcome"]!);

        JsonObject? shown = null;
        for (int i = 0; i < 5 && shown is null; i++)
        {
            var m = (await reader.ReceiveAsync())!;
            if ((string?)m["event"] == "notification.shown") shown = m;
        }
        Assert.NotNull(shown);
        Assert.Equal("Build done", (string)shown!["data"]!["title"]!);
        Assert.Equal(_server.SessionId, (string)shown["sessionId"]!);
        Assert.True((long)shown["sequence"]! > 0);

        var list = await reader.CallAsync("notification.list");
        var id = (string)list["result"]!["notifications"]![0]!["id"]!;
        Assert.True((bool)(await reader.CallAsync("notification.acknowledge", new JsonObject { ["id"] = id }))["ok"]!);
        Assert.Equal(0, _hub.UnreadCount);
        Assert.Equal(ApiErrorCodes.NotFound, Code(await reader.CallAsync("notification.acknowledge", new JsonObject { ["id"] = "nope" })));
        Assert.True((bool)(await reader.CallAsync("notification.clear"))["ok"]!);
        Assert.Empty(_hub.History);
    }

    [Fact]
    public void RegistryRejectsReservedAndDuplicateMethods()
    {
        Assert.Throws<ArgumentException>(() => _server.Register("auth.backdoor", "", (_, r, _) => Task.FromResult(ApiJson.Ok(r.RequestId))));
        Assert.Throws<ArgumentException>(() => _server.Register("noDot", "", (_, r, _) => Task.FromResult(ApiJson.Ok(r.RequestId))));
        Assert.Throws<InvalidOperationException>(() => _server.Register("notification.send", "send.notifications", (_, r, _) => Task.FromResult(ApiJson.Ok(r.RequestId))));
    }

    [Fact]
    public async Task LogsNeverContainTokensOrBodies()
    {
        var (id, token) = await PairAsync(["send.notifications"]);
        await using (var c = await AuthedAsync(id, token))
            await c.CallAsync("notification.send", new JsonObject { ["title"] = "t", ["body"] = "VERY-PRIVATE-BODY" });
        await using (var c = await ApiTestClient.ConnectAsync(Port))
            await c.CallAsync("auth.token", new JsonObject { ["clientId"] = id, ["token"] = "WRONG-TOKEN-VALUE" });
        lock (_log)
        {
            Assert.NotEmpty(_log);
            Assert.DoesNotContain(_log, l => l.Contains(token) || l.Contains("VERY-PRIVATE-BODY") || l.Contains("WRONG-TOKEN-VALUE"));
        }
    }
}
