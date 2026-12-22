// SPDX-License-Identifier: Apache-2.0
using System.Text.Json.Nodes;
using KineForge.Spatial.Contracts;

namespace KineForge.Notifications.Api;

/// <summary>Registers the notification methods and the "notification" event family on the local API.</summary>
public sealed class NotificationApi : IDisposable
{
    public const string SendScope = "send.notifications";
    public const string ReadScope = "read.notifications";
    /// <summary>Largest base64 string accepted for an icon (Limits.MaxImageBytes encoded).</summary>
    public const int MaxIconBase64Length = (Limits.MaxImageBytes + 2) / 3 * 4;

    private static readonly HashSet<string> SendParams = new(StringComparer.Ordinal)
        { "title", "body", "urgency", "timeoutSeconds", "iconPngBase64", "dedupeKey", "actions" };

    private readonly INotificationHub _hub;
    private readonly IApiRegistry _api;

    private NotificationApi(INotificationHub hub, IApiRegistry api)
    {
        _hub = hub;
        _api = api;
    }

    public static NotificationApi Register(LocalApiServer server, INotificationHub hub)
    {
        var x = new NotificationApi(hub, server);
        server.RegisterEventFamily("notification", ReadScope);
        server.Register("notification.send", SendScope, x.SendAsync);
        server.Register("notification.list", ReadScope, x.ListAsync);
        server.Register("notification.acknowledge", ReadScope, x.AcknowledgeAsync);
        server.Register("notification.clear", ReadScope, x.ClearAsync);
        hub.Show += x.OnShow;
        hub.HistoryChanged += x.OnHistoryChanged;
        return x;
    }

    public void Dispose()
    {
        _hub.Show -= OnShow;
        _hub.HistoryChanged -= OnHistoryChanged;
    }

    private void OnShow(Notification n) => _api.Publish("notification.shown", ReadScope, ToJson(n));
    private void OnHistoryChanged() =>
        _api.Publish("notification.historyChanged", ReadScope, new JsonObject { ["count"] = _hub.History.Count, ["unreadCount"] = _hub.UnreadCount });

    internal static JsonObject ToJson(Notification n)
    {
        var o = new JsonObject
        {
            ["id"] = n.Id,
            ["sourceId"] = n.SourceId,
            ["sourceName"] = n.SourceName,
            ["title"] = n.Request.Title,
            ["urgency"] = n.Request.Urgency.ToString().ToLowerInvariant(),
            ["received"] = n.Received.ToString("O"),
            ["read"] = n.Read,
            ["hasIcon"] = n.Request.IconPng is not null,
        };
        if (n.Request.Body is { } b) o["body"] = b;
        if (n.Request.Actions is { Count: > 0 } a)
            o["actions"] = new JsonArray(a.Select(x => (JsonNode)new JsonObject { ["label"] = x.Label, ["handlerId"] = x.HandlerId }).ToArray());
        return o;
    }

    private Task<ApiResponse> SendAsync(ApiClient client, ApiRequest req, CancellationToken ct)
    {
        var p = req.Params;
        if (p is null) return Invalid(req, "params are required");
        foreach (var kv in p) if (!SendParams.Contains(kv.Key)) return Invalid(req, $"unknown parameter '{kv.Key}'");

        if (!ApiJson.TryGetString(p, "title", true, 1000, out var title, out var e)) return Invalid(req, e!);
        if (!ApiJson.TryGetString(p, "body", false, 10_000, out var body, out e)) return Invalid(req, e!);
        if (!ApiJson.TryGetString(p, "dedupeKey", false, 1000, out var dedupe, out e)) return Invalid(req, e!);
        if (!ApiJson.TryGetString(p, "urgency", false, 16, out var urgencyStr, out e)) return Invalid(req, e!);
        var urgency = Urgency.Normal;
        if (urgencyStr != null)
        {
            switch (urgencyStr)
            {
                case "low": urgency = Urgency.Low; break;
                case "normal": urgency = Urgency.Normal; break;
                case "high": urgency = Urgency.High; break;
                case "critical": urgency = Urgency.Critical; break;
                default: return Invalid(req, "'urgency' must be low, normal, high or critical");
            }
        }
        double timeout = 5;
        if (p["timeoutSeconds"] is { } tn)
        {
            if (tn is not JsonValue tv || !tv.TryGetValue<double>(out timeout) || !double.IsFinite(timeout))
                return Invalid(req, "'timeoutSeconds' must be a finite number");
        }
        byte[]? icon = null;
        if (!ApiJson.TryGetString(p, "iconPngBase64", false, MaxIconBase64Length, out var iconB64, out e)) return Invalid(req, e!);
        if (iconB64 != null)
        {
            icon = new byte[iconB64.Length / 4 * 3 + 3];
            if (!Convert.TryFromBase64String(iconB64, icon, out var n)) return Invalid(req, "'iconPngBase64' is not base64");
            Array.Resize(ref icon, n);
        }
        List<NotificationAction>? actions = null;
        if (p["actions"] is { } an)
        {
            if (an is not JsonArray arr || arr.Count > 8) return Invalid(req, "'actions' must be an array");
            actions = new();
            foreach (var item in arr)
            {
                if (item is not JsonObject ao ||
                    !ApiJson.TryGetString(ao, "label", true, 64, out var label, out _) ||
                    !ApiJson.TryGetString(ao, "handlerId", true, 128, out var handler, out _))
                    return Invalid(req, "each action needs 'label' and 'handlerId'");
                actions.Add(new NotificationAction(label!, handler!));
            }
        }

        var result = _hub.Enqueue("api:" + client.ClientId, client.Name,
            new NotificationRequest(title!, body, urgency, timeout, icon, dedupe, actions));
        var obj = new JsonObject { ["outcome"] = result.Outcome.ToString().ToLowerInvariant() };
        if (result.NotificationId != null) obj["id"] = result.NotificationId;
        if (result.Reason != null) obj["reason"] = result.Reason;
        return Task.FromResult(result.Outcome switch
        {
            EnqueueOutcome.Rejected => ApiJson.Fail(req.RequestId, ApiErrorCodes.InvalidParams, result.Reason ?? "rejected"),
            EnqueueOutcome.RateLimited => ApiJson.Fail(req.RequestId, ApiErrorCodes.RateLimited, result.Reason ?? "rate limited", retryable: true),
            _ => ApiJson.Ok(req.RequestId, obj),
        });
    }

    private Task<ApiResponse> ListAsync(ApiClient client, ApiRequest req, CancellationToken ct)
    {
        bool unreadOnly = false;
        if (req.Params?["unreadOnly"] is { } u && (u is not JsonValue uv || !uv.TryGetValue(out unreadOnly)))
            return Invalid(req, "'unreadOnly' must be a boolean");
        var items = _hub.History.Where(n => !unreadOnly || !n.Read).Reverse().Select(n => (JsonNode)ToJson(n)).ToArray();
        return Task.FromResult(ApiJson.Ok(req.RequestId, new JsonObject
        {
            ["notifications"] = new JsonArray(items),
            ["unreadCount"] = _hub.UnreadCount,
        }));
    }

    private Task<ApiResponse> AcknowledgeAsync(ApiClient client, ApiRequest req, CancellationToken ct)
    {
        if (!ApiJson.TryGetString(req.Params, "id", true, 64, out var id, out var e)) return Invalid(req, e!);
        if (!_hub.History.Any(n => n.Id == id))
            return Task.FromResult(ApiJson.Fail(req.RequestId, ApiErrorCodes.NotFound, "no such notification"));
        _hub.MarkRead(id!);
        return Task.FromResult(ApiJson.Ok(req.RequestId, new JsonObject { ["id"] = id }));
    }

    private Task<ApiResponse> ClearAsync(ApiClient client, ApiRequest req, CancellationToken ct)
    {
        if (!ApiJson.TryGetString(req.Params, "id", false, 64, out var id, out var e)) return Invalid(req, e!);
        if (id is null)
        {
            _hub.ClearAll();
            return Task.FromResult(ApiJson.Ok(req.RequestId, new JsonObject { ["cleared"] = "all" }));
        }
        if (!_hub.History.Any(n => n.Id == id))
            return Task.FromResult(ApiJson.Fail(req.RequestId, ApiErrorCodes.NotFound, "no such notification"));
        _hub.Remove(id);
        return Task.FromResult(ApiJson.Ok(req.RequestId, new JsonObject { ["cleared"] = id }));
    }

    private static Task<ApiResponse> Invalid(ApiRequest req, string message) =>
        Task.FromResult(ApiJson.Fail(req.RequestId, ApiErrorCodes.InvalidParams, message));
}
