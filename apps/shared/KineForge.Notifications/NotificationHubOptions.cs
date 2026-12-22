// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Notifications;

/// <summary>Bounds and behaviour of <see cref="NotificationHub"/>. Defaults are documented in
/// docs/spatial/notifications.md.</summary>
public sealed class NotificationHubOptions
{
    /// <summary>Most notifications kept in history; the oldest is dropped first.</summary>
    public int HistoryCapacity { get; init; } = 200;
    /// <summary>Most notifications waiting to be shown (while the dashboard is open).</summary>
    public int PendingCapacity { get; init; } = 200;
    /// <summary>A second request with the same source and DedupeKey inside this window is a duplicate.</summary>
    public TimeSpan DedupeWindow { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Per-source token bucket: at most <see cref="RateLimitBurst"/> at once, refilled at
    /// <see cref="RateLimitPerMinute"/>.</summary>
    public int RateLimitBurst { get; init; } = 10;
    public int RateLimitPerMinute { get; init; } = 30;

    public int MaxTitleLength { get; init; } = 120;
    public int MaxBodyLength { get; init; } = 1000;
    public int MaxSourceNameLength { get; init; } = 64;
    public int MaxSourceIdLength { get; init; } = 128;
    public int MaxDedupeKeyLength { get; init; } = 128;
    public int MaxActions { get; init; } = 3;
    public int MaxActionLabelLength { get; init; } = 32;
    public double MinTimeoutSeconds { get; init; } = 1;
    public double MaxTimeoutSeconds { get; init; } = 60;

    /// <summary>Optional JSON file the history is loaded from on start and saved to on stop and
    /// <see cref="NotificationHub.SaveHistory"/>. Icons are not persisted. Null keeps history in memory only.</summary>
    public string? HistoryFile { get; init; }

    /// <summary>Time source; tests replace it.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Diagnostic log sink. Never receives notification bodies or API tokens.</summary>
    public Action<string>? Log { get; init; }
}
