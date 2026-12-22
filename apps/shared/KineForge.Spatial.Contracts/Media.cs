// SPDX-License-Identifier: Apache-2.0
// MEDIA-01..04. Implemented by integrations/media/KineForge.Media.
namespace KineForge.Spatial.Contracts;

public enum PlaybackState { Unknown, Closed, Opened, Changing, Stopped, Playing, Paused }

[Flags]
public enum MediaControls { None = 0, Play = 1, Pause = 2, Next = 4, Previous = 8, Seek = 16, Stop = 32 }

/// <summary>One Windows media session (GlobalSystemMediaTransportControlsSession).</summary>
public sealed record MediaSessionInfo(
    string Id,                 // stable for the session's lifetime (source app id)
    string AppId,
    string? AppDisplayName,
    string? Title,
    string? Artist,
    string? Album,
    byte[]? ArtworkPng,        // at most Limits.MaxImageBytes / MaxImageSide, or null
    TimeSpan? Position,        // null when the provider does not report it
    TimeSpan? Duration,
    long TimelineTimestamp,    // MonoTime when Position was valid
    PlaybackState State,
    MediaControls Controls,    // what the provider says it supports right now
    bool IsCurrent);           // Windows' current session

public interface IMediaProvider : ISpatialModule
{
    IReadOnlyList<MediaSessionInfo> Sessions { get; }
    event Action? SessionsChanged;

    /// <summary>The session the user picked, or null to follow Windows' current session.</summary>
    string? SelectedSessionId { get; set; }

    Task<CommandResult> PlayAsync(string sessionId, CancellationToken ct = default);
    Task<CommandResult> PauseAsync(string sessionId, CancellationToken ct = default);
    Task<CommandResult> NextAsync(string sessionId, CancellationToken ct = default);
    Task<CommandResult> PreviousAsync(string sessionId, CancellationToken ct = default);
    /// <summary>Returns Unsupported when the session cannot seek (not Failed).</summary>
    Task<CommandResult> SeekAsync(string sessionId, TimeSpan position, CancellationToken ct = default);
}

public enum AudioFlow { Render, Capture }

public sealed record AudioEndpointInfo(string Id, string Name, AudioFlow Flow, bool IsDefault, float Volume, bool Muted);

/// <summary>One application's audio session on an endpoint. DisplayName is what the session reports,
/// else the process name; ProcessName is the executable name without extension, or null when it could
/// not be read (process exited, or the system sounds session).</summary>
public sealed record AudioAppSession(string Id, string EndpointId, int ProcessId, string DisplayName, float Volume, bool Muted, bool Active,
    string? ProcessName = null);

public interface IAudioMixer : ISpatialModule
{
    IReadOnlyList<AudioEndpointInfo> Endpoints { get; }
    IReadOnlyList<AudioAppSession> AppSessions { get; }
    event Action? Changed;

    Task<CommandResult> SetEndpointVolumeAsync(string endpointId, float volume, CancellationToken ct = default);
    Task<CommandResult> SetEndpointMuteAsync(string endpointId, bool muted, CancellationToken ct = default);
    Task<CommandResult> SetDefaultEndpointAsync(string endpointId, CancellationToken ct = default);
    Task<CommandResult> SetAppVolumeAsync(string sessionId, float volume, CancellationToken ct = default);
    Task<CommandResult> SetAppMuteAsync(string sessionId, bool muted, CancellationToken ct = default);
}
