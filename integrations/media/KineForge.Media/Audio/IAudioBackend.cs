// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;

namespace KineForge.Media.Audio;

internal sealed record AudioSnapshot(IReadOnlyList<AudioEndpointInfo> Endpoints, IReadOnlyList<AudioAppSession> Sessions)
{
    public static readonly AudioSnapshot Empty = new([], []);

    public bool SameAs(AudioSnapshot other) =>
        Endpoints.SequenceEqual(other.Endpoints) && Sessions.SequenceEqual(other.Sessions);
}

/// <summary>Audio system access. Production: <see cref="CoreAudioBackend"/>; tests supply a double.
/// Methods other than Start may throw; the mixer turns exceptions into Failed results.</summary>
internal interface IAudioBackend : IDisposable
{
    Capability Start();
    void Stop();
    /// <summary>Raised on any thread when devices, defaults, volumes or sessions may have changed.</summary>
    event Action? Changed;
    AudioSnapshot Read();
    void SetEndpointVolume(string endpointId, float volume);
    void SetEndpointMute(string endpointId, bool muted);
    CommandResult SetDefaultEndpoint(string endpointId);
    void SetAppVolume(string sessionId, float volume);
    void SetAppMute(string sessionId, bool muted);
}
