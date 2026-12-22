# KineForge Spatial: VRChat module

`integrations/vrchat/KineForge.Vrchat` implements `IVrchatOsc`
(`apps/shared/KineForge.Spatial.Contracts/Vrchat.cs`) for requirements VRC-01..04, VRC-06 and
VRC-07. Tests: `tests/dotnet/KineForge.Vrchat.Tests`.

**Status: built and unit-tested. Not yet tested against a running VRChat client.** VRChat was
not running while this was written, so live discovery of VRChat, the chatbox and avatar
parameters inside VRChat are **unverified**. See "What has been tested" below.

## Sources

| Fact | Source (checked December 2026) |
|---|---|
| VRChat receives OSC on UDP 9000 and sends on 9001 by default; `--osc=in:ip:out` overrides | docs.vrchat.com/docs/osc-overview |
| `/chatbox/input s b n`: text, send immediately (true) or open the keyboard (false), play the notification sound (defaults to true) | docs.vrchat.com/docs/osc-as-input-controller |
| `/chatbox/typing b`: typing indicator | same |
| Chatbox: 144 characters, at most 9 lines shown (new lines and word wrap) | same |
| `/avatar/parameters/<name>`, types Int, Bool, Float; `/avatar/change` carries the avatar id | docs.vrchat.com/docs/osc-avatar-parameters |
| VRChat implements OSCQuery since 2023.3.1 | docs.vrchat.com/docs/oscquery |
| VRChat sends to apps that advertise OSC and OSCQuery services whose tree contains `/avatar`; on Windows VRChat serves OSCQuery only to apps on the same machine | github.com/vrchat-community/osc/wiki/OSCQuery |
| OSCQuery: `_oscjson._tcp` service, HTTP JSON, `?HOST_INFO` with `NAME`, `OSC_IP`, `OSC_PORT`, `OSC_TRANSPORT` (absent means UDP), node attributes `FULL_PATH`, `CONTENTS`, `TYPE`, `ACCESS`, `VALUE` | github.com/Vidvox/OSCQueryProposal |

Not in VRChat's official docs:
- The `_osc._udp` service type and VRChat's service name prefix `VRChat-Client-` come from
  VRChat's own OSCQuery library (github.com/vrchat-community/vrc-oscquery-lib). The prefix is one
  constant (`OscQueryHostInfo.VrchatNamePrefix`).
- VRChat does not document a chatbox send rate. The 1.5 s minimum interval is KineForge's own
  choice, so that we never flood the chatbox.

## Behaviour

### Discovery (VRC-01)
- A minimal mDNS/DNS-SD client written for this module (`Mdns/`, no third-party code) browses
  `_oscjson._tcp.local` and `_osc._udp.local`. Queries go out from an ephemeral port (RFC 6762
  "legacy unicast": responders reply straight to it). The module also joins the shared mDNS port
  5353 with address reuse to hear multicast answers; if that fails, browsing still works and the
  reason is reported.
- For every `_oscjson._tcp` service it reads `?HOST_INFO` over HTTP. The OSC address is
  `OSC_IP`/`OSC_PORT` from HOST_INFO, else the paired `_osc._udp` service.
- **An endpoint is VRChat only when its HOST_INFO `NAME` starts with `VRChat-Client-`.** A port
  number never decides it. A manual target (`SetManualTarget`) is never marked as VRChat.
- The target is the manual target if set, else the first discovered VRChat client.
  `ClearManualTarget()` (on the concrete class) removes the manual target.
- No `/tracking/` traffic and no `/input/` traffic is ever sent (see Sending).

### Receiving (opt-in)
Avatar parameter types are read from VRChat's OSCQuery tree (`GET /avatar/parameters`) when the
module starts, when the target changes and every 10 s. That needs no listener.

To be told about avatar changes as they happen, VRChat must send to KineForge. That needs KineForge's
own OSCQuery service, so it is **off by default** (`ReceiveEnabled`, on the concrete class). When
turned on:
- a UDP receiver on `127.0.0.1` on a port the OS picks (never 9001, which VRChat and other apps use),
- a tiny OSCQuery HTTP server on `127.0.0.1` (OS-picked port) serving `HOST_INFO` and the tree
  `/avatar` with `/avatar/change` and `/avatar/parameters`,
- an mDNS advertisement `KineForge-XXXXXX` for `_oscjson._tcp` and `_osc._udp` with the loopback
  address, withdrawn with a goodbye packet when turned off.

VRChat then shows its notice that it will send data to the app; on `/avatar/change` the module
reads the avatar's parameters again. `ReceiveCapability` reports whether advertising works.

### Chatbox (VRC-02)
- `SendChatboxAsync(text, playSound)` sends `/chatbox/input` with `s` text, `T` (send immediately)
  and `T`/`F` (sound). It is only ever sent from an explicit call.
- Characters are counted as text elements (grapheme clusters, `StringInfo`): an emoji with
  modifiers or a flag is one character, as is a CJK character from any plane.
- `Denied` for: empty text, more than 144 characters, more than 9 lines (explicit new lines
  only; word wrap cannot be known here), a NUL character, or less than 1.5 s since the last send.
  `Unavailable` when there is no target.
- `/chatbox/typing` is limited to one change per 250 ms.

### Avatar parameters (VRC-03)
- `Mappings` are typed (`AvatarParameterMapping`). `MappingStatuses` (concrete class) gives each
  mapping's state and, when it is skipped, the reason: `Ready`, `Unvalidated` (avatar parameters
  not known, sent without validation), `Disabled`, `NotOnAvatar`, `TypeMismatch`, `InvalidName`
  (not a valid OSC address part, including `.`/`..` segments), `Duplicate`.
- `Publish(source, value)`: a null or non-finite value is never sent and drops any value still
  waiting. A value is sent only when it differs from the last sent value, at most every 100 ms per
  parameter; a newer value waiting for the interval replaces the older one and is sent when the
  interval has passed. Values published before a target exists are remembered and sent when one
  appears. A new avatar resends current values.
- Conversion to VRChat ranges: Bool is true at >= 0.5; Int is rounded and clamped to 0..255;
  Float is clamped to -1..1.

### Sending
Everything goes through `OutboundPolicy`, an allowlist: `/chatbox/input`, `/chatbox/typing`
and `/avatar/parameters/<name>`. Anything else, in particular `/tracking/...` (owned by the
KineForge engine), is refused with `Denied`.

### Inspector (VRC-06)
`InspectorEnabled` is off by default. When on, the module keeps the last 500 inbound and outbound
messages in memory. Turning it off clears the log. Nothing is written to disk, and chatbox text
is never stored: entries for `/chatbox/` only record its length in characters.

## What has been tested

| Check | How | Result |
|---|---|---|
| OSC encoding: round trip of i, f, s, T, F, N, b, h, d; exact bytes; nested bundles; malformed packets | unit tests | pass |
| Chatbox limits with emoji (ZWJ family, flags, skin tone), CJK (BMP and plane 2), combining marks; rate limit; lines | unit tests | pass |
| Mapping validation, change-only sending, rate bound, null never sent, conversion | unit tests | pass |
| Nothing under `/tracking/` sent, including a mapping named `../tracking/...` | unit tests | pass |
| OSCQuery HOST_INFO and `/avatar/parameters` parsing | unit tests on hand-written sample documents in the spec and VRChat format (not captures from VRChat) | pass |
| Own OSCQuery server over real HTTP on loopback; receiver on an OS-picked loopback port (not 9001) | unit tests | pass |
| mDNS on this Windows machine: one KineForge instance advertised, another found it over mDNS, read its HOST_INFO and listed it as **not** VRChat | manual smoke test, two module instances | pass |
| Discovery of a running VRChat client, chatbox in game, avatar parameters in game | needs VRChat | **not tested** |

## Limitations and open points
- Live behaviour against VRChat is unverified. In particular, whether VRChat accepts the loopback
  `A` record KineForge advertises (VRChat's own library does the same) is not confirmed.
- The sample OSCQuery documents in the tests were written by hand. Replace them with captures
  from VRChat (`curl http://127.0.0.1:<port>/?HOST_INFO`, `.../avatar/parameters`).
- IPv4 only for mDNS and sending.
- Avatar parameter types come from OSCQuery only. VRChat's per-avatar OSC config files are not read.
- Additions on the concrete `VrchatOscModule`, not in the contract: `ClearManualTarget`,
  `ReceiveEnabled`, `ReceiveCapability`, `ReceivePort`, `OscQueryPort`, `AdvertisedName`,
  `AvatarParametersKnown`, `AvatarParametersProblem`, `MappingStatuses`,
  `AvatarParametersChanged`, `LogCapacity`. `Vrchat.cs` is unchanged.
- No third-party packages: `THIRD_PARTY_NOTICES.md` needs no new entry.
