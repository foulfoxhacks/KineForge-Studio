# KineForge Spatial: OBS control (MEDIA-05)

`integrations/obs/KineForge.Obs` talks to OBS Studio through obs-websocket 5, which is built into
OBS 28 and later (OBS → Tools → WebSocket Server Settings). Tests: `tests/dotnet/KineForge.Obs.Tests`.

**Status: tested against a small server written from the protocol document, not against a running OBS.**
OBS was not installed on the machine used to build this.

## Source
Protocol: github.com/obsproject/obs-websocket/blob/master/docs/generated/protocol.md (checked December
2026): subprotocol `obswebsocket.json`; opcodes Hello 0, Identify 1, Identified 2, Event 5, Request 6,
RequestResponse 7; authentication `base64(SHA256(base64(SHA256(password + salt)) + challenge))`;
close code 4009 for a failed authentication; event subscriptions Scenes (1 << 2) and Outputs (1 << 6).
The port 4455 is the default shown in OBS's settings and can be changed in Studio.

## Behaviour
- Connects only when the user presses Connect in Studio, and only to this PC (`localhost`, `127.0.0.1`,
  `::1`). obs-websocket is unencrypted, so other hosts are refused.
- The password is never sent: only the challenge response. It is saved only when "Remember" is ticked,
  encrypted with DPAPI for the current Windows user (`ObsPasswordProtected` in the Spatial state file).
- Scenes, recording and streaming change only on a button press. Going live needs the "I want to go
  live" box in Studio, or two presses of Go live within 4 seconds on the media panel in VR. The pipe
  command `obs.stream` refuses `on: true` without `confirm: true`.
- Scene, recording and streaming state follow OBS events, so changes made in OBS show up.

## Not done
Remote OBS on another PC, audio sources, replay buffer, virtual camera.
