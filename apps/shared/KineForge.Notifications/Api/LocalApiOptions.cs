// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Notifications.Api;

/// <summary>Settings of <see cref="LocalApiServer"/>. The server is off unless <see cref="Enabled"/> is set
/// by an explicit user action (README: no network listener without explicit user action).</summary>
public sealed class LocalApiOptions
{
    public const int DefaultPort = 47830;

    public bool Enabled { get; init; }
    /// <summary>TCP port on 127.0.0.1. If anything already listens on it, the server does not start.</summary>
    public int Port { get; init; } = DefaultPort;
    /// <summary>Folder for the protected client store (the KineForge data folder).</summary>
    public required string DataDirectory { get; init; }

    /// <summary>Largest single WebSocket message accepted. Large enough for a base64 icon at
    /// Limits.MaxImageBytes plus the envelope.</summary>
    public int MaxMessageBytes { get; init; } = 1024 * 1024;
    /// <summary>Per-client request budget: burst, then this many per second.</summary>
    public int RequestBurst { get; init; } = 40;
    public double RequestsPerSecond { get; init; } = 20;
    /// <summary>Outgoing messages queued per connection. Events beyond this are dropped and the client
    /// is told with an "events.overflow" event; responses beyond this close the connection.</summary>
    public int SendQueueCapacity { get; init; } = 256;
    public int MaxConnections { get; init; } = 16;
    public int MaxPendingPairings { get; init; } = 4;
    public TimeSpan PairingTimeout { get; init; } = TimeSpan.FromMinutes(2);
    /// <summary>A connection must authenticate (or start pairing) within this time.</summary>
    public TimeSpan AuthTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan HandlerTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Failed token checks allowed across all connections: burst, then per minute.</summary>
    public int AuthFailureBurst { get; init; } = 10;
    public int AuthFailuresPerMinute { get; init; } = 10;

    /// <summary>Browser origins allowed to connect (exact match, e.g. "http://localhost:5173").
    /// Empty by default: any request carrying an Origin header is refused.</summary>
    public IReadOnlyList<string> AllowedOrigins { get; init; } = [];

    /// <summary>Protector for the client store; DPAPI CurrentUser when null.</summary>
    public ISecretProtector? Protector { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;
    /// <summary>Diagnostic log sink. Never receives tokens or notification bodies.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>Tests only: lets Port 0 pick a free ephemeral port.</summary>
    internal bool AllowEphemeralPort { get; init; }
}
