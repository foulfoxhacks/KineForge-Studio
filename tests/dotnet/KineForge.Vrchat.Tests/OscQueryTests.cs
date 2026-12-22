// SPDX-License-Identifier: Apache-2.0
using System.Net;
using KineForge.Spatial.Contracts;
using KineForge.Vrchat.Osc;
using KineForge.Vrchat.OscQuery;

namespace KineForge.Vrchat.Tests;

public class OscQueryTests
{
    [Fact]
    public void ParsesVrchatHostInfo()
    {
        var info = OscQueryDocuments.ParseHostInfo(Samples.Read("vrchat-host-info.json"));
        Assert.Equal("VRChat-Client-6F3A1B", info.Name);
        Assert.Equal("127.0.0.1", info.OscIp);
        Assert.Equal(9000, info.OscPort);
        Assert.True(info.IsUdp);
        Assert.True(info.IsVrchatClient);
        Assert.True(info.Extensions["VALUE"]);
    }

    [Fact]
    public void OtherHostOnVrchatsPortIsNotVrchat()
    {
        var info = OscQueryDocuments.ParseHostInfo(Samples.Read("other-host-info.json"));
        Assert.Equal(9000, info.OscPort);
        Assert.False(info.IsVrchatClient);
        Assert.Null(info.OscIp);
        Assert.True(info.IsUdp); // OSC_TRANSPORT absent means UDP
    }

    [Fact]
    public void ExtractsAvatarParametersIncludingNestedNames()
    {
        var node = OscQueryDocuments.ParseNode(Samples.Read("vrchat-avatar-parameters.json"));
        var p = OscQueryDocuments.ExtractAvatarParameters(node);
        Assert.Equal(AvatarParameterType.Int, p["VRCEmote"]);
        Assert.Equal(AvatarParameterType.Float, p["GestureLeftWeight"]);
        Assert.Equal(AvatarParameterType.Bool, p["AFK"]);
        Assert.Equal(AvatarParameterType.Bool, p["KF_TrackingActive"]);
        Assert.Equal(AvatarParameterType.Float, p["VF/Tail"]);
        Assert.False(p.ContainsKey("Odd")); // string is not an avatar parameter type
        Assert.False(p.ContainsKey("VF"));  // container, not a parameter
        Assert.Equal(5, p.Count);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"NAME\": 5}")]
    public void HostInfoWithoutNameIsNotVrchat(string json)
    {
        if (json == "[]") Assert.Throws<FormatException>(() => OscQueryDocuments.ParseHostInfo(json));
        else Assert.False(OscQueryDocuments.ParseHostInfo(json).IsVrchatClient);
    }

    [Fact]
    public void NodeWithoutFullPathIsRejected() =>
        Assert.Throws<FormatException>(() => OscQueryDocuments.ParseNode("{\"CONTENTS\":{}}"));

    [Fact]
    public void OwnServerServesSpecDocuments()
    {
        using var server = new OscQueryServer("KineForge-ABC123", 54321);
        var (status, body) = server.Respond("GET /?HOST_INFO HTTP/1.1\r\nHost: x\r\n\r\n");
        Assert.StartsWith("200", status);
        var info = OscQueryDocuments.ParseHostInfo(body);
        Assert.Equal("KineForge-ABC123", info.Name);
        Assert.Equal(54321, info.OscPort);
        Assert.False(info.IsVrchatClient);

        var root = OscQueryDocuments.ParseNode(server.Respond("GET / HTTP/1.1\r\n\r\n").Body);
        Assert.Equal("/avatar", root.Contents["avatar"].FullPath);
        Assert.Equal("s", root.Contents["avatar"].Contents["change"].Type);
        Assert.StartsWith("404", server.Respond("GET /nope HTTP/1.1\r\n\r\n").Status);
        Assert.StartsWith("405", server.Respond("POST / HTTP/1.1\r\n\r\n").Status);
        Assert.StartsWith("400", server.Respond("garbage").Status);
    }

    [Fact]
    public async Task OwnServerAnswersOverHttpOnLoopback()
    {
        using var server = new OscQueryServer("KineForge-ABC123", 54321);
        using var client = new OscQueryClient();
        var info = await client.GetHostInfoAsync("127.0.0.1", server.Port, CancellationToken.None);
        Assert.Equal("KineForge-ABC123", info.Name);
        var parameters = await client.GetAvatarParametersAsync("127.0.0.1", server.Port, CancellationToken.None);
        Assert.Empty(parameters);
    }

    [Fact]
    public async Task ReceivingUsesOsChosenLoopbackPortAndLogsInbound()
    {
        await using var module = new VrchatOscModule(new ManualTime(), new CapturingSender(), new OscQueryClient(), null);
        await module.StartAsync(CancellationToken.None);
        Assert.Null(module.ReceivePort); // off by default: no listener
        module.ReceiveEnabled = true;
        Assert.NotNull(module.ReceivePort);
        Assert.NotEqual(9001, module.ReceivePort);
        Assert.Equal(CapabilityState.Unavailable, module.ReceiveCapability.State); // no mDNS in this test: VRChat could not find us
        module.InspectorEnabled = true;

        using var udp = new System.Net.Sockets.UdpClient();
        var packet = OscCodec.Encode(new OscMessage("/avatar/parameters/AFK", OscArgument.Bool(true)));
        await udp.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, module.ReceivePort!.Value));
        for (int i = 0; i < 50 && module.Log.Count == 0; i++) await Task.Delay(20);
        var entry = Assert.Single(module.Log);
        Assert.Equal(OscDirection.Inbound, entry.Direction);
        Assert.Equal("/avatar/parameters/AFK", entry.Address);

        module.ReceiveEnabled = false;
        Assert.Null(module.ReceivePort);
    }
}
