// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;
using KineForge.Vrchat.Osc;
using KineForge.Vrchat.Parameters;

namespace KineForge.Vrchat.Tests;

public class ParameterTests
{
    static readonly Dictionary<string, AvatarParameterType> Avatar = new()
    {
        ["KF_TrackingActive"] = AvatarParameterType.Bool,
        ["KF_Battery"] = AvatarParameterType.Float,
        ["KF_Mode"] = AvatarParameterType.Int,
    };

    [Fact]
    public void ValidatesMappingsAgainstAvatarAndExplainsSkips()
    {
        var p = new ParameterPublisher(new ManualTime());
        p.SetAvatarParameters(Avatar, avatarChanged: true);
        p.Mappings =
        [
            new("tracking.active", "KF_TrackingActive", AvatarParameterType.Bool, true),
            new("battery", "KF_Battery", AvatarParameterType.Int, true),
            new("x", "Missing", AvatarParameterType.Float, true),
            new("y", "KF_Mode", AvatarParameterType.Int, false),
            new("z", "has space", AvatarParameterType.Int, true),
            new("w", "KF_TrackingActive", AvatarParameterType.Bool, true),
        ];
        var s = p.Statuses;
        Assert.Equal(MappingState.Ready, s[0].State);
        Assert.Equal(MappingState.TypeMismatch, s[1].State);
        Assert.Equal(MappingState.NotOnAvatar, s[2].State);
        Assert.Equal(MappingState.Disabled, s[3].State);
        Assert.Equal(MappingState.InvalidName, s[4].State);
        Assert.Equal(MappingState.Duplicate, s[5].State);
        Assert.All(s.Skip(1), x => Assert.False(string.IsNullOrEmpty(x.Reason)));

        Assert.Empty(p.Publish("battery", 0.5f));  // type mismatch: skipped
        Assert.Empty(p.Publish("x", 0.5f));        // missing: skipped
        Assert.Single(p.Publish("tracking.active", 1f));
    }

    [Fact]
    public void UnknownAvatarParametersAreUnvalidatedButSent()
    {
        var p = new ParameterPublisher(new ManualTime());
        p.Mappings = [new("a", "Anything", AvatarParameterType.Float, true)];
        Assert.Equal(MappingState.Unvalidated, p.Statuses[0].State);
        Assert.Single(p.Publish("a", 0.1f));
    }

    [Fact]
    public void NullAndNonFiniteValuesAreNeverSent()
    {
        var time = new ManualTime();
        var p = new ParameterPublisher(time);
        p.Mappings = [new("a", "P", AvatarParameterType.Float, true)];
        Assert.Empty(p.Publish("a", null));
        Assert.Empty(p.Publish("a", float.NaN));
        Assert.Empty(p.Publish("a", float.PositiveInfinity));
        Assert.Single(p.Publish("a", 0.2f));
        // A value held back by the rate bound is dropped when the source becomes unknown.
        Assert.Empty(p.Publish("a", 0.3f));
        Assert.Empty(p.Publish("a", null));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(p.Flush());
    }

    [Fact]
    public void SendsOnlyOnChangeAndRateBounds()
    {
        var time = new ManualTime();
        var p = new ParameterPublisher(time);
        p.Mappings = [new("a", "P", AvatarParameterType.Int, true)];
        Assert.Single(p.Publish("a", 3f));
        Assert.Empty(p.Publish("a", 3f));        // unchanged
        Assert.Empty(p.Publish("a", 3.2f));      // same after rounding
        Assert.Empty(p.Publish("a", 4f));        // changed, but within the interval: held
        Assert.Empty(p.Publish("a", 5f));        // latest replaces held value
        Assert.Empty(p.Flush());
        time.Advance(p.MinInterval);
        var flushed = Assert.Single(p.Flush());
        Assert.Equal(5, flushed.Arguments[0].Value);
        Assert.Empty(p.Flush());
    }

    [Fact]
    public void AvatarChangeResendsCurrentValue()
    {
        var p = new ParameterPublisher(new ManualTime());
        p.Mappings = [new("a", "KF_TrackingActive", AvatarParameterType.Bool, true)];
        Assert.Single(p.Publish("a", 1f));
        p.SetAvatarParameters(Avatar, avatarChanged: true);
        Assert.Single(p.Publish("a", 1f));
    }

    [Theory]
    [InlineData(AvatarParameterType.Bool, 0.49f, 'F', null)]
    [InlineData(AvatarParameterType.Bool, 0.5f, 'T', null)]
    [InlineData(AvatarParameterType.Int, 300f, 'i', 255)]
    [InlineData(AvatarParameterType.Int, -4f, 'i', 0)]
    [InlineData(AvatarParameterType.Int, 2.6f, 'i', 3)]
    [InlineData(AvatarParameterType.Float, 2f, 'f', 1f)]
    [InlineData(AvatarParameterType.Float, -2f, 'f', -1f)]
    public void ConvertsToVrchatRanges(AvatarParameterType type, float value, char tag, object? expected)
    {
        var a = ParameterPublisher.Convert(type, value)!.Value;
        Assert.Equal(tag, a.Tag);
        Assert.Equal(expected, a.Value);
    }

    [Fact]
    public async Task ModuleSendsMappedValuesToAvatarParametersOnly()
    {
        var sender = new CapturingSender();
        await using var module = new VrchatOscModule(new ManualTime(), sender, null, null);
        await module.StartAsync(CancellationToken.None);
        module.Publish("tracking.active", 1f);       // before mapping and target: remembered, not sent
        Assert.Empty(sender.Messages);
        module.Mappings = [new("tracking.active", "KF_TrackingActive", AvatarParameterType.Bool, true)];
        Assert.Empty(sender.Messages);                // still no target
        module.SetManualTarget("127.0.0.1", 9000);
        var m = Assert.Single(sender.Messages);       // remembered value sent once a target exists
        Assert.Equal("/avatar/parameters/KF_TrackingActive", m.Address);
        Assert.Equal(",T", m.TypeTags);
        module.Publish("tracking.active", null);
        module.Publish("unmapped", 1f);
        Assert.Single(sender.Messages);
    }
}

public class OutboundPolicyTests
{
    [Theory]
    [InlineData("/tracking/trackers/1/position")]
    [InlineData("/tracking/trackers/head/rotation")]
    [InlineData("/TRACKING/trackers/1/position")]
    [InlineData("/tracking")]
    [InlineData("/tracking/vrsystem/head")]
    [InlineData("/input/Jump")]
    [InlineData("/avatar/change")]
    [InlineData("/avatar/parameters/")]
    public void RefusesEverythingOffTheSendList(string address) => Assert.False(OutboundPolicy.IsAllowed(address, out _));

    [Theory]
    [InlineData("/chatbox/input")]
    [InlineData("/chatbox/typing")]
    [InlineData("/avatar/parameters/KF_TrackingActive")]
    [InlineData("/avatar/parameters/VF/Tail")]
    public void AllowsSendList(string address) => Assert.True(OutboundPolicy.IsAllowed(address, out _));

    [Fact]
    public async Task ModuleNeverSendsTracking()
    {
        var sender = new CapturingSender();
        await using var module = new VrchatOscModule(new ManualTime(), sender, null, null);
        await module.StartAsync(CancellationToken.None);
        module.SetManualTarget("127.0.0.1", 9000);
        var r = await module.SendAsync(new OscMessage("/tracking/trackers/1/position", OscArgument.Float(0), OscArgument.Float(1), OscArgument.Float(0)), default);
        Assert.Equal(CommandStatus.Denied, r.Status);

        // Exercise every outbound feature, then check no message left the send list.
        module.Mappings = [new("s", "../tracking/trackers/1/position", AvatarParameterType.Float, true), new("t", "KF_Ok", AvatarParameterType.Float, true)];
        module.Publish("s", 0.5f);
        module.Publish("t", 0.5f);
        await module.SendChatboxAsync("hi", true);
        await module.SetChatboxTypingAsync(false);
        Assert.NotEmpty(sender.Messages);
        Assert.All(sender.Messages, m => Assert.DoesNotContain("tracking", m.Address, StringComparison.OrdinalIgnoreCase));
    }
}
