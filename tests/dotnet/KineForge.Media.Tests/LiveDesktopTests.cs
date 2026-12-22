// SPDX-License-Identifier: Apache-2.0
// Checks against the real Windows media and audio APIs. Skipped unless KINEFORGE_LIVE_DESKTOP=1,
// because they need an interactive desktop session with audio devices. They only read state, plus
// commands that set a value to what it already is, so they do not change anything the user hears.
//   $env:KINEFORGE_LIVE_DESKTOP=1; dotnet test tests/dotnet/KineForge.Media.Tests --filter Category=LiveDesktop --logger "console;verbosity=detailed"
using KineForge.Media.Audio;
using KineForge.Media.MediaSessions;
using KineForge.Spatial.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace KineForge.Media.Tests;

public sealed class LiveDesktopFactAttribute : FactAttribute
{
    public LiveDesktopFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("KINEFORGE_LIVE_DESKTOP") != "1")
            Skip = "Needs a live desktop; set KINEFORGE_LIVE_DESKTOP=1.";
    }
}

[Trait("Category", "LiveDesktop")]
public class LiveDesktopTests(ITestOutputHelper output)
{
    [LiveDesktopFact]
    public async Task Media_sessions_read_from_windows()
    {
        await using var provider = new MediaProvider();
        await provider.StartAsync(CancellationToken.None);
        output.WriteLine($"Capability: {provider.Capability}");
        Assert.True(provider.Capability.IsAvailable, provider.Capability.Reason);
        output.WriteLine($"Sessions: {provider.Sessions.Count}");
        foreach (var s in provider.Sessions)
        {
            // Titles are not printed (they can be personal); only whether each field is known.
            output.WriteLine($"  id={s.Id} app={s.AppId} name={s.AppDisplayName ?? "<null>"} current={s.IsCurrent} state={s.State} " +
                $"controls={s.Controls} title={(s.Title is null ? "null" : "known")} artist={(s.Artist is null ? "null" : "known")} " +
                $"album={(s.Album is null ? "null" : "known")} art={(s.ArtworkPng is null ? "null" : s.ArtworkPng.Length + " bytes")} " +
                $"pos={s.Position?.ToString() ?? "null"} dur={s.Duration?.ToString() ?? "null"} tsAgeMs={(s.TimelineTimestamp == 0 ? "n/a" : MonoTime.AgeMs(s.TimelineTimestamp).ToString("F0"))}");
            if (s.ArtworkPng is not null) Assert.True(s.ArtworkPng.Length <= Limits.MaxImageBytes);
            if ((s.Controls & MediaControls.Next) == 0)
                Assert.Equal(CommandStatus.Unsupported, (await provider.NextAsync(s.Id)).Status);
        }

        // Does the WinRT projection hand back the same wrapper for the same session? (Id stability.)
        var manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var a = manager.GetSessions();
        var b = manager.GetSessions();
        if (a.Count > 0) output.WriteLine($"Same wrapper across GetSessions calls: {ReferenceEquals(a[0], b[0])}");
        var current = manager.GetCurrentSession();
        output.WriteLine($"Windows current session: {(current is null ? "none" : current.SourceAppUserModelId)}");
        Assert.Equal(current is not null, provider.Sessions.Any(s => s.IsCurrent));
    }

    [LiveDesktopFact]
    public async Task Audio_devices_and_sessions_read_from_windows()
    {
        await using var mixer = new AudioMixer();
        await mixer.StartAsync(CancellationToken.None);
        output.WriteLine($"Capability: {mixer.Capability}");
        Assert.True(mixer.Capability.IsAvailable, mixer.Capability.Reason);
        foreach (var e in mixer.Endpoints)
            output.WriteLine($"  endpoint {e.Flow} default={e.IsDefault} name={e.Name} vol={e.Volume:F2} muted={e.Muted}");
        foreach (var s in mixer.AppSessions)
            output.WriteLine($"  session pid={s.ProcessId} process={s.ProcessName ?? "<null>"} name={s.DisplayName} vol={s.Volume:F2} muted={s.Muted} active={s.Active} on={mixer.Endpoints.FirstOrDefault(e => e.Id == s.EndpointId)?.Name}");

        var render = mixer.Endpoints.FirstOrDefault(e => e.Flow == AudioFlow.Render && e.IsDefault);
        Assert.NotNull(render);
        // Set to the current values: exercises the write path without changing what the user hears.
        var r1 = await mixer.SetEndpointVolumeAsync(render.Id, render.Volume);
        var r2 = await mixer.SetEndpointMuteAsync(render.Id, render.Muted);
        output.WriteLine($"Set endpoint volume to current: {r1.Status}; mute to current: {r2.Status}");
        Assert.True(r1.Succeeded, r1.Message);
        Assert.True(r2.Succeeded, r2.Message);
        var app = mixer.AppSessions.FirstOrDefault();
        if (app is not null)
        {
            var r3 = await mixer.SetAppVolumeAsync(app.Id, app.Volume);
            output.WriteLine($"Set app volume to current ({app.DisplayName}): {r3.Status}");
            Assert.True(r3.Succeeded, r3.Message);
        }
        var r4 = await mixer.SetDefaultEndpointAsync(render.Id);
        output.WriteLine($"Set default endpoint: {r4.Status} - {r4.Message}");
        Assert.Equal(CommandStatus.Unsupported, r4.Status);
    }
}
