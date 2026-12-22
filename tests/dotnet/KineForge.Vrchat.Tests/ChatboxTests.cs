// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;
using KineForge.Vrchat.Chatbox;
using KineForge.Vrchat.Osc;

namespace KineForge.Vrchat.Tests;

public class ChatboxTests
{
    const string Family = "👨‍👩‍👧‍👦";       // 7 code points, 11 UTF-16 units, one character
    const string Flag = "🇯🇵";               // 2 regional indicators, one character
    const string Cjk = "語";                 // BMP CJK
    const string CjkExtB = "𠀀";            // supplementary plane, 2 UTF-16 units

    static string Repeat(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    [Fact]
    public void LimitIsVrchatsDocumented144() => Assert.Equal(144, new ChatboxGate(TimeProvider.System).Limits.MaxCharacters);

    [Theory]
    [InlineData(Family)] [InlineData(Flag)] [InlineData(Cjk)] [InlineData(CjkExtB)] [InlineData("a")] [InlineData("é")]
    public void CountsTextElementsNotUtf16Units(string unit)
    {
        Assert.Equal(1, ChatboxGate.CountCharacters(unit));
        var gate = new ChatboxGate(TimeProvider.System);
        Assert.Null(gate.CheckText(Repeat(unit, 144)));
        var over = gate.CheckText(Repeat(unit, 145));
        Assert.Equal(CommandStatus.Denied, over!.Status);
    }

    [Fact]
    public void CombiningMarksCountOnce() => Assert.Equal(1, ChatboxGate.CountCharacters("e\u0301"));

    [Theory]
    [InlineData("")] [InlineData("   ")] [InlineData(null)]
    public void EmptyTextIsDenied(string? text) => Assert.Equal(CommandStatus.Denied, new ChatboxGate(TimeProvider.System).CheckText(text)!.Status);

    [Fact]
    public void MoreThanNineLinesIsDenied()
    {
        var gate = new ChatboxGate(TimeProvider.System);
        Assert.Null(gate.CheckText(string.Join('\n', Enumerable.Repeat("x", 9))));
        Assert.Equal(CommandStatus.Denied, gate.CheckText(string.Join('\n', Enumerable.Repeat("x", 10)))!.Status);
    }

    [Fact]
    public void RateLimitUsesMinimumInterval()
    {
        var time = new ManualTime();
        var gate = new ChatboxGate(time);
        Assert.Null(gate.CheckRate());
        gate.MarkSent();
        Assert.Equal(CommandStatus.Denied, gate.CheckRate()!.Status);
        time.Advance(gate.Limits.MinInterval - TimeSpan.FromMilliseconds(1));
        Assert.NotNull(gate.CheckRate());
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Null(gate.CheckRate());
    }

    static async Task<(VrchatOscModule Module, CapturingSender Sender, ManualTime Time)> StartedModule()
    {
        var time = new ManualTime();
        var sender = new CapturingSender();
        var module = new VrchatOscModule(time, sender, null, null);
        await module.StartAsync(CancellationToken.None);
        module.SetManualTarget("127.0.0.1", 9000);
        return (module, sender, time);
    }

    [Fact]
    public async Task SendsChatboxInputWithSendImmediatelyAndSoundFlag()
    {
        var (module, sender, _) = await StartedModule();
        await using var _m = module;
        var r = await module.SendChatboxAsync("Hello " + Family, playSound: false);
        Assert.True(r.Succeeded, r.Message);
        var m = Assert.Single(sender.Messages);
        Assert.Equal("/chatbox/input", m.Address);
        Assert.Equal(",sTF", m.TypeTags);
        Assert.Equal("Hello " + Family, m.Arguments[0].Value);
        Assert.Equal(9000, sender.Sent[0].Port);
    }

    [Fact]
    public async Task OverLimitAndRateLimitedSendsAreDeniedAndNotSent()
    {
        var (module, sender, time) = await StartedModule();
        await using var _m = module;
        Assert.Equal(CommandStatus.Denied, (await module.SendChatboxAsync(Repeat(CjkExtB, 145), true)).Status);
        Assert.Empty(sender.Messages);

        Assert.True((await module.SendChatboxAsync(Repeat(CjkExtB, 144), true)).Succeeded);
        Assert.Equal(CommandStatus.Denied, (await module.SendChatboxAsync("again", true)).Status);
        Assert.Single(sender.Messages);

        time.Advance(module.ChatboxLimits.MinInterval);
        Assert.True((await module.SendChatboxAsync("again", true)).Succeeded);
        Assert.Equal(2, sender.Messages.Count);
    }

    [Fact]
    public async Task NoTargetIsUnavailable()
    {
        var sender = new CapturingSender();
        await using var module = new VrchatOscModule(new ManualTime(), sender, null, null);
        await module.StartAsync(CancellationToken.None);
        Assert.Equal(CommandStatus.Unavailable, (await module.SendChatboxAsync("hi", true)).Status);
        Assert.Equal(CommandStatus.Unavailable, (await module.SetChatboxTypingAsync(true)).Status);
        Assert.Equal(CapabilityState.Unavailable, module.Capability.State);
        Assert.Empty(sender.Messages);
    }

    [Fact]
    public async Task TypingIndicatorSendsBool()
    {
        var (module, sender, _) = await StartedModule();
        await using var _m = module;
        Assert.True((await module.SetChatboxTypingAsync(true)).Succeeded);
        var m = Assert.Single(sender.Messages);
        Assert.Equal("/chatbox/typing", m.Address);
        Assert.Equal(",T", m.TypeTags);
    }

    [Fact]
    public async Task NothingIsSentWithoutAnExplicitCall()
    {
        var (module, sender, _) = await StartedModule();
        await using var _m = module;
        module.InspectorEnabled = true;
        await Task.Delay(300);
        Assert.Empty(sender.Messages);
    }

    [Fact]
    public async Task ManualTargetIsNeverAssumedToBeVrchat()
    {
        var (module, _, _) = await StartedModule();
        await using var _m = module;
        Assert.False(module.Target!.IsVrchatClient); // port 9000, but nothing confirmed it via OSCQuery
        Assert.False(module.Target.Discovered);
        Assert.Throws<ArgumentOutOfRangeException>(() => module.SetManualTarget("127.0.0.1", 0));
        Assert.Throws<ArgumentException>(() => module.SetManualTarget(" ", 9000));
    }
}
