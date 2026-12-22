// SPDX-License-Identifier: Apache-2.0
// KineForge Spatial VRChat module: IVrchatOsc (VRC-01..04, 06, 07). See docs/spatial/vrchat.md.
//  - Finds OSC receivers through OSCQuery (mDNS/DNS-SD + HTTP HOST_INFO). An endpoint is VRChat
//    only when its OSCQuery HOST_INFO says so; a port number never decides it.
//  - Sends only /chatbox/input, /chatbox/typing and /avatar/parameters/* (OutboundPolicy);
//    never /tracking/..., which the KineForge engine owns.
//  - Opens no listener unless the user turns on receiving; then it listens on loopback ports the
//    OS picks (never UDP 9001) and advertises them through OSCQuery so VRChat can find them.
using System.Net;
using KineForge.Spatial.Contracts;
using KineForge.Vrchat.Chatbox;
using KineForge.Vrchat.Inspector;
using KineForge.Vrchat.Mdns;
using KineForge.Vrchat.Osc;
using KineForge.Vrchat.OscQuery;
using KineForge.Vrchat.Parameters;

namespace KineForge.Vrchat;

public sealed class VrchatOscModule : IVrchatOsc
{
    static readonly TimeSpan HostInfoCacheTime = TimeSpan.FromSeconds(30);
    static readonly TimeSpan AvatarPollInterval = TimeSpan.FromSeconds(10);
    static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(50);

    readonly object _gate = new();
    readonly TimeProvider _time;
    readonly IOscSender _sender;
    readonly OscQueryClient? _query;
    readonly MdnsDiscovery? _mdns;
    readonly ChatboxGate _chatbox;
    readonly ParameterPublisher _publisher;
    readonly OscLogRing _log = new();
    readonly Dictionary<string, float?> _latest = new(StringComparer.Ordinal);
    readonly Dictionary<(string Address, int Port), (OscQueryHostInfo? Info, long At)> _hostInfo = [];
    readonly SemaphoreSlim _refreshLock = new(1, 1);
    readonly string _instanceLabel = "KineForge-" + Convert.ToHexString(Guid.NewGuid().ToByteArray(), 0, 3);

    sealed record EndpointEntry(OscEndpoint Endpoint, string? QueryHost);

    IReadOnlyList<EndpointEntry> _discovered = [];
    EndpointEntry? _manual;
    EndpointEntry? _target;
    IReadOnlyDictionary<string, AvatarParameterType> _avatarParameters = new Dictionary<string, AvatarParameterType>();
    bool _avatarParametersKnown;
    string? _avatarProblem;
    Capability _capability = Capability.Disabled("The VRChat module is not started.");
    CancellationTokenSource? _cts;
    Task? _loop;
    bool _receiveEnabled;
    OscUdpReceiver? _receiver;
    OscQueryServer? _server;
    Capability _receiveCapability = Capability.Disabled("Receiving from VRChat is off.");

    /// <summary>Production instance: real UDP, HTTP and mDNS.</summary>
    public VrchatOscModule() : this(TimeProvider.System, new UdpOscSender(), new OscQueryClient(), new MdnsDiscovery(TimeProvider.System)) { }

    /// <summary>For tests: discovery and the OSCQuery client may be left out.</summary>
    internal VrchatOscModule(TimeProvider time, IOscSender sender, OscQueryClient? query, MdnsDiscovery? mdns)
    {
        _time = time;
        _sender = sender;
        _query = query;
        _mdns = mdns;
        _chatbox = new ChatboxGate(time);
        _publisher = new ParameterPublisher(time);
        if (_mdns is not null) _mdns.ServicesChanged += () => _ = RefreshEndpointsAsync(CancellationToken.None);
    }

    public string Id => "vrchat";

    public Capability Capability { get { lock (_gate) return _capability; } }
    public event Action<Capability>? CapabilityChanged;
    public event Action? EndpointsChanged;
    /// <summary>Raised when the avatar parameter list or mapping statuses change.</summary>
    public event Action? AvatarParametersChanged;

    // ---------------- lifecycle ----------------

    public Task StartAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_cts is not null) return Task.CompletedTask;
            _cts = new CancellationTokenSource();
        }
        try { _mdns?.Start(); }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or InvalidOperationException)
        {
            // Discovery is unavailable; the manual target still works.
            lock (_gate) _avatarProblem = $"OSCQuery discovery could not start: {e.Message}";
        }
        var token = _cts.Token;
        _loop = Task.Run(() => BackgroundLoopAsync(token));
        if (_receiveEnabled) StartReceiving();
        UpdateCapability();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        CancellationTokenSource? cts;
        lock (_gate) { cts = _cts; _cts = null; }
        if (cts is null) return;
        cts.Cancel();
        StopReceiving();
        _mdns?.Dispose();
        if (_loop is not null) { try { await _loop.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); } catch { } }
        cts.Dispose();
        lock (_gate)
        {
            _discovered = [];
            _target = _manual;
            _capability = Capability.Disabled("The VRChat module is stopped.");
        }
        CapabilityChanged?.Invoke(Capability);
        EndpointsChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _sender.Dispose();
        _query?.Dispose();
        _refreshLock.Dispose();
    }

    bool Started { get { lock (_gate) return _cts is not null; } }

    async Task BackgroundLoopAsync(CancellationToken ct)
    {
        long lastPoll = 0;
        bool polledOnce = false;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(FlushInterval, _time, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            await SendAllAsync(_publisher.Flush(), ct).ConfigureAwait(false);
            if (!polledOnce || _time.GetElapsedTime(lastPoll) >= AvatarPollInterval)
            {
                polledOnce = true;
                lastPoll = _time.GetTimestamp();
                if (_mdns is not null) await RefreshEndpointsAsync(ct).ConfigureAwait(false);
                await RefreshAvatarParametersAsync(avatarChanged: false, ct).ConfigureAwait(false);
            }
        }
    }

    // ---------------- endpoints ----------------

    public IReadOnlyList<OscEndpoint> Endpoints
    {
        get
        {
            lock (_gate)
            {
                var list = _discovered.Select(e => e.Endpoint).ToList();
                if (_manual is not null) list.Add(_manual.Endpoint);
                return list;
            }
        }
    }

    public OscEndpoint? Target { get { lock (_gate) return _target?.Endpoint; } }

    /// <summary>The instance name KineForge advertises when receiving is on.</summary>
    public string AdvertisedName => _instanceLabel;

    public void SetManualTarget(string host, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        host = host.Trim();
        if (!IPAddress.TryParse(host, out _) && Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new ArgumentException($"'{host}' is not a host name or IP address.", nameof(host));
        // A manual endpoint is never assumed to be VRChat: nothing confirmed it through OSCQuery.
        lock (_gate) _manual = new EndpointEntry(new OscEndpoint($"Manual ({host}:{port})", host, port, null, false, false), null);
        SelectTarget();
    }

    /// <summary>Removes the manual target; the discovered VRChat client (if any) becomes the target.</summary>
    public void ClearManualTarget()
    {
        lock (_gate) _manual = null;
        SelectTarget();
    }

    void SelectTarget()
    {
        bool changed;
        lock (_gate)
        {
            var next = _manual ?? _discovered.FirstOrDefault(e => e.Endpoint.IsVrchatClient);
            changed = !Equals(next, _target);
            _target = next;
        }
        if (changed)
        {
            _publisher.ResetSent();
            _ = RefreshAvatarParametersAsync(avatarChanged: true, CancellationToken.None);
            RepublishLatest();
        }
        EndpointsChanged?.Invoke();
        UpdateCapability();
    }

    async Task RefreshEndpointsAsync(CancellationToken ct)
    {
        if (_mdns is null || !await _refreshLock.WaitAsync(0, ct).ConfigureAwait(false)) return;
        try
        {
            var services = _mdns.Services;
            var entries = new List<EndpointEntry>();
            var oscByInstance = services.Where(s => s.ServiceType == MdnsDiscovery.OscService)
                .GroupBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var paired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in services.Where(s => s.ServiceType == MdnsDiscovery.OscJsonService))
            {
                string queryHost = s.Address.ToString();
                var info = await GetHostInfoCachedAsync(queryHost, s.Port, ct).ConfigureAwait(false);
                oscByInstance.TryGetValue(s.DisplayName, out var osc);
                paired.Add(s.DisplayName);
                if (info is not null && !info.IsUdp) continue; // we only send UDP
                string host = info?.OscIp is { Length: > 0 } ip && ip != "0.0.0.0" ? ip : osc?.Address.ToString() ?? queryHost;
                int? port = info?.OscPort ?? osc?.Port;
                if (port is null) continue; // nowhere to send
                bool isVrchat = info?.IsVrchatClient == true;
                entries.Add(new EndpointEntry(new OscEndpoint(info?.Name ?? s.DisplayName, host, port.Value, s.Port, true, isVrchat), queryHost));
            }
            foreach (var (name, osc) in oscByInstance)
            {
                if (paired.Contains(name)) continue;
                // An OSC service without OSCQuery: listed, but never treated as VRChat.
                entries.Add(new EndpointEntry(new OscEndpoint(name, osc.Address.ToString(), osc.Port, null, true, false), null));
            }
            bool changed;
            lock (_gate)
            {
                changed = !entries.SequenceEqual(_discovered);
                _discovered = entries;
            }
            if (changed) SelectTarget();
        }
        finally { _refreshLock.Release(); }
    }

    async Task<OscQueryHostInfo?> GetHostInfoCachedAsync(string host, int port, CancellationToken ct)
    {
        if (_query is null) return null;
        lock (_gate)
            if (_hostInfo.TryGetValue((host, port), out var c) && _time.GetElapsedTime(c.At) < HostInfoCacheTime) return c.Info;
        OscQueryHostInfo? info = null;
        try { info = await _query.GetHostInfoAsync(host, port, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or FormatException or System.Text.Json.JsonException) { }
        lock (_gate) _hostInfo[(host, port)] = (info, _time.GetTimestamp());
        return info;
    }

    // ---------------- avatar parameters ----------------

    public IReadOnlyDictionary<string, AvatarParameterType> AvatarParameters { get { lock (_gate) return _avatarParameters; } }

    /// <summary>True when <see cref="AvatarParameters"/> came from VRChat's OSCQuery; false when unknown.</summary>
    public bool AvatarParametersKnown { get { lock (_gate) return _avatarParametersKnown; } }

    /// <summary>Why avatar parameters are not known, or null.</summary>
    public string? AvatarParametersProblem { get { lock (_gate) return _avatarProblem; } }

    public IReadOnlyList<AvatarParameterMapping> Mappings
    {
        get => _publisher.Mappings;
        set { _publisher.Mappings = value; RepublishLatest(); AvatarParametersChanged?.Invoke(); }
    }

    /// <summary>Per mapping: whether it is sent and, when skipped, why.</summary>
    public IReadOnlyList<MappingStatus> MappingStatuses => _publisher.Statuses;

    async Task RefreshAvatarParametersAsync(bool avatarChanged, CancellationToken ct)
    {
        EndpointEntry? target;
        lock (_gate) target = _target;
        Dictionary<string, AvatarParameterType>? found = null;
        string? problem = null;
        if (target is null) problem = "No VRChat client found.";
        else if (!target.Endpoint.IsVrchatClient || target.Endpoint.QueryPort is null || target.QueryHost is null)
            problem = "The target was not identified as VRChat through OSCQuery, so its avatar parameters cannot be read.";
        else if (_query is null) problem = "OSCQuery is not available.";
        else
        {
            try { found = await _query.GetAvatarParametersAsync(target.QueryHost, target.Endpoint.QueryPort.Value, ct).ConfigureAwait(false); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or FormatException or System.Text.Json.JsonException)
            { problem = $"Reading avatar parameters from VRChat failed: {e.Message}"; }
        }
        bool changed;
        lock (_gate)
        {
            var old = _avatarParametersKnown ? _avatarParameters : null;
            changed = (found is null) != (old is null) || (found is not null && old is not null && !SameParameters(found, old));
            _avatarParameters = found ?? new Dictionary<string, AvatarParameterType>();
            _avatarParametersKnown = found is not null;
            _avatarProblem = problem;
        }
        if (changed || avatarChanged)
        {
            _publisher.SetAvatarParameters(found, avatarChanged || changed);
            RepublishLatest();
            AvatarParametersChanged?.Invoke();
        }
    }

    static bool SameParameters(IReadOnlyDictionary<string, AvatarParameterType> a, IReadOnlyDictionary<string, AvatarParameterType> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var t) && t == kv.Value);

    /// <summary>For tests and for hosts that already know the parameters: sets them as if read from OSCQuery.</summary>
    internal void SetAvatarParametersForTest(IReadOnlyDictionary<string, AvatarParameterType>? parameters)
    {
        lock (_gate) { _avatarParameters = parameters ?? new Dictionary<string, AvatarParameterType>(); _avatarParametersKnown = parameters is not null; }
        _publisher.SetAvatarParameters(parameters, avatarChanged: true);
    }

    public void Publish(string source, float? value)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate) _latest[source] = value;
        if (!Started || Target is null) return; // remembered; sent when a target appears
        var messages = _publisher.Publish(source, value);
        if (messages.Count > 0) _ = SendAllAsync(messages, CancellationToken.None);
    }

    void RepublishLatest()
    {
        if (!Started || Target is null) return;
        KeyValuePair<string, float?>[] latest;
        lock (_gate) latest = _latest.ToArray();
        var messages = new List<OscMessage>();
        foreach (var (source, value) in latest) messages.AddRange(_publisher.Publish(source, value));
        if (messages.Count > 0) _ = SendAllAsync(messages, CancellationToken.None);
    }

    async Task SendAllAsync(List<OscMessage> messages, CancellationToken ct)
    {
        foreach (var m in messages)
        {
            var r = await SendAsync(m, ct).ConfigureAwait(false);
            if (!r.Succeeded) { _publisher.ResetSent(); break; } // try again on the next change
        }
    }

    // ---------------- chatbox ----------------

    public ChatboxLimits ChatboxLimits => _chatbox.Limits;

    public async Task<CommandResult> SendChatboxAsync(string text, bool playSound, CancellationToken ct = default)
    {
        if (_chatbox.CheckText(text) is { } bad) return bad;
        if (Target is null || !Started) return CommandResult.Unavailable("No OSC target: VRChat was not found and no manual target is set.");
        lock (_chatbox)
        {
            if (_chatbox.CheckRate() is { } limited) return limited;
            _chatbox.MarkSent(); // reserve the slot before sending so concurrent calls cannot both pass
        }
        // s = text, b = true: send immediately (no keyboard), n = play the notification sound.
        return await SendAsync(new OscMessage(OutboundPolicy.ChatboxInput, OscArgument.String(text), OscArgument.Bool(true), OscArgument.Bool(playSound)), ct).ConfigureAwait(false);
    }

    public async Task<CommandResult> SetChatboxTypingAsync(bool typing, CancellationToken ct = default)
    {
        if (Target is null || !Started) return CommandResult.Unavailable("No OSC target: VRChat was not found and no manual target is set.");
        lock (_chatbox)
        {
            if (_chatbox.CheckTypingRate() is { } limited) return limited;
            _chatbox.MarkTyping();
        }
        return await SendAsync(new OscMessage(OutboundPolicy.ChatboxTyping, OscArgument.Bool(typing)), ct).ConfigureAwait(false);
    }

    // ---------------- sending and inspector ----------------

    internal async Task<CommandResult> SendAsync(OscMessage message, CancellationToken ct)
    {
        if (!OutboundPolicy.IsAllowed(message.Address, out var reason)) return CommandResult.Denied(reason!);
        var target = Target;
        if (target is null) return CommandResult.Unavailable("No OSC target.");
        byte[] packet;
        try { packet = OscCodec.Encode(message); }
        catch (ArgumentException e) { return CommandResult.Denied(e.Message); }
        try
        {
            await _sender.SendAsync(packet, target.Host, target.OscPort, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            return CommandResult.Failed($"Sending to {target.Host}:{target.OscPort} failed: {e.Message}");
        }
        _log.Add(new OscLogEntry(MonoTime.Now, OscDirection.Outbound, message.Address, OscLogRing.Describe(message), $"{target.Host}:{target.OscPort}"));
        return CommandResult.Ok;
    }

    public IReadOnlyList<OscLogEntry> Log => _log.Snapshot();
    public int LogCapacity => _log.Capacity;

    public bool InspectorEnabled
    {
        get => _log.Enabled;
        set => _log.Enabled = value;
    }

    // ---------------- receiving (opt-in) ----------------

    /// <summary>Off by default. When on, KineForge opens a loopback UDP port and a loopback OSCQuery
    /// HTTP port (both chosen by the OS) and advertises them over mDNS, so VRChat sends avatar
    /// changes and parameter values to KineForge. Never uses UDP 9001.</summary>
    public bool ReceiveEnabled
    {
        get { lock (_gate) return _receiveEnabled; }
        set
        {
            lock (_gate) { if (_receiveEnabled == value) return; _receiveEnabled = value; }
            if (value && Started) StartReceiving();
            if (!value) StopReceiving();
        }
    }

    public Capability ReceiveCapability { get { lock (_gate) return _receiveCapability; } }

    /// <summary>UDP port VRChat is told to send to, while receiving is on.</summary>
    public int? ReceivePort => _receiver?.Port;
    public int? OscQueryPort => _server?.Port;

    void StartReceiving()
    {
        if (_receiver is not null) return;
        Capability cap;
        try
        {
            _receiver = new OscUdpReceiver(IPAddress.Loopback);
            _receiver.MessageReceived += OnInbound;
            _server = new OscQueryServer(_instanceLabel, _receiver.Port);
            if (_mdns is null) cap = Capability.Unavailable("mDNS is not available, so VRChat cannot find KineForge.");
            else if (!_mdns.SetAdvertisement(new MdnsAdvertisement(_instanceLabel, _server.Port, _receiver.Port)))
                cap = Capability.Unavailable(_mdns.MulticastProblem ?? "mDNS advertising is not available.");
            else cap = Capability.Available;
        }
        catch (System.Net.Sockets.SocketException e)
        {
            cap = Capability.Failed($"Could not open a receive port: {e.Message}");
            StopReceiving();
        }
        lock (_gate) _receiveCapability = cap;
    }

    void StopReceiving()
    {
        try { _mdns?.SetAdvertisement(null); } catch (ObjectDisposedException) { }
        if (_receiver is not null) { _receiver.MessageReceived -= OnInbound; _receiver.Dispose(); _receiver = null; }
        _server?.Dispose();
        _server = null;
        lock (_gate) _receiveCapability = Capability.Disabled("Receiving from VRChat is off.");
    }

    internal void OnInbound(OscMessage message, IPEndPoint from)
    {
        _log.Add(new OscLogEntry(MonoTime.Now, OscDirection.Inbound, message.Address, OscLogRing.Describe(message), from.ToString()));
        if (message.Address == "/avatar/change")
            _ = RefreshAvatarParametersAsync(avatarChanged: true, CancellationToken.None);
    }

    void UpdateCapability()
    {
        Capability next;
        lock (_gate)
        {
            if (_cts is null) next = Capability.Disabled("The VRChat module is not started.");
            else if (_target is null)
            {
                string why = "VRChat was not found through OSCQuery. Enable OSC in VRChat's Action Menu, or set a manual target.";
                if (_mdns?.MulticastProblem is { } p) why += " " + p;
                next = Capability.Unavailable(why);
            }
            else next = Capability.Available;
            if (next == _capability) return;
            _capability = next;
        }
        CapabilityChanged?.Invoke(next);
    }
}
