# Spatial local API (SDK-05)

Code: `apps/shared/KineForge.Notifications/Api` (`LocalApiServer`, implements `IApiRegistry`).
Tests: `tests/dotnet/KineForge.Notifications.Tests/LocalApiTests.cs`.

Status: implemented and tested with a real WebSocket client on loopback. The Spatial host starts it
when the user turns it on (`SpatialServices.SetApiAsync`); Studio's **Spatial** page shows pending
pairings (Approve / Deny) and paired clients (Revoke) through the Spatial control pipe
(`api.status`, `api.approve`, `api.deny`, `api.revoke`).

## Transport

- WebSocket at `ws://127.0.0.1:<port>/kineforge/v1`. IPv4 loopback only; nothing listens on other
  interfaces.
- **Off by default.** The server only listens when the user turns it on (`LocalApiOptions.Enabled`).
- Port: configurable, default `47830`. Before binding, the server checks that nothing listens on
  that port on any address and then binds with `SO_EXCLUSIVEADDRUSE`. If the port is in use it does
  **not** start and reports `CapabilityState.Unavailable` ("port N is already in use by another
  program; choose another port"). It never picks another port by itself.
- Handshake checks: `GET /kineforge/v1 HTTP/1.1`, a valid WebSocket upgrade (version 13), and a
  `Host` of `127.0.0.1:<port>` or `localhost:<port>` (defence against DNS rebinding).
- **Origin**: a request that carries an `Origin` header (that is, from a web page) is refused with
  HTTP 403 unless that exact origin is listed in `AllowedOrigins` (empty by default). Native clients
  do not send `Origin`.
- Text frames only, UTF-8 JSON. One request is handled at a time per connection, in order.

## Envelopes

Request (`ApiRequest`):

```json
{"version":1,"requestId":"42","method":"notification.send","params":{"title":"Build finished"}}
```

- `version` must be `1`; `requestId` a string of 1..128 characters chosen by the client (echoed in
  the response); `method` looks like `group.name`; `params` is an optional object.
- No other envelope fields are accepted.
- All numbers anywhere in the message must be finite (`1e400` is refused with `invalid_number`;
  `NaN` and `Infinity` are not JSON and are refused as malformed). Nesting depth is limited to 32.

Response (`ApiResponse`):

```json
{"version":1,"requestId":"42","ok":true,"result":{"outcome":"accepted","id":"9f0c…"}}
{"version":1,"requestId":"42","ok":false,"error":{"code":"forbidden","message":"'notification.list' needs scope 'read.notifications'","retryable":false}}
```

Event (`ApiEvent`), only after `events.subscribe`:

```json
{"version":1,"event":"notification.shown","sequence":17,"timestamp":"2026-12-22T12:00:00+00:00","sessionId":"3a9c…","data":{…}}
```

`sequence` increases across all events of one server run; `sessionId` changes when the server
restarts.

## Authentication

Every connection must authenticate within 30 s with its first request, or it is closed. Before that,
only `auth.pair` and `auth.token` are accepted; anything else returns `unauthenticated` and closes
the connection, as does a malformed first message.

### Pairing (once per client)

```json
{"version":1,"requestId":"1","method":"auth.pair","params":{"name":"My Stream Tool","scopes":["send.notifications"]}}
```

1. The server raises `LocalApiServer.PairingRequested` with the client's name and requested scopes.
   The Spatial UI shows it. **Nothing is approved automatically**; if no UI is listening, the request
   fails with `pairing_unavailable`.
2. The user approves (`ApprovePairing(id, grantedScopes)`, which may grant fewer scopes than asked,
   never more) or denies (`DenyPairing`). No answer within 2 minutes returns `pairing_timeout`.
3. On approval the response carries the client's credentials, **shown only this once**:

```json
{"version":1,"requestId":"1","ok":true,"result":{"clientId":"5d1e…","name":"My Stream Tool","scopes":["send.notifications"],"token":"Qm9…"}}
```

The connection is then authenticated. At most 4 pairings may wait at once. The client name is not
verified: any local program can claim any name, which the UI should say.

### Token (every later connection)

```json
{"version":1,"requestId":"1","method":"auth.token","params":{"clientId":"5d1e…","token":"Qm9…"}}
```

A wrong client id or token returns `auth_failed` and closes the connection. Failed attempts across
all connections are limited (burst 10, then 10 per minute); beyond that every attempt fails with
`auth_failed` and `retryable: true`.

### Storage and revocation

- Tokens are 256 random bits (base64url). The server keeps only a salted SHA-256 of each token; the
  client list file `<data folder>/spatial-api-clients.bin` is encrypted with DPAPI for the current
  Windows user.
- `RevokeClient(clientId)` removes a client, closes its open connections immediately, and its token
  stops working. Other clients are unaffected. `Clients` lists paired clients for the settings UI
  (never their tokens).
- If the client file cannot be decrypted (for example another Windows user), the server does not
  start and reports `Failed`; deleting the file unpairs everyone.

## Scopes

| Scope | Allows |
|---|---|
| (none) | `runtime.health`, `events.subscribe`/`unsubscribe` for families without a scope |
| `send.notifications` | `notification.send` |
| `read.notifications` | `notification.list`, `notification.acknowledge`, `notification.clear`, the `notification` event family |

Modules add methods with `IApiRegistry.Register("group.method", "scope.name", handler)`. The server
checks the scope before calling the handler. `auth.*` and `events.*` are reserved. Handlers get 30 s;
an exception becomes `internal_error` (details are logged by type only, never sent to the client).

## Methods

| Method | Scope | Params | Result |
|---|---|---|---|
| `runtime.health` | none | none | `apiVersion`, `sessionId`, `uptimeSeconds`, `clientId`, `scopes` |
| `notification.send` | `send.notifications` | `title` (required), `body`, `urgency` (`low`/`normal`/`high`/`critical`), `timeoutSeconds`, `iconPngBase64`, `dedupeKey`, `actions` (`[{label, handlerId}]`) | `outcome` (`accepted`/`duplicate`/`suppressed`), `id`, `reason` |
| `notification.list` | `read.notifications` | `unreadOnly` (bool) | `notifications` (newest first), `unreadCount` |
| `notification.acknowledge` | `read.notifications` | `id` | `id` |
| `notification.clear` | `read.notifications` | `id` (omit to clear all) | `cleared` |
| `events.subscribe` | family's scope | `families`: `["notification"]` | `subscribed` |
| `events.unsubscribe` | none | `families` | `subscribed` |

`notification.send` goes through the same validation, policy, dedupe and rate limit as any other
source (see [notifications](notifications.md)); the source id is `api:<clientId>` and the source
name is the paired client name. Unknown parameters are refused (there is no icon path parameter).
A rejected notification returns `invalid_params`; a rate-limited one returns `rate_limited`.

### Events

| Event | Data |
|---|---|
| `notification.shown` | `id`, `sourceId`, `sourceName`, `title`, `body` (if the source policy shows bodies), `urgency`, `received`, `read`, `hasIcon`, `actions` |
| `notification.historyChanged` | `count`, `unreadCount` |
| `events.overflow` | `dropped`: events dropped because this client was not reading fast enough |

Events are delivered only to clients subscribed to the family that hold the family's scope.

## Limits

| Limit | Default |
|---|---|
| Message size | 1 MiB (`message_too_large`, then the connection closes with 1009) |
| Requests per client (all its connections) | burst 40, then 20 per second (`rate_limited`, retryable) |
| Send queue per connection | 256 messages. Events beyond it are dropped and counted (`events.overflow`); a response that does not fit closes the connection. |
| Connections | 16 |
| Handshake / authentication / pairing timeouts | 5 s / 30 s / 2 min |

## Error codes

`malformed_request`, `unsupported_version`, `message_too_large`, `invalid_number`,
`unauthenticated`, `auth_failed`, `pairing_denied`, `pairing_timeout`, `pairing_unavailable`,
`forbidden`, `unknown_method`, `unknown_event_family`, `invalid_params`, `rate_limited`,
`not_found`, `unavailable`, `internal_error`.

## Logs

The server logs connection ids, client ids, method names and error codes. It never logs tokens,
notification titles or bodies.

## Client example (C#)

```csharp
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

using var ws = new ClientWebSocket();
await ws.ConnectAsync(new Uri("ws://127.0.0.1:47830/kineforge/v1"), default);

async Task<JsonObject> Call(string method, JsonObject? p = null)
{
    var req = new JsonObject { ["version"] = 1, ["requestId"] = Guid.NewGuid().ToString("N"), ["method"] = method, ["params"] = p };
    await ws.SendAsync(Encoding.UTF8.GetBytes(req.ToJsonString()), WebSocketMessageType.Text, true, default);
    var buf = new byte[1 << 20];
    while (true)
    {
        var r = await ws.ReceiveAsync(buf, default);   // messages here are small; real clients should loop until EndOfMessage
        var msg = JsonNode.Parse(buf.AsSpan(0, r.Count))!.AsObject();
        if (msg["event"] is null) return msg;           // skip events
    }
}

// First run: pair and keep clientId + token somewhere private (e.g. DPAPI-protected).
// var paired = await Call("auth.pair", new() { ["name"] = "My Tool", ["scopes"] = new JsonArray("send.notifications") });
var auth = await Call("auth.token", new() { ["clientId"] = savedClientId, ["token"] = savedToken });
if (!(bool)auth["ok"]!) throw new Exception((string)auth["error"]!["code"]!);

var sent = await Call("notification.send", new() { ["title"] = "Render finished", ["urgency"] = "normal", ["dedupeKey"] = "render" });
Console.WriteLine(sent["result"]!["outcome"]);
```
