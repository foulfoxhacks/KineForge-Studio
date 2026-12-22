// SPDX-License-Identifier: Apache-2.0
// VRC-01..07. Implemented by integrations/vrchat/KineForge.Vrchat.
// Tracker poses (/tracking/trackers/...) stay owned by KineForge.Engine; this module never sends them.
namespace KineForge.Spatial.Contracts;

/// <summary>An OSC receiver found through OSCQuery (or entered by the user).</summary>
public sealed record OscEndpoint(string Name, string Host, int OscPort, int? QueryPort, bool Discovered, bool IsVrchatClient);

public enum OscDirection { Outbound, Inbound }

public sealed record OscLogEntry(long Timestamp, OscDirection Direction, string Address, string Arguments, string Peer);

public enum AvatarParameterType { Bool, Int, Float }

/// <summary>A parameter the user mapped to a KineForge value (for example KF_TrackingActive).</summary>
public sealed record AvatarParameterMapping(string Source, string Parameter, AvatarParameterType Type, bool Enabled);

public sealed record ChatboxLimits(int MaxCharacters, TimeSpan MinInterval);

public interface IVrchatOsc : ISpatialModule
{
    /// <summary>Endpoints known right now. VRChat is only assumed when OSCQuery says so.</summary>
    IReadOnlyList<OscEndpoint> Endpoints { get; }
    OscEndpoint? Target { get; }
    event Action? EndpointsChanged;
    /// <summary>Manual fallback when discovery is not available.</summary>
    void SetManualTarget(string host, int port);

    ChatboxLimits ChatboxLimits { get; }
    /// <summary>Sends to /chatbox/input. Only called after the user pressed Send; enforces limits.</summary>
    Task<CommandResult> SendChatboxAsync(string text, bool playSound, CancellationToken ct = default);
    Task<CommandResult> SetChatboxTypingAsync(bool typing, CancellationToken ct = default);

    /// <summary>Parameters the avatar actually has (OSCQuery), so mappings can be validated.</summary>
    IReadOnlyDictionary<string, AvatarParameterType> AvatarParameters { get; }
    IReadOnlyList<AvatarParameterMapping> Mappings { get; set; }
    /// <summary>Publishes a KineForge value; sent only if mapped, enabled, present and changed.
    /// A null value (unknown) is never sent.</summary>
    void Publish(string source, float? value);

    /// <summary>Bounded log for the OSC inspector.</summary>
    IReadOnlyList<OscLogEntry> Log { get; }
    bool InspectorEnabled { get; set; }
}
