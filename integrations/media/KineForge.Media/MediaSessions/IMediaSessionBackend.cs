// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;

namespace KineForge.Media.MediaSessions;

internal enum MediaCommand { Play, Pause, Next, Previous, Seek }

/// <summary>One session as the backend read it. <see cref="Handle"/> is opaque to the provider and is
/// passed back to <see cref="IMediaSessionBackend.TryCommandAsync"/>.</summary>
internal sealed record RawMediaSession(
    object Handle,
    string AppId,
    string? AppDisplayName,
    string? Title,
    string? Artist,
    string? Album,
    byte[]? ArtworkPng,
    TimeSpan? Position,
    TimeSpan? Duration,
    long TimelineTimestamp,
    PlaybackState State,
    MediaControls Controls,
    bool IsCurrent);

/// <summary>Source of media sessions. Production: <see cref="WindowsMediaSessionBackend"/>.
/// Tests supply a double.</summary>
internal interface IMediaSessionBackend : IAsyncDisposable
{
    /// <summary>Connects to the system. Returns a non-available capability when the platform cannot
    /// provide sessions; must not throw for that case.</summary>
    Task<Capability> StartAsync(CancellationToken ct);
    Task StopAsync();
    /// <summary>Raised (on any thread) when sessions, metadata, playback or timeline may have changed.</summary>
    event Action? Changed;
    Task<IReadOnlyList<RawMediaSession>> ReadAsync(CancellationToken ct);
    /// <summary>Returns the provider's own success flag. May throw.</summary>
    Task<bool> TryCommandAsync(object handle, MediaCommand command, TimeSpan seekPosition, CancellationToken ct);
}
