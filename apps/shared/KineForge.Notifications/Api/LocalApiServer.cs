// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using KineForge.Spatial.Contracts;

namespace KineForge.Notifications.Api;

/// <summary>Authenticated loopback WebSocket API (SDK-05). Listens on 127.0.0.1 only, never on a port
/// that is already in use, and only when enabled. Every client pairs once (the user approves in the UI)
/// and then authenticates with its own token. Methods and event families are scope checked.</summary>
public sealed class LocalApiServer : ISpatialModule, IApiRegistry
{
    public const string ModuleId = "kineforge.localapi";
    public const string Path = "/kineforge/v1";
    private const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private readonly LocalApiOptions _o;
    private readonly ConcurrentDictionary<string, (string Scope, ApiHandler Handler)> _methods = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _families = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, Connection> _connections = new();
    private readonly ConcurrentDictionary<string, PairingRequest> _pairings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TokenBucket> _clientBuckets = new(StringComparer.Ordinal);
    private readonly object _authGate = new();
    private readonly object _stateGate = new();
    private TokenBucket _authFailures;
    private ApiClientStore? _store;
    private Socket? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private long _connSeq, _eventSeq;
    private long _startedMono;
    private Capability _capability = Capability.Disabled("not started");

    public LocalApiServer(LocalApiOptions options)
    {
        _o = options ?? throw new ArgumentNullException(nameof(options));
        _authFailures = new TokenBucket(_o.Time, _o.AuthFailureBurst, _o.AuthFailuresPerMinute / 60.0);
        SessionId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        Register("runtime.health", "", HealthAsync);
    }

    public string Id => ModuleId;
    /// <summary>Random per server instance; lets clients notice a restart.</summary>
    public string SessionId { get; }
    public Capability Capability { get { lock (_stateGate) return _capability; } }
    public event Action<Capability>? CapabilityChanged;
    /// <summary>The port actually bound, or null while not listening.</summary>
    public int? BoundPort { get; private set; }

    /// <summary>Raised when a client asks to pair. The UI must call ApprovePairing or DenyPairing.
    /// With no subscriber, pairing requests fail with "pairing_unavailable".</summary>
    public event Action<PairingRequest>? PairingRequested;
    /// <summary>Raised when a pairing is approved, denied, times out or its client disconnects.</summary>
    public event Action<PairingRequest>? PairingEnded;
    public IReadOnlyList<PairingRequest> PendingPairings => _pairings.Values.ToArray();
    public IReadOnlyList<PairedClient> Clients => _store?.Clients ?? [];

    // ---- lifecycle ---------------------------------------------------------------------------

    public Task StartAsync(CancellationToken ct)
    {
        if (_listener != null) return Task.CompletedTask;
        if (!_o.Enabled) { SetCapability(Capability.Disabled("the local API is off; turn it on in Spatial settings")); return Task.CompletedTask; }
        if (_o.Port is < 1 or > 65535 && !(_o.Port == 0 && _o.AllowEphemeralPort))
        { SetCapability(Capability.Failed($"port {_o.Port} is not valid (1-65535)")); return Task.CompletedTask; }

        try { _store = new ApiClientStore(_o.DataDirectory, _o.Protector, _o.Time); }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log($"client store could not be opened ({ex.GetType().Name})");
            SetCapability(Capability.Failed("the paired-client file could not be read; remove it to pair clients again"));
            return Task.CompletedTask;
        }

        if (_o.Port != 0 && PortHasListener(_o.Port))
        {
            Log($"port {_o.Port} is already in use; not starting");
            SetCapability(Capability.Unavailable($"port {_o.Port} is already in use by another program; choose another port"));
            return Task.CompletedTask;
        }
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
        try
        {
            s.Bind(new IPEndPoint(IPAddress.Loopback, _o.Port));
            s.Listen(32);
        }
        catch (SocketException ex)
        {
            s.Dispose();
            Log($"could not bind 127.0.0.1:{_o.Port} ({ex.SocketErrorCode})");
            SetCapability(ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied
                ? Capability.Unavailable($"port {_o.Port} is already in use by another program; choose another port")
                : Capability.Failed($"could not listen on 127.0.0.1:{_o.Port} ({ex.SocketErrorCode})"));
            return Task.CompletedTask;
        }
        _listener = s;
        BoundPort = ((IPEndPoint)s.LocalEndPoint!).Port;
        _startedMono = _o.Time.GetTimestamp();
        _cts = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        Log($"listening on 127.0.0.1:{BoundPort}");
        SetCapability(Capability.Available);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        var cts = _cts;
        if (cts is null) return;
        _cts = null;
        cts.Cancel();
        _listener?.Dispose();
        _listener = null;
        BoundPort = null;
        foreach (var p in _pairings.Values) p.Decision.TrySetResult(null);
        foreach (var c in _connections.Values) c.Abort();
        if (_acceptLoop != null) { try { await _acceptLoop.WaitAsync(ct).ConfigureAwait(false); } catch (Exception) { } }
        SetCapability(Capability.Disabled("stopped"));
        cts.Dispose();
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    private void SetCapability(Capability c)
    {
        lock (_stateGate) _capability = c;
        CapabilityChanged?.Invoke(c);
    }

    internal static bool PortHasListener(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);
        }
        catch (NetworkInformationException) { return false; }   // bind still fails if truly exclusive
    }

    // ---- pairing and clients -----------------------------------------------------------------

    /// <summary>Approves a pending pairing. <paramref name="grantedScopes"/> may narrow the request
    /// (null grants what was asked); it can never add scopes the client did not ask for.</summary>
    public bool ApprovePairing(string pairingId, IEnumerable<string>? grantedScopes = null)
    {
        if (!_pairings.TryGetValue(pairingId, out var p)) return false;
        var granted = (grantedScopes ?? p.RequestedScopes).Where(s => p.RequestedScopes.Contains(s)).Distinct().ToArray();
        return p.Decision.TrySetResult(granted);
    }

    public bool DenyPairing(string pairingId) =>
        _pairings.TryGetValue(pairingId, out var p) && p.Decision.TrySetResult(null);

    /// <summary>Revokes a client's token and closes its open connections.</summary>
    public bool RevokeClient(string clientId)
    {
        var removed = _store?.Revoke(clientId) ?? false;
        foreach (var c in _connections.Values.Where(c => c.Client?.ClientId == clientId)) c.Abort();
        _clientBuckets.TryRemove(clientId, out _);
        if (removed) Log($"client {clientId} revoked");
        return removed;
    }

    // ---- registry ----------------------------------------------------------------------------

    public void Register(string method, string scope, ApiHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (!ApiJson.IsValidMethod(method)) throw new ArgumentException($"invalid method name '{method}'");
        if (method.StartsWith("auth.", StringComparison.Ordinal) || method.StartsWith("events.", StringComparison.Ordinal))
            throw new ArgumentException($"'{method}' is reserved");
        if (scope.Length != 0 && !ApiJson.IsValidScope(scope)) throw new ArgumentException($"invalid scope '{scope}'");
        if (!_methods.TryAdd(method, (scope, handler))) throw new InvalidOperationException($"'{method}' is already registered");
    }

    /// <summary>Declares an event family ("notification" for "notification.*") and the scope a client
    /// needs to subscribe. Publish declares families implicitly.</summary>
    public void RegisterEventFamily(string family, string scope)
    {
        if (string.IsNullOrEmpty(family) || family.Contains('.') || !ApiJson.IsValidMethod(family + ".x"))
            throw new ArgumentException($"invalid event family '{family}'");
        if (scope.Length != 0 && !ApiJson.IsValidScope(scope)) throw new ArgumentException($"invalid scope '{scope}'");
        var existing = _families.GetOrAdd(family, scope);
        if (existing != scope) throw new InvalidOperationException($"family '{family}' already uses scope '{existing}'");
    }

    public void Publish(string eventName, string scope, JsonNode? data)
    {
        if (!ApiJson.IsValidMethod(eventName)) throw new ArgumentException($"invalid event name '{eventName}'");
        var family = eventName[..eventName.IndexOf('.')];
        RegisterEventFamily(family, scope);
        if (_connections.IsEmpty) return;
        var ev = new ApiEvent(ApiJson.Version, eventName, Interlocked.Increment(ref _eventSeq), _o.Time.GetUtcNow(), SessionId,
            data?.DeepClone());
        byte[]? bytes = null;
        foreach (var c in _connections.Values)
        {
            var client = c.Client;
            if (client is null || !c.IsSubscribed(family)) continue;
            if (scope.Length != 0 && !client.Scopes.Contains(scope)) continue;
            bytes ??= ApiJson.Serialize(ev);
            c.EnqueueEvent(bytes);
        }
    }

    // ---- connections -------------------------------------------------------------------------

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        var listener = _listener!;
        while (!ct.IsCancellationRequested)
        {
            Socket sock;
            try { sock = await listener.AcceptAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            if (_connections.Count >= _o.MaxConnections)
            {
                Log("connection refused: too many connections");
                sock.Dispose();
                continue;
            }
            var id = Interlocked.Increment(ref _connSeq);
            _ = Task.Run(() => RunConnectionAsync(id, sock, ct), CancellationToken.None);
        }
    }

    private async Task RunConnectionAsync(long id, Socket sock, CancellationToken serverCt)
    {
        sock.NoDelay = true;
        using var stream = new NetworkStream(sock, ownsSocket: true);
        WebSocket ws;
        try
        {
            using var hs = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
            hs.CancelAfter(_o.HandshakeTimeout);
            var ok = await HandshakeAsync(stream, hs.Token).ConfigureAwait(false);
            if (!ok) return;
            ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(30) });
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
        {
            return;
        }

        using var conn = new Connection(this, id, ws, serverCt);
        _connections[id] = conn;
        Log($"connection {id} opened");
        try { await conn.RunAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            _connections.TryRemove(id, out _);
            Log($"connection {id} closed");
        }
    }

    /// <summary>Reads the HTTP upgrade request and answers it. Refuses (and returns false) on anything
    /// that is not a well-formed WebSocket upgrade to <see cref="Path"/> addressed to this loopback port,
    /// or that carries a browser Origin that is not explicitly allowed.</summary>
    private async Task<bool> HandshakeAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[8192];
        int len = 0;
        while (true)
        {
            if (len == buf.Length) { await RespondAsync(stream, 431, "Request Header Fields Too Large", ct); return false; }
            int n = await stream.ReadAsync(buf.AsMemory(len, 1), ct).ConfigureAwait(false);
            if (n == 0) return false;
            len++;
            if (len >= 4 && buf[len - 4] == '\r' && buf[len - 3] == '\n' && buf[len - 2] == '\r' && buf[len - 1] == '\n') break;
        }
        var text = Encoding.ASCII.GetString(buf, 0, len);
        var lines = text.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3 || requestLine[0] != "GET" || requestLine[2] != "HTTP/1.1")
        { await RespondAsync(stream, 400, "Bad Request", ct); return false; }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) { await RespondAsync(stream, 400, "Bad Request", ct); return false; }
            var name = line[..colon].Trim();
            if (headers.ContainsKey(name)) { await RespondAsync(stream, 400, "Bad Request", ct); return false; }
            headers[name] = line[(colon + 1)..].Trim();
        }

        if (headers.TryGetValue("Origin", out var origin) &&
            !_o.AllowedOrigins.Any(a => string.Equals(a, origin, StringComparison.OrdinalIgnoreCase)))
        {
            Log("connection refused: browser origin not allowed");
            await RespondAsync(stream, 403, "Forbidden", ct);
            return false;
        }
        // DNS-rebinding defence: the Host must be this loopback endpoint.
        var port = BoundPort ?? _o.Port;
        if (!headers.TryGetValue("Host", out var host) ||
            !(host.Equals($"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase) || host.Equals($"localhost:{port}", StringComparison.OrdinalIgnoreCase)))
        { await RespondAsync(stream, 403, "Forbidden", ct); return false; }

        if (requestLine[1] != Path) { await RespondAsync(stream, 404, "Not Found", ct); return false; }
        if (!headers.TryGetValue("Upgrade", out var up) || !up.Equals("websocket", StringComparison.OrdinalIgnoreCase) ||
            !headers.TryGetValue("Connection", out var connHdr) ||
            !connHdr.Split(',').Any(t => t.Trim().Equals("Upgrade", StringComparison.OrdinalIgnoreCase)))
        { await RespondAsync(stream, 426, "Upgrade Required", ct); return false; }
        if (!headers.TryGetValue("Sec-WebSocket-Version", out var ver) || ver != "13")
        { await RespondAsync(stream, 426, "Upgrade Required", ct, "Sec-WebSocket-Version: 13\r\n"); return false; }
        if (!headers.TryGetValue("Sec-WebSocket-Key", out var key) || !IsValidKey(key))
        { await RespondAsync(stream, 400, "Bad Request", ct); return false; }

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + WsGuid)));
        var resp = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                   $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(resp), ct).ConfigureAwait(false);
        return true;
    }

    private static bool IsValidKey(string key)
    {
        var b = new byte[24];
        return Convert.TryFromBase64String(key, b, out var n) && n == 16;
    }

    private static async Task RespondAsync(NetworkStream s, int code, string reason, CancellationToken ct, string extra = "")
    {
        var r = $"HTTP/1.1 {code} {reason}\r\nConnection: close\r\nContent-Length: 0\r\n{extra}\r\n";
        try { await s.WriteAsync(Encoding.ASCII.GetBytes(r), ct).ConfigureAwait(false); } catch (IOException) { }
    }

    // ---- dispatch ----------------------------------------------------------------------------

    private Task<ApiResponse> HealthAsync(ApiClient client, ApiRequest req, CancellationToken ct)
    {
        var result = new JsonObject
        {
            ["apiVersion"] = ApiJson.Version,
            ["sessionId"] = SessionId,
            ["uptimeSeconds"] = Math.Round(_o.Time.GetElapsedTime(_startedMono).TotalSeconds, 3),
            ["clientId"] = client.ClientId,
            ["scopes"] = new JsonArray(client.Scopes.Order(StringComparer.Ordinal).Select(s => (JsonNode)s).ToArray()),
        };
        return Task.FromResult(ApiJson.Ok(req.RequestId, result));
    }

    private bool TakeClientBudget(string clientId)
    {
        var b = _clientBuckets.GetOrAdd(clientId, _ => new TokenBucket(_o.Time, _o.RequestBurst, _o.RequestsPerSecond));
        lock (b) return b.TryTake();
    }

    private void Log(string message) => _o.Log?.Invoke("[localapi] " + message);

    /// <summary>One WebSocket connection: a receive loop handling requests in order, and a writer
    /// draining a bounded queue.</summary>
    private sealed class Connection : IDisposable
    {
        private readonly LocalApiServer _s;
        private readonly long _id;
        private readonly WebSocket _ws;
        private readonly CancellationTokenSource _cts;
        private readonly Channel<byte[]> _out;
        private readonly HashSet<string> _subs = new(StringComparer.Ordinal);
        private long _dropped;
        private volatile ApiClient? _client;
        private volatile bool _pairing;
        private Task _writer = Task.CompletedTask;
        // How the writer closes the connection once the queue is drained (set by CloseAsync).
        private WebSocketCloseStatus _closeStatus = WebSocketCloseStatus.NormalClosure;
        private string _closeReason = "bye";

        public Connection(LocalApiServer s, long id, WebSocket ws, CancellationToken serverCt)
        {
            _s = s;
            _id = id;
            _ws = ws;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
            _out = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(Math.Max(1, s._o.SendQueueCapacity))
            { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
        }

        public ApiClient? Client => _client;
        public bool IsSubscribed(string family) { lock (_subs) return _subs.Contains(family); }

        public void Abort()
        {
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            _ws.Abort();
        }

        public void EnqueueEvent(byte[] bytes)
        {
            if (!_out.Writer.TryWrite(bytes)) Interlocked.Increment(ref _dropped);
        }

        private bool EnqueueResponse(ApiResponse r)
        {
            if (_out.Writer.TryWrite(ApiJson.Serialize(r))) return true;
            _s.Log($"connection {_id}: send queue full, closing");
            Abort();
            return false;
        }

        public async Task RunAsync()
        {
            var ct = _cts.Token;
            var writer = _writer = Task.Run(() => WriteLoopAsync(ct), CancellationToken.None);
            _ = Task.Delay(_s._o.AuthTimeout, _s._o.Time, ct).ContinueWith(_ =>
            {
                if (_client is null && !_pairing && !ct.IsCancellationRequested)
                {
                    _s.Log($"connection {_id}: no authentication in time");
                    Abort();
                }
            }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            try { await ReceiveLoopAsync(ct).ConfigureAwait(false); }
            finally
            {
                _out.Writer.TryComplete();
                try { await writer.ConfigureAwait(false); } catch (Exception) { }
            }
        }

        private async Task WriteLoopAsync(CancellationToken ct)
        {
            try
            {
                await foreach (var msg in _out.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    await _ws.SendAsync(msg, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                    var dropped = Interlocked.Exchange(ref _dropped, 0);
                    if (dropped > 0)
                    {
                        var ev = new ApiEvent(ApiJson.Version, "events.overflow", Interlocked.Increment(ref _s._eventSeq),
                            _s._o.Time.GetUtcNow(), _s.SessionId, new JsonObject { ["dropped"] = dropped });
                        await _ws.SendAsync(ApiJson.Serialize(ev), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                    }
                }
                if (_ws.State == WebSocketState.Open || _ws.State == WebSocketState.CloseReceived)
                    await _ws.CloseOutputAsync(_closeStatus, _closeReason, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException) { }
        }

        private async Task CloseAsync(WebSocketCloseStatus status, string reason)
        {
            // The writer sends what is queued (the error response) and then closes with this status.
            // Waiting for the queue to be empty is not enough: the last message may still be in
            // SendAsync, and a close sent alongside it would fail and lose the response.
            _closeStatus = status;
            _closeReason = reason;
            _out.Writer.TryComplete();
            try { await _writer.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception) { Abort(); }
        }

        private async Task ReceiveLoopAsync(CancellationToken ct)
        {
            var max = _s._o.MaxMessageBytes;
            var buf = new byte[Math.Min(max, 64 * 1024)];
            while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                int len = 0;
                ValueWebSocketReceiveResult r = default;
                bool tooLarge = false;
                do
                {
                    if (len == buf.Length)
                    {
                        if (buf.Length >= max) { tooLarge = true; break; }
                        Array.Resize(ref buf, Math.Min(max, buf.Length * 2));
                    }
                    r = await _ws.ReceiveAsync(buf.AsMemory(len), ct).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseAsync(WebSocketCloseStatus.NormalClosure, "bye").ConfigureAwait(false);
                        return;
                    }
                    len += r.Count;
                } while (!r.EndOfMessage);

                if (tooLarge)
                {
                    EnqueueResponse(ApiJson.Fail("", ApiErrorCodes.MessageTooLarge, $"messages are limited to {max} bytes"));
                    await CloseAsync(WebSocketCloseStatus.MessageTooBig, "message too large").ConfigureAwait(false);
                    return;
                }
                if (r.MessageType != WebSocketMessageType.Text)
                {
                    EnqueueResponse(ApiJson.Fail("", ApiErrorCodes.MalformedRequest, "only text messages are accepted"));
                    continue;
                }
                if (!await HandleMessageAsync(buf.AsMemory(0, len), ct).ConfigureAwait(false)) return;
                if (buf.Length > 64 * 1024) buf = new byte[64 * 1024];   // don't keep a large buffer around
            }
        }

        /// <returns>false when the connection must close.</returns>
        private async Task<bool> HandleMessageAsync(ReadOnlyMemory<byte> msg, CancellationToken ct)
        {
            if (!ApiJson.TryParseRequest(msg.Span, out var req, out var err, out var rid))
            {
                // Before authentication a garbage message ends the connection.
                if (!EnqueueResponse(new ApiResponse(ApiJson.Version, rid, false, null, err))) return false;
                if (_client is null) { await CloseAsync(WebSocketCloseStatus.PolicyViolation, "malformed").ConfigureAwait(false); return false; }
                return true;
            }
            var request = req!;

            var client = _client;
            if (client is null)
                return await HandleUnauthenticatedAsync(request, ct).ConfigureAwait(false);

            if (_s._store is null || !_s._store.Contains(client.ClientId))
            {
                EnqueueResponse(ApiJson.Fail(request.RequestId, ApiErrorCodes.Unauthenticated, "client was revoked"));
                await CloseAsync(WebSocketCloseStatus.PolicyViolation, "revoked").ConfigureAwait(false);
                return false;
            }
            if (!_s.TakeClientBudget(client.ClientId))
                return EnqueueResponse(ApiJson.Fail(request.RequestId, ApiErrorCodes.RateLimited, "too many requests", retryable: true));

            ApiResponse resp;
            switch (request.Method)
            {
                case "auth.pair":
                case "auth.token":
                    resp = ApiJson.Fail(request.RequestId, ApiErrorCodes.Forbidden, "already authenticated");
                    break;
                case "events.subscribe":
                case "events.unsubscribe":
                    resp = Subscribe(client, request, request.Method == "events.subscribe");
                    break;
                default:
                    if (!_s._methods.TryGetValue(request.Method, out var m))
                        resp = ApiJson.Fail(request.RequestId, ApiErrorCodes.UnknownMethod, $"unknown method '{request.Method}'");
                    else if (m.Scope.Length != 0 && !client.Scopes.Contains(m.Scope))
                        resp = ApiJson.Fail(request.RequestId, ApiErrorCodes.Forbidden, $"'{request.Method}' needs scope '{m.Scope}'");
                    else
                        resp = await InvokeAsync(m.Handler, client, request, ct).ConfigureAwait(false);
                    break;
            }
            if (resp.Error is { } e && e.Code != ApiErrorCodes.RateLimited)
                _s.Log($"connection {_id}: {request.Method} -> {e.Code}");
            return EnqueueResponse(resp);
        }

        private async Task<ApiResponse> InvokeAsync(ApiHandler h, ApiClient client, ApiRequest request, CancellationToken ct)
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(_s._o.HandlerTimeout);
            try
            {
                var r = await h(client, request, t.Token).ConfigureAwait(false);
                if (r is null) return ApiJson.Fail(request.RequestId, ApiErrorCodes.Internal, "handler returned nothing");
                if (r.Result is not null && !ApiJson.ContainsOnlyFiniteNumbers(r.Result))
                    return ApiJson.Fail(request.RequestId, ApiErrorCodes.Internal, "handler produced a non-finite number");
                return r with { Version = ApiJson.Version, RequestId = request.RequestId };
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return ApiJson.Fail(request.RequestId, ApiErrorCodes.Unavailable, "the request timed out", retryable: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _s.Log($"connection {_id}: handler for {request.Method} threw {ex.GetType().Name}");
                return ApiJson.Fail(request.RequestId, ApiErrorCodes.Internal, "internal error");
            }
        }

        private ApiResponse Subscribe(ApiClient client, ApiRequest req, bool subscribe)
        {
            if (req.Params?["families"] is not JsonArray arr || arr.Count == 0 || arr.Count > 32)
                return ApiJson.Fail(req.RequestId, ApiErrorCodes.InvalidParams, "'families' must be a non-empty array of family names");
            var families = new List<string>();
            foreach (var n in arr)
            {
                if (n is not JsonValue v || !v.TryGetValue<string>(out var f) || f.Length > 64)
                    return ApiJson.Fail(req.RequestId, ApiErrorCodes.InvalidParams, "family names must be strings");
                if (subscribe)
                {
                    if (!_s._families.TryGetValue(f, out var scope))
                        return ApiJson.Fail(req.RequestId, ApiErrorCodes.UnknownEventFamily, $"unknown event family '{f}'");
                    if (scope.Length != 0 && !client.Scopes.Contains(scope))
                        return ApiJson.Fail(req.RequestId, ApiErrorCodes.Forbidden, $"family '{f}' needs scope '{scope}'");
                }
                families.Add(f);
            }
            string[] now;
            lock (_subs)
            {
                foreach (var f in families) { if (subscribe) _subs.Add(f); else _subs.Remove(f); }
                now = _subs.Order(StringComparer.Ordinal).ToArray();
            }
            return ApiJson.Ok(req.RequestId, new JsonObject { ["subscribed"] = new JsonArray(now.Select(x => (JsonNode)x).ToArray()) });
        }

        private async Task<bool> HandleUnauthenticatedAsync(ApiRequest req, CancellationToken ct)
        {
            switch (req.Method)
            {
                case "auth.token":
                {
                    if (!ApiJson.TryGetString(req.Params, "clientId", true, 64, out var id, out _) ||
                        !ApiJson.TryGetString(req.Params, "token", true, 128, out var token, out _))
                    {
                        EnqueueResponse(ApiJson.Fail(req.RequestId, ApiErrorCodes.InvalidParams, "'clientId' and 'token' are required"));
                        await CloseAsync(WebSocketCloseStatus.PolicyViolation, "auth failed").ConfigureAwait(false);
                        return false;
                    }
                    ApiClient? c = null;
                    bool throttled = false;
                    lock (_s._authGate)
                    {
                        c = _s._store?.Verify(id!, token!);
                        if (c is null) throttled = !_s._authFailures.TryTake();
                    }
                    if (c is null)
                    {
                        _s.Log($"connection {_id}: authentication failed");
                        EnqueueResponse(ApiJson.Fail(req.RequestId, ApiErrorCodes.AuthFailed,
                            throttled ? "too many failed attempts; wait a minute" : "unknown client or wrong token", retryable: throttled));
                        await CloseAsync(WebSocketCloseStatus.PolicyViolation, "auth failed").ConfigureAwait(false);
                        return false;
                    }
                    _client = c;
                    _s.Log($"connection {_id}: client {c.ClientId} authenticated");
                    return EnqueueResponse(ApiJson.Ok(req.RequestId, ClientInfo(c)));
                }
                case "auth.pair":
                    return await PairAsync(req, ct).ConfigureAwait(false);
                default:
                    EnqueueResponse(ApiJson.Fail(req.RequestId, ApiErrorCodes.Unauthenticated, "authenticate with auth.token or auth.pair first"));
                    await CloseAsync(WebSocketCloseStatus.PolicyViolation, "unauthenticated").ConfigureAwait(false);
                    return false;
            }
        }

        private static JsonObject ClientInfo(ApiClient c) => new()
        {
            ["clientId"] = c.ClientId,
            ["name"] = c.Name,
            ["scopes"] = new JsonArray(c.Scopes.Order(StringComparer.Ordinal).Select(s => (JsonNode)s).ToArray()),
        };

        private async Task<bool> PairAsync(ApiRequest req, CancellationToken ct)
        {
            async Task<bool> Fail(string code, string message)
            {
                EnqueueResponse(ApiJson.Fail(req.RequestId, code, message));
                await CloseAsync(WebSocketCloseStatus.PolicyViolation, code).ConfigureAwait(false);
                return false;
            }

            if (!ApiJson.TryGetString(req.Params, "name", true, 64, out var name, out var nameErr) ||
                string.IsNullOrWhiteSpace(name) || NotificationHub.HasControlChars(name!, false))
                return await Fail(ApiErrorCodes.InvalidParams, nameErr ?? "'name' must be 1..64 printable characters");
            if (req.Params?["scopes"] is not JsonArray arr || arr.Count == 0 || arr.Count > 16)
                return await Fail(ApiErrorCodes.InvalidParams, "'scopes' must be an array of 1..16 scope names");
            var scopes = new List<string>();
            foreach (var n in arr)
            {
                if (n is not JsonValue v || !v.TryGetValue<string>(out var s) || !ApiJson.IsValidScope(s))
                    return await Fail(ApiErrorCodes.InvalidParams, "scope names look like \"send.notifications\"");
                if (!scopes.Contains(s)) scopes.Add(s);
            }
            if (_s.PairingRequested is null)
                return await Fail(ApiErrorCodes.PairingUnavailable, "pairing is not available right now; open KineForge Spatial settings");
            if (_s._pairings.Count >= _s._o.MaxPendingPairings)
                return await Fail(ApiErrorCodes.PairingUnavailable, "too many pairing requests are waiting");

            var p = new PairingRequest(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), name!.Trim(), scopes, _s._o.Time.GetUtcNow());
            _s._pairings[p.Id] = p;
            _pairing = true;
            IReadOnlyList<string>? granted;
            try
            {
                _s.Log($"connection {_id}: pairing requested");
                try { _s.PairingRequested?.Invoke(p); }
                catch (Exception ex) { _s.Log($"pairing UI callback threw {ex.GetType().Name}"); }
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(_s._o.PairingTimeout);
                try { granted = await p.Decision.Task.WaitAsync(t.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    p.Decision.TrySetResult(null);
                    return await Fail(ApiErrorCodes.PairingTimeout, "the pairing was not approved in time");
                }
            }
            finally
            {
                _s._pairings.TryRemove(p.Id, out _);
                _pairing = false;
                try { _s.PairingEnded?.Invoke(p); } catch (Exception) { }
            }
            if (granted is null || granted.Count == 0)
            {
                _s.Log($"connection {_id}: pairing denied");
                return await Fail(ApiErrorCodes.PairingDenied, "the user denied the pairing");
            }
            if (_s._store is null) return await Fail(ApiErrorCodes.Unavailable, "server is stopping");
            ApiClient c;
            string token;
            try { (c, token) = _s._store.Add(p.ClientName, granted); }
            catch (InvalidOperationException ex) { return await Fail(ApiErrorCodes.PairingUnavailable, ex.Message); }
            _client = c;
            _s.Log($"connection {_id}: paired as client {c.ClientId}");
            var info = ClientInfo(c);
            info["token"] = token;
            return EnqueueResponse(ApiJson.Ok(req.RequestId, info));
        }

        public void Dispose() => _cts.Dispose();
    }
}
