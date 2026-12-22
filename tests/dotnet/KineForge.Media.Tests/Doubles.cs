// SPDX-License-Identifier: Apache-2.0
// Test doubles. Never used by production code.
using KineForge.Media.Audio;
using KineForge.Media.MediaSessions;
using KineForge.Spatial.Contracts;

namespace KineForge.Media.Tests;

internal sealed class FakeMediaBackend : IMediaSessionBackend
{
    public Capability StartResult { get; set; } = Capability.Available;
    public List<RawMediaSession> Sessions { get; } = [];
    public Func<object, MediaCommand, bool> OnCommand { get; set; } = (_, _) => true;
    public List<(object Handle, MediaCommand Command, TimeSpan Seek)> Commands { get; } = [];
    public event Action? Changed;

    public Task<Capability> StartAsync(CancellationToken ct) => Task.FromResult(StartResult);
    public Task StopAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public Task<IReadOnlyList<RawMediaSession>> ReadAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RawMediaSession>>(Sessions.ToList());
    public Task<bool> TryCommandAsync(object handle, MediaCommand command, TimeSpan seek, CancellationToken ct)
    {
        Commands.Add((handle, command, seek));
        return Task.FromResult(OnCommand(handle, command));
    }
    public void RaiseChanged() => Changed?.Invoke();

    public static RawMediaSession Session(object handle, string appId, MediaControls controls = MediaControls.Play | MediaControls.Pause,
        bool current = false, string? title = "Song") =>
        new(handle, appId, null, title, null, null, null, null, null, 0, PlaybackState.Paused, controls, current);
}

internal sealed class FakeAudioBackend : IAudioBackend
{
    public Capability StartResult { get; set; } = Capability.Available;
    public AudioSnapshot Snapshot { get; set; } = AudioSnapshot.Empty;
    public Exception? ThrowOnSet { get; set; }
    public List<string> Calls { get; } = [];
    public event Action? Changed;

    public Capability Start() => StartResult;
    public void Stop() => Calls.Add("Stop");
    public void Dispose() { }
    public AudioSnapshot Read() => Snapshot;
    public void SetEndpointVolume(string id, float v) { Throw(); Calls.Add($"EndpointVolume {id} {v}"); }
    public void SetEndpointMute(string id, bool m) { Throw(); Calls.Add($"EndpointMute {id} {m}"); }
    public CommandResult SetDefaultEndpoint(string id) => CommandResult.Unsupported("no documented API");
    public void SetAppVolume(string id, float v) { Throw(); Calls.Add($"AppVolume {id} {v}"); }
    public void SetAppMute(string id, bool m) { Throw(); Calls.Add($"AppMute {id} {m}"); }
    public void RaiseChanged() => Changed?.Invoke();
    private void Throw() { if (ThrowOnSet is not null) throw ThrowOnSet; }
}
