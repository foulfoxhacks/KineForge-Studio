// SPDX-License-Identifier: Apache-2.0
// NOTIF-01..06 and the local API (SDK-05). Implemented by apps/shared/KineForge.Notifications.
using System.Text.Json.Nodes;

namespace KineForge.Spatial.Contracts;

public enum Urgency { Low, Normal, High, Critical }

/// <summary>What a source asks to show. Validated and bounded by the hub, never trusted.</summary>
public sealed record NotificationRequest(
    string Title,
    string? Body = null,
    Urgency Urgency = Urgency.Normal,
    double TimeoutSeconds = 5,
    byte[]? IconPng = null,              // Limits.MaxImageBytes; anything else is rejected
    string? DedupeKey = null,
    IReadOnlyList<NotificationAction>? Actions = null);

/// <summary>An action button. HandlerId must name a handler registered with the hub; there is
/// no way to run arbitrary commands.</summary>
public sealed record NotificationAction(string Label, string HandlerId);

public sealed record Notification(
    string Id, string SourceId, string SourceName, NotificationRequest Request,
    DateTimeOffset Received, long ReceivedMono, bool Read);

public enum EnqueueOutcome { Accepted, Duplicate, RateLimited, Suppressed, Rejected }

public sealed record EnqueueResult(EnqueueOutcome Outcome, string? NotificationId = null, string? Reason = null);

/// <summary>Per-source policy the user controls.</summary>
public sealed record NotificationSourcePolicy(string SourceId, bool Allowed, bool ShowBody, Urgency MinimumUrgency);

public interface INotificationHub : ISpatialModule
{
    EnqueueResult Enqueue(string sourceId, string sourceName, NotificationRequest request);
    IReadOnlyList<Notification> History { get; }
    int UnreadCount { get; }
    /// <summary>Raised for notifications that should be shown now (after DND and suppression).</summary>
    event Action<Notification>? Show;
    event Action? HistoryChanged;
    void MarkRead(string id);
    void Remove(string id);
    void ClearAll();
    bool DoNotDisturb { get; set; }
    /// <summary>When true, non-critical notifications wait while the SteamVR dashboard is open.</summary>
    bool DashboardOpen { get; set; }
    void SetPolicy(NotificationSourcePolicy policy);
    IReadOnlyList<NotificationSourcePolicy> Policies { get; }
    /// <summary>Handlers that action buttons may invoke. Registered by the host, never by sources.</summary>
    void RegisterActionHandler(string handlerId, Func<Notification, Task> handler);
    Task<CommandResult> InvokeActionAsync(string notificationId, string handlerId);
}

// ---- Local API (loopback WebSocket, authenticated per client) ----------------------------

/// <summary>{"version":1,"requestId":"...","method":"overlay.create","params":{...}}</summary>
public sealed record ApiRequest(int Version, string RequestId, string Method, JsonObject? Params);

public sealed record ApiError(string Code, string Message, bool Retryable = false);

public sealed record ApiResponse(int Version, string RequestId, bool Ok, JsonNode? Result = null, ApiError? Error = null);

/// <summary>Pushed to subscribed clients.</summary>
public sealed record ApiEvent(int Version, string Event, long Sequence, DateTimeOffset Timestamp, string SessionId, JsonNode? Data);

/// <summary>Identity of an authenticated local API client.</summary>
public sealed record ApiClient(string ClientId, string Name, IReadOnlySet<string> Scopes);

public delegate Task<ApiResponse> ApiHandler(ApiClient client, ApiRequest request, CancellationToken ct);

/// <summary>Modules register API methods here; the server checks the scope before calling.</summary>
public interface IApiRegistry
{
    /// <summary>Registers "group.method" requiring <paramref name="scope"/> (e.g. "send.notifications").</summary>
    void Register(string method, string scope, ApiHandler handler);
    /// <summary>Publishes an event to clients subscribed to its family that hold <paramref name="scope"/>.</summary>
    void Publish(string eventName, string scope, JsonNode? data);
}
