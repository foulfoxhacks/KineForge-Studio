// SPDX-License-Identifier: Apache-2.0
using KineForge.Media.MediaSessions;
using KineForge.Spatial.Contracts;
using Xunit;

namespace KineForge.Media.Tests;

public class MediaProviderTests
{
    private static async Task<(MediaProvider, FakeMediaBackend)> Started(params RawMediaSession[] sessions)
    {
        var backend = new FakeMediaBackend();
        backend.Sessions.AddRange(sessions);
        var provider = new MediaProvider(backend);
        await provider.StartAsync(CancellationToken.None);
        return (provider, backend);
    }

    [Fact]
    public async Task Backend_capability_is_reported_without_throwing()
    {
        var backend = new FakeMediaBackend { StartResult = Capability.Unsupported("no GSMTC") };
        var provider = new MediaProvider(backend);
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal(CapabilityState.Unsupported, provider.Capability.State);
        Assert.Empty(provider.Sessions);
        var r = await provider.PlayAsync("x");
        Assert.Equal(CommandStatus.Unavailable, r.Status);
    }

    [Fact]
    public async Task Duplicate_app_ids_get_distinct_ids_that_survive_refresh()
    {
        object a = new(), b = new();
        var (p, backend) = await Started(FakeMediaBackend.Session(a, "chrome"), FakeMediaBackend.Session(b, "chrome"));
        Assert.Equal(["chrome", "chrome#2"], p.Sessions.Select(s => s.Id));

        // Order reversed by the system: ids stay attached to their sessions.
        backend.Sessions.Reverse();
        await p.RefreshAsync(CancellationToken.None);
        Assert.Equal(["chrome#2", "chrome"], p.Sessions.Select(s => s.Id));
    }

    [Fact]
    public async Task Selection_is_not_overridden_when_windows_changes_current_session()
    {
        object a = new(), b = new();
        var (p, backend) = await Started(FakeMediaBackend.Session(a, "spotify", current: true), FakeMediaBackend.Session(b, "vlc"));
        p.SelectedSessionId = "vlc";

        backend.Sessions[0] = FakeMediaBackend.Session(a, "spotify", current: false);
        backend.Sessions[1] = FakeMediaBackend.Session(b, "vlc", current: true);
        await p.RefreshAsync(CancellationToken.None);
        backend.Sessions[0] = FakeMediaBackend.Session(a, "spotify", current: true);
        backend.Sessions[1] = FakeMediaBackend.Session(b, "vlc", current: false);
        await p.RefreshAsync(CancellationToken.None);

        Assert.Equal("vlc", p.SelectedSessionId);
        Assert.Equal("vlc", p.EffectiveSession?.Id);
    }

    [Fact]
    public async Task Effective_session_follows_windows_when_nothing_selected_or_selection_absent()
    {
        object a = new(), b = new();
        var (p, backend) = await Started(FakeMediaBackend.Session(a, "spotify", current: true), FakeMediaBackend.Session(b, "vlc"));
        Assert.Equal("spotify", p.EffectiveSession?.Id);

        p.SelectedSessionId = "vlc";
        backend.Sessions.RemoveAt(1);
        await p.RefreshAsync(CancellationToken.None);
        Assert.Equal("vlc", p.SelectedSessionId);          // kept: user choice
        Assert.Equal("spotify", p.EffectiveSession?.Id);   // but nothing to act on, so Windows' current
    }

    [Fact]
    public async Task Command_not_enabled_by_session_is_unsupported_and_not_sent()
    {
        object a = new();
        var (p, backend) = await Started(FakeMediaBackend.Session(a, "app", MediaControls.Play));
        Assert.Equal(CommandStatus.Unsupported, (await p.NextAsync("app")).Status);
        Assert.Equal(CommandStatus.Unsupported, (await p.SeekAsync("app", TimeSpan.FromSeconds(5))).Status);
        Assert.Empty(backend.Commands);
    }

    [Fact]
    public async Task Rejected_or_throwing_command_is_failed()
    {
        object a = new();
        var (p, backend) = await Started(FakeMediaBackend.Session(a, "app", MediaControls.Play | MediaControls.Pause));
        backend.OnCommand = (_, c) => c == MediaCommand.Play ? false : throw new InvalidOperationException("boom");
        Assert.Equal(CommandStatus.Failed, (await p.PlayAsync("app")).Status);
        var r = await p.PauseAsync("app");
        Assert.Equal(CommandStatus.Failed, r.Status);
        Assert.Contains("boom", r.Message);
    }

    [Fact]
    public async Task Enabled_command_reaches_the_right_session()
    {
        object a = new(), b = new();
        var (p, backend) = await Started(FakeMediaBackend.Session(a, "x"), FakeMediaBackend.Session(b, "y", MediaControls.Seek));
        Assert.True((await p.SeekAsync("y", TimeSpan.FromSeconds(42))).Succeeded);
        Assert.Same(b, backend.Commands.Single().Handle);
        Assert.Equal(TimeSpan.FromSeconds(42), backend.Commands.Single().Seek);
        Assert.Equal(CommandStatus.Unavailable, (await p.PlayAsync("missing")).Status);
    }

    [Fact]
    public async Task Unknown_metadata_stays_null()
    {
        object a = new();
        var (p, _) = await Started(FakeMediaBackend.Session(a, "app", title: null));
        var s = p.Sessions.Single();
        Assert.Null(s.Title);
        Assert.Null(s.Position);
        Assert.Null(s.Duration);
        Assert.Null(s.ArtworkPng);
    }

    [Fact]
    public async Task Backend_change_event_triggers_refresh()
    {
        object a = new();
        var (p, backend) = await Started();
        var changed = new TaskCompletionSource();
        p.SessionsChanged += () => { if (p.Sessions.Count == 1) changed.TrySetResult(); };
        backend.Sessions.Add(FakeMediaBackend.Session(a, "app"));
        backend.RaiseChanged();
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Timeline_not_reported_is_null_not_zero()
    {
        var r = WindowsMediaSessionBackend.ReadTimeline(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, default, DateTimeOffset.UtcNow, 1000);
        Assert.Null(r.Position);
        Assert.Null(r.Duration);
        Assert.Equal(0, r.Timestamp);
    }

    [Fact]
    public void Timeline_is_relative_to_start_and_timestamp_is_backdated_by_age()
    {
        var now = DateTimeOffset.UtcNow;
        long mono = 10_000_000_000;
        var r = WindowsMediaSessionBackend.ReadTimeline(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(190), TimeSpan.FromSeconds(70),
            now - TimeSpan.FromSeconds(2), now, mono);
        Assert.Equal(TimeSpan.FromSeconds(60), r.Position);
        Assert.Equal(TimeSpan.FromSeconds(180), r.Duration);
        var ageSeconds = (mono - r.Timestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
        Assert.InRange(ageSeconds, 1.99, 2.01);
    }
}
