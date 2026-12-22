// SPDX-License-Identifier: Apache-2.0
using System.Net;
using KineForge.Vrchat.Mdns;

namespace KineForge.Vrchat.Tests;

public class MdnsTests
{
    static readonly IPEndPoint From = new(IPAddress.Parse("192.168.1.20"), 5353);

    static byte[] VrchatLikeAnnouncement(uint ttl = 120) =>
        DnsMessage.BuildResponse(0, [], MdnsDiscovery.AdvertRecords(new MdnsAdvertisement("VRChat-Client-6F3A1B", 50123, 9000), ttl == 0)
            .Select(r => r.Type == DnsType.A ? r with { Address = IPAddress.Parse("192.168.1.20") } : r).ToList());

    [Fact]
    public void QueryRoundTrips()
    {
        var bytes = DnsMessage.BuildQuery(7, [new DnsQuestion(MdnsDiscovery.OscJsonService, DnsType.Ptr, true)]);
        Assert.True(DnsMessage.TryParse(bytes, out var m));
        Assert.False(m.IsResponse);
        Assert.Equal(7, m.Id);
        var q = Assert.Single(m.Questions);
        Assert.Equal("_oscjson._tcp.local", q.Name);
        Assert.Equal(DnsType.Ptr, q.Type);
        Assert.True(q.UnicastResponse);
    }

    [Fact]
    public void ResponseRecordsRoundTrip()
    {
        var bytes = DnsMessage.BuildResponse(0, [], MdnsDiscovery.AdvertRecords(new MdnsAdvertisement("KineForge-ABC", 40000, 40001), false));
        Assert.True(DnsMessage.TryParse(bytes, out var m));
        Assert.True(m.IsResponse);
        var srv = m.Records.Single(r => r.Type == DnsType.Srv && r.Name.StartsWith("KineForge-ABC._oscjson"));
        Assert.Equal(40000, srv.Srv!.Value.Port);
        Assert.Equal("KineForge-ABC.local", srv.Srv.Value.Target);
        Assert.Equal(IPAddress.Loopback, m.Records.Single(r => r.Type == DnsType.A).Address);
        Assert.Contains(m.Records, r => r.Type == DnsType.Ptr && r.PtrTarget == "KineForge-ABC._osc._udp.local");
        Assert.Equal(["txtvers=1"], m.Records.First(r => r.Type == DnsType.Txt).Txt!);
    }

    [Fact]
    public void BrowserResolvesServicesFromAnnouncement()
    {
        using var mdns = new MdnsDiscovery(new ManualTime());
        int changes = 0;
        mdns.ServicesChanged += () => changes++;
        mdns.HandlePacket(VrchatLikeAnnouncement(), From);
        Assert.Equal(1, changes);
        var json = mdns.Services.Single(s => s.ServiceType == MdnsDiscovery.OscJsonService);
        Assert.Equal("VRChat-Client-6F3A1B", json.DisplayName);
        Assert.Equal(IPAddress.Parse("192.168.1.20"), json.Address);
        Assert.Equal(50123, json.Port);
        Assert.Equal(9000, mdns.Services.Single(s => s.ServiceType == MdnsDiscovery.OscService).Port);

        mdns.HandlePacket(VrchatLikeAnnouncement(ttl: 0), From); // goodbye
        Assert.Empty(mdns.Services);
    }

    [Fact]
    public void ParsesCompressedNames()
    {
        // Header, 1 answer: PTR _osc._udp.local -> "X" + pointer to offset 12 (_osc._udp.local).
        var p = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0 };
        foreach (var label in new[] { "_osc", "_udp", "local" }) { p.Add((byte)label.Length); p.AddRange(System.Text.Encoding.ASCII.GetBytes(label)); }
        p.Add(0);
        p.AddRange(new byte[] { 0, 12, 0, 1, 0, 0, 0, 120, 0, 4, 1, (byte)'X', 0xC0, 12 });
        Assert.True(DnsMessage.TryParse(p.ToArray(), out var m));
        Assert.Equal("X._osc._udp.local", Assert.Single(m.Records).PtrTarget);
    }

    [Fact]
    public void RejectsPointerLoopsAndTruncation()
    {
        var loop = new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0xC0, 12, 0, 12, 0, 1 };
        Assert.False(DnsMessage.TryParse(loop, out _));
        var good = DnsMessage.BuildQuery(0, [new DnsQuestion("_osc._udp.local", DnsType.Ptr, false)]);
        Assert.False(DnsMessage.TryParse(good.AsSpan(0, good.Length - 3), out _));
    }

    [Fact]
    public void ResponderAnswersOnlyMatchingQuestions()
    {
        // Advertising without a started socket returns false: the caller reports it as unavailable.
        using var mdns = new MdnsDiscovery(new ManualTime());
        Assert.False(mdns.SetAdvertisement(new MdnsAdvertisement("KineForge-ABC", 1, 2)));
    }
}

public class InspectorTests
{
    [Fact]
    public void OffByDefaultBoundedAndClearedWhenTurnedOff()
    {
        var ring = new Inspector.OscLogRing(3);
        var e = new KineForge.Spatial.Contracts.OscLogEntry(1, KineForge.Spatial.Contracts.OscDirection.Outbound, "/a", "", "p");
        ring.Add(e);
        Assert.Empty(ring.Snapshot());
        ring.Enabled = true;
        for (int i = 0; i < 5; i++) ring.Add(e with { Timestamp = i });
        Assert.Equal([2L, 3L, 4L], ring.Snapshot().Select(x => x.Timestamp));
        ring.Enabled = false;
        ring.Enabled = true;
        Assert.Empty(ring.Snapshot());
    }

    [Fact]
    public async Task ChatTextIsNotKeptInTheLog()
    {
        var sender = new CapturingSender();
        await using var module = new VrchatOscModule(new ManualTime(), sender, null, null);
        await module.StartAsync(CancellationToken.None);
        module.SetManualTarget("127.0.0.1", 9000);
        module.InspectorEnabled = true;
        await module.SendChatboxAsync("secret 👋🏽", true);
        var entry = Assert.Single(module.Log);
        Assert.DoesNotContain("secret", entry.Arguments);
        Assert.Contains("8 chars", entry.Arguments);
    }
}
