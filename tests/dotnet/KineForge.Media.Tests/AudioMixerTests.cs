// SPDX-License-Identifier: Apache-2.0
using KineForge.Media.Audio;
using KineForge.Spatial.Contracts;
using Xunit;

namespace KineForge.Media.Tests;

public class AudioMixerTests
{
    private static readonly AudioSnapshot OneDevice = new(
        [new AudioEndpointInfo("dev1", "Speakers", AudioFlow.Render, true, 0.5f, false)],
        [new AudioAppSession("s1", "dev1", 1234, "Player", 1f, false, true, "player")]);

    private static async Task<(AudioMixer, FakeAudioBackend)> Started(AudioSnapshot? snapshot = null)
    {
        var backend = new FakeAudioBackend { Snapshot = snapshot ?? OneDevice };
        var mixer = new AudioMixer(backend, TimeSpan.Zero);
        await mixer.StartAsync(CancellationToken.None);
        return (mixer, backend);
    }

    [Fact]
    public async Task Unavailable_audio_is_reported_not_thrown()
    {
        var mixer = new AudioMixer(new FakeAudioBackend { StartResult = Capability.Unavailable("no audio service") }, TimeSpan.Zero);
        await mixer.StartAsync(CancellationToken.None);
        Assert.Equal(CapabilityState.Unavailable, mixer.Capability.State);
        Assert.Equal(CommandStatus.Unavailable, (await mixer.SetEndpointMuteAsync("dev1", true)).Status);
    }

    [Fact]
    public async Task No_devices_is_unavailable()
    {
        var (mixer, _) = await Started(AudioSnapshot.Empty);
        Assert.Equal(CapabilityState.Unavailable, mixer.Capability.State);
    }

    [Fact]
    public async Task Snapshot_is_exposed()
    {
        var (mixer, _) = await Started();
        Assert.Equal(CapabilityState.Available, mixer.Capability.State);
        Assert.Equal("Speakers", mixer.Endpoints.Single().Name);
        Assert.Equal("player", mixer.AppSessions.Single().ProcessName);
    }

    [Theory]
    [InlineData(-0.1f)]
    [InlineData(1.1f)]
    [InlineData(float.NaN)]
    public async Task Out_of_range_volume_is_rejected_before_reaching_windows(float v)
    {
        var (mixer, backend) = await Started();
        Assert.Equal(CommandStatus.Failed, (await mixer.SetEndpointVolumeAsync("dev1", v)).Status);
        Assert.Equal(CommandStatus.Failed, (await mixer.SetAppVolumeAsync("s1", v)).Status);
        Assert.Empty(backend.Calls);
    }

    [Fact]
    public async Task Commands_reach_backend_and_unknown_ids_are_unavailable()
    {
        var (mixer, backend) = await Started();
        Assert.True((await mixer.SetEndpointVolumeAsync("dev1", 0.25f)).Succeeded);
        Assert.True((await mixer.SetAppMuteAsync("s1", true)).Succeeded);
        Assert.Equal(["EndpointVolume dev1 0.25", "AppMute s1 True"], backend.Calls);
        Assert.Equal(CommandStatus.Unavailable, (await mixer.SetEndpointMuteAsync("nope", true)).Status);
        Assert.Equal(CommandStatus.Unavailable, (await mixer.SetAppVolumeAsync("nope", 0.5f)).Status);
    }

    [Fact]
    public async Task Backend_exception_is_failed()
    {
        var (mixer, backend) = await Started();
        backend.ThrowOnSet = new System.Runtime.InteropServices.COMException("device busy");
        var r = await mixer.SetEndpointMuteAsync("dev1", true);
        Assert.Equal(CommandStatus.Failed, r.Status);
        Assert.Contains("device busy", r.Message);
    }

    [Fact]
    public async Task Set_default_endpoint_is_unsupported()
    {
        var (mixer, _) = await Started();
        Assert.Equal(CommandStatus.Unsupported, (await mixer.SetDefaultEndpointAsync("dev1")).Status);
    }

    [Fact]
    public async Task Changed_is_raised_only_when_state_differs()
    {
        var (mixer, backend) = await Started();
        var count = 0;
        mixer.Changed += () => count++;
        mixer.Refresh();
        Assert.Equal(0, count);
        backend.Snapshot = OneDevice with { Endpoints = [OneDevice.Endpoints[0] with { Muted = true }] };
        mixer.Refresh();
        Assert.Equal(1, count);
        Assert.True(mixer.Endpoints.Single().Muted);
    }

    [Fact]
    public async Task Stop_clears_state()
    {
        var (mixer, backend) = await Started();
        await mixer.StopAsync(CancellationToken.None);
        Assert.Empty(mixer.Endpoints);
        Assert.Contains("Stop", backend.Calls);
        Assert.Equal(CommandStatus.Unavailable, (await mixer.SetAppMuteAsync("s1", true)).Status);
    }
}
