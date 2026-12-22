// SPDX-License-Identifier: Apache-2.0
// Minimal mDNS / DNS-SD browser and responder (RFC 6762, RFC 6763), written for KineForge so the
// module has no third-party network dependency.
//  - Browsing sends PTR queries for _oscjson._tcp.local and _osc._udp.local from an ephemeral port
//    ("legacy unicast", RFC 6762 6.7: responders answer straight back to that port) and, when the
//    shared mDNS port 5353 can be joined, also hears multicast answers.
//  - Advertising (only when the user turns on receiving) answers queries for KineForge's own
//    instance on 5353 and sends a goodbye (TTL 0) on stop.
using System.Net;
using System.Net.Sockets;

namespace KineForge.Vrchat.Mdns;

public sealed record DiscoveredService(string ServiceType, string InstanceName, string HostName, IPAddress Address, int Port)
{
    /// <summary>The instance label without the service type, e.g. "VRChat-Client-ABC123".</summary>
    public string DisplayName => InstanceName.EndsWith("." + ServiceType, StringComparison.OrdinalIgnoreCase)
        ? InstanceName[..^(ServiceType.Length + 1)] : InstanceName;
}

public sealed record MdnsAdvertisement(string InstanceLabel, int OscJsonPort, int OscPort);

public sealed class MdnsDiscovery : IDisposable
{
    public const string OscJsonService = "_oscjson._tcp.local";
    public const string OscService = "_osc._udp.local";
    static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
    static readonly IPEndPoint GroupEndPoint = new(Group, 5353);
    const uint AdvertTtl = 120;

    readonly TimeProvider _time;
    readonly object _gate = new();
    // name(lowercase) -> expiry timestamp per record kind
    readonly Dictionary<(string Service, string Instance), long> _ptr = [];
    readonly Dictionary<string, (string Target, int Port, long Expires)> _srv = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (IPAddress Address, long Expires)> _addr = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<DnsQuestion> _followUps = []; // guarded by _gate, deduplicated
    Socket? _querySocket, _mcastSocket;
    CancellationTokenSource? _cts;
    readonly List<Task> _tasks = [];
    MdnsAdvertisement? _advert;
    IReadOnlyList<DiscoveredService> _services = [];

    public MdnsDiscovery(TimeProvider time) => _time = time;

    public IReadOnlyList<DiscoveredService> Services { get { lock (_gate) return _services; } }
    public event Action? ServicesChanged;

    /// <summary>Why multicast (port 5353) is not available; null when it is. Browsing still works
    /// through legacy unicast replies; advertising needs it.</summary>
    public string? MulticastProblem { get; private set; }
    public bool IsRunning => _cts is not null;

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _querySocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _querySocket.Bind(new IPEndPoint(IPAddress.Any, 0));
        _querySocket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        _querySocket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
        try
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = false };
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            s.Bind(new IPEndPoint(IPAddress.Any, 5353));
            s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, IPAddress.Any));
            s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
            _mcastSocket = s;
            MulticastProblem = null;
        }
        catch (SocketException e)
        {
            MulticastProblem = $"mDNS port 5353 could not be shared ({e.SocketErrorCode}).";
        }
        var ct = _cts.Token;
        _tasks.Add(Task.Run(() => ReceiveLoopAsync(_querySocket, ct)));
        if (_mcastSocket is not null) _tasks.Add(Task.Run(() => ReceiveLoopAsync(_mcastSocket, ct)));
        _tasks.Add(Task.Run(() => QueryLoopAsync(ct)));
    }

    /// <summary>Starts (or with null stops) answering for KineForge's own OSCQuery service.</summary>
    public bool SetAdvertisement(MdnsAdvertisement? advert)
    {
        var old = _advert;
        if (old is not null && advert != old) SendAdvert(old, goodbye: true);
        _advert = advert;
        if (advert is null) return true;
        if (_mcastSocket is null) return false;
        SendAdvert(advert, goodbye: false);
        _ = Task.Run(async () => { try { await Task.Delay(1000, _cts?.Token ?? default); if (_advert == advert) SendAdvert(advert, false); } catch { } });
        return true;
    }

    public void Refresh() => SendBrowseQuery();

    async Task QueryLoopAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(1);
        var lastPrune = _time.GetTimestamp();
        while (!ct.IsCancellationRequested)
        {
            SendBrowseQuery();
            try
            {
                // Follow-ups (SRV/A for newly seen instances) go out promptly.
                for (var waited = TimeSpan.Zero; waited < delay; waited += TimeSpan.FromMilliseconds(250))
                {
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    SendFollowUps();
                    if (_time.GetElapsedTime(lastPrune) > TimeSpan.FromSeconds(5)) { Prune(); lastPrune = _time.GetTimestamp(); }
                }
            }
            catch (OperationCanceledException) { break; }
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30)); // 1,2,4..30 s
        }
    }

    void SendBrowseQuery() => Send(DnsMessage.BuildQuery(0, [new DnsQuestion(OscJsonService, DnsType.Ptr, false), new DnsQuestion(OscService, DnsType.Ptr, false)]), viaQuerySocket: true);

    void SendFollowUps()
    {
        List<DnsQuestion> qs;
        lock (_gate) { qs = _followUps.Take(8).ToList(); foreach (var q in qs) _followUps.Remove(q); }
        if (qs.Count > 0) Send(DnsMessage.BuildQuery(0, qs), viaQuerySocket: true);
    }

    void Send(byte[] packet, bool viaQuerySocket, EndPoint? to = null)
    {
        var s = viaQuerySocket ? _querySocket : _mcastSocket;
        if (s is null) return;
        try { s.SendTo(packet, to ?? GroupEndPoint); } catch (SocketException) { } catch (ObjectDisposedException) { }
    }

    async Task ReceiveLoopAsync(Socket socket, CancellationToken ct)
    {
        var buffer = new byte[9000];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!ct.IsCancellationRequested)
        {
            SocketReceiveFromResult r;
            try { r = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            HandlePacket(buffer.AsSpan(0, r.ReceivedBytes), (IPEndPoint)r.RemoteEndPoint);
        }
    }

    internal void HandlePacket(ReadOnlySpan<byte> packet, IPEndPoint from)
    {
        if (!DnsMessage.TryParse(packet, out var msg)) return;
        if (msg.IsResponse) HandleResponse(msg);
        else HandleQuery(msg, from);
    }

    void HandleResponse(DnsMessage msg)
    {
        long now = _time.GetTimestamp();
        long Expiry(uint ttl) => now + (long)(Math.Min(ttl, 4500u) * (double)_time.TimestampFrequency);
        lock (_gate)
        {
            foreach (var r in msg.Records)
            {
                switch (r.Type)
                {
                    case DnsType.Ptr when r.PtrTarget is not null && IsBrowsed(r.Name):
                        var key = (Normalize(r.Name), r.PtrTarget);
                        if (r.Ttl == 0) _ptr.Remove(key); else _ptr[key] = Expiry(r.Ttl);
                        break;
                    case DnsType.Srv when r.Srv is { } srv:
                        if (r.Ttl == 0) _srv.Remove(r.Name); else _srv[r.Name] = (srv.Target, srv.Port, Expiry(r.Ttl));
                        break;
                    case DnsType.A when r.Address is not null:
                        if (r.Ttl == 0) _addr.Remove(r.Name); else _addr[r.Name] = (r.Address, Expiry(r.Ttl));
                        break;
                }
            }
            foreach (var (svc, inst) in _ptr.Keys)
            {
                if (!_srv.TryGetValue(inst, out var s)) _followUps.Add(new DnsQuestion(inst, DnsType.Srv, true));
                else if (!_addr.ContainsKey(s.Target)) _followUps.Add(new DnsQuestion(s.Target, DnsType.A, true));
            }
        }
        Recompute();
    }

    void Prune()
    {
        long now = _time.GetTimestamp();
        lock (_gate)
        {
            foreach (var k in _ptr.Where(p => p.Value < now).Select(p => p.Key).ToList()) _ptr.Remove(k);
            foreach (var k in _srv.Where(p => p.Value.Expires < now).Select(p => p.Key).ToList()) _srv.Remove(k);
            foreach (var k in _addr.Where(p => p.Value.Expires < now).Select(p => p.Key).ToList()) _addr.Remove(k);
        }
        Recompute();
    }

    void Recompute()
    {
        List<DiscoveredService> list = [];
        bool changed;
        lock (_gate)
        {
            var own = _advert?.InstanceLabel;
            foreach (var (svc, inst) in _ptr.Keys)
            {
                if (own is not null && inst.StartsWith(own + ".", StringComparison.OrdinalIgnoreCase)) continue; // ourselves
                if (!_srv.TryGetValue(inst, out var s) || !_addr.TryGetValue(s.Target, out var a)) continue;
                list.Add(new DiscoveredService(svc, inst, s.Target, a.Address, s.Port));
            }
            list.Sort((x, y) => string.CompareOrdinal(x.ServiceType + x.InstanceName, y.ServiceType + y.InstanceName));
            changed = !list.SequenceEqual(_services);
            if (changed) _services = list;
        }
        if (changed) ServicesChanged?.Invoke();
    }

    static bool IsBrowsed(string name) => Normalize(name) is OscJsonService or OscService;
    static string Normalize(string name) => name.TrimEnd('.').ToLowerInvariant();

    // ---- responder ----

    internal static List<DnsRecord> AdvertRecords(MdnsAdvertisement a, bool goodbye)
    {
        uint ttl = goodbye ? 0 : AdvertTtl;
        string host = a.InstanceLabel + ".local";
        var list = new List<DnsRecord>();
        foreach (var (svc, port) in new[] { (OscJsonService, a.OscJsonPort), (OscService, a.OscPort) })
        {
            string inst = a.InstanceLabel + "." + svc;
            list.Add(new DnsRecord(svc, DnsType.Ptr, ttl, false, []) { PtrTarget = inst });
            list.Add(new DnsRecord(inst, DnsType.Srv, ttl, true, []) { Srv = (0, 0, (ushort)port, host) });
            list.Add(new DnsRecord(inst, DnsType.Txt, ttl, true, []) { Txt = ["txtvers=1"] });
        }
        // VRChat on Windows reads OSCQuery only from the same machine; we listen on loopback only.
        list.Add(new DnsRecord(host, DnsType.A, ttl, true, []) { Address = IPAddress.Loopback });
        return list;
    }

    void SendAdvert(MdnsAdvertisement a, bool goodbye) =>
        Send(DnsMessage.BuildResponse(0, [], AdvertRecords(a, goodbye)), viaQuerySocket: false);

    void HandleQuery(DnsMessage msg, IPEndPoint from)
    {
        var a = _advert;
        if (a is null) return;
        var records = AdvertRecords(a, goodbye: false);
        var matched = msg.Questions.Where(q => records.Any(r => string.Equals(r.Name, q.Name.TrimEnd('.'), StringComparison.OrdinalIgnoreCase) && (q.Type == r.Type || q.Type == DnsType.Any))).ToList();
        if (matched.Count == 0) return;
        if (from.Port != 5353)
            Send(DnsMessage.BuildResponse(msg.Id, matched, records), viaQuerySocket: false, to: from); // legacy unicast
        else
            Send(DnsMessage.BuildResponse(0, [], records), viaQuerySocket: false);
    }

    public void Dispose()
    {
        if (_advert is not null) { SendAdvert(_advert, goodbye: true); _advert = null; }
        _cts?.Cancel();
        _querySocket?.Dispose();
        _mcastSocket?.Dispose();
        try { Task.WaitAll(_tasks.ToArray(), TimeSpan.FromSeconds(1)); } catch { }
        _tasks.Clear();
        _cts?.Dispose();
        _cts = null;
        _querySocket = _mcastSocket = null;
    }
}
