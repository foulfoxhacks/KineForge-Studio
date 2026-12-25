# Spatial notifications (NOTIF-01..04, NOTIF-06)

Code: `apps/shared/KineForge.Notifications` (`NotificationHub`, implements `INotificationHub`).
Tests: `tests/dotnet/KineForge.Notifications.Tests`.

Status: implemented and unit tested. The Spatial host runs the hub (`SpatialServices.Hub`) and draws
its toasts; the toasts have not been tested in a headset. Nothing is drawn by this module; the host renders what the `Show` event hands it.

## What a source can send

A `NotificationRequest` is validated by the hub. Anything outside these bounds is **rejected**
(`EnqueueOutcome.Rejected` with a reason); nothing is truncated silently.

| Field | Rule |
|---|---|
| Title | Required, trimmed, 1..120 characters, no control or bidi-override characters |
| Body | Optional, up to 1000 characters; newlines and tabs allowed, other control characters rejected |
| Urgency | `Low`, `Normal`, `High`, `Critical` |
| TimeoutSeconds | Must be finite; clamped to 1..60 |
| IconPng | Optional. Must be a structurally valid PNG: signature, IHDR first (valid bit depth and colour type), every chunk CRC correct, at least one IDAT, IEND last, no trailing bytes, at most `Limits.MaxImageBytes` (512 KiB) and `Limits.MaxImageSide` (512 px) on each side. The pixel data is not decoded here; the renderer must still handle a decode failure. |
| DedupeKey | Optional, 1..128 characters |
| Actions | At most 3. Each label 1..32 printable characters; each `HandlerId` must name a handler the host registered with `RegisterActionHandler`. |
| Source id / name | Required, at most 128 / 64 printable characters |

There is no field that takes a file path, URL or command. An action can only call a handler the
host registered; sources cannot register handlers.

## What happens to an accepted request

In order:

1. **Policy** (`SetPolicy`, per source id). Default: allowed, show body, minimum urgency `Low`.
   - Not allowed: `Suppressed`, not stored.
   - Show body off: the body is dropped before the notification is stored or shown.
2. **Dedupe**: same source and `DedupeKey` within 30 s of a notification still in history:
   `Duplicate`, returns the existing id.
3. **Rate limit** per source: token bucket, burst 10, refill 30 per minute: `RateLimited`.
4. Stored in **history** (bounded, default 200; the oldest is dropped first) as unread.
5. Shown or held:
   - urgency below the source's minimum: `Suppressed` (kept in history, not shown);
   - **Do Not Disturb** on and not `Critical`: `Suppressed` (kept in history, not shown);
   - **DashboardOpen** and not `Critical`: `Accepted`, waits in a pending queue (bounded, default
     200; when full, the newest lowest-urgency one is dropped). When the dashboard closes, waiting notifications
     are shown highest urgency first, then oldest first. Turning DND on discards the waiting ones
     (they stay in history).
   - otherwise `Accepted` and the `Show` event is raised.

`Critical` is always shown immediately, even with DND on or the dashboard open.

## Host API

```csharp
var hub = new NotificationHub(new NotificationHubOptions { HistoryFile = Path.Combine(dataDir, "spatial-notifications.json") });
hub.Show += n => panel.Present(n);               // render it
hub.HistoryChanged += () => badge.Update(hub.UnreadCount);
hub.RegisterActionHandler("open-studio", n => studio.ActivateAsync());
await hub.StartAsync(ct);

hub.DashboardOpen = vr.IsDashboardVisible;        // from VREvent_DashboardActivated / Deactivated
hub.DoNotDisturb = settings.Dnd;
var result = await hub.InvokeActionAsync(id, "open-studio");
```

All options are in `NotificationHubOptions` (capacities, dedupe window, rate limit, length bounds,
time source, log sink).

## Persistence

In memory by default. With `HistoryFile` set, history is loaded on start and written (atomically,
without icons) on stop and on `SaveHistory()`. A file that cannot be read is ignored with a log line,
and every loaded entry is re-validated. Loaded entries have `ReceivedMono == 0` (not from this run).

## Privacy

Log lines name the source id, outcome, urgency and rejection reason. They never contain titles or
bodies.

## NOTIF-06: legacy notification port

**Not implemented.** The requirement asks for an optional listener compatible with another overlay
product's documented notification format. That format is an unauthenticated UDP datagram on a
fixed port, which any local process could use to put text in front of
the user; it conflicts with the rule that there is no unauthenticated local API, and it was not
verified against that product's current public documentation in this work. Apps should use the
authenticated `notification.send` method of the [local API](local-api.md) instead. If NOTIF-06 is
picked up later it must be off by default, refuse to bind a port that is in use, never identify
itself as the other product, and pass everything through the same hub validation and rate limits.
