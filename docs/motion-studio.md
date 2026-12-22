# Motion Studio

Motion Studio records tracking sessions and lets you replay, analyse, compare and export them.

## What a recording contains

A recording (`.kfrec`) stores the **inputs** of each frame: headset, controller and tracker poses,
and camera landmarks as joint positions. It never contains camera images. Next to it,
`<name>.kfrec.json` stores the profile used while recording and your markers, so a replay uses the
same settings and produces the same result every time.

Recordings live in the `recordings` folder of your [data folder](getting-started.md#where-your-data-lives).
Recordings from FullBody Studio (`.fbsrec`) still play.

## Record

Press **Record** on the Motion Studio or Live Tracking page, move, then press it again. While
recording, **Add note** places a marker at the current frame.

## Replay

Choose a recording and press **Open**. The engine switches to replay mode and the skeleton shows
the recording. Use play/pause, step one frame back or forward, seek on the timeline, and change
the speed (0.1× to 4×). **Close** returns the engine to stopped.

Replays are never sent to SteamVR. They are sent to VRChat OSC if that output is on; the VRChat
OSC page warns you when this happens.

## Analyse and compare

**Analyse** runs the whole recording through the estimator and shows:

- the [motion quality score](motion-quality.md) and its components;
- a score per joint (jitter, rotation jitter, dropout, confidence);
- events: tracking losses and recoveries, pose changes, and your markers.

**Compare** analyses a second recording with the same method and shows the differences, for
example before and after changing a setting.

**Export report** saves the analysis as JSON.

## Export motion

Exports the estimated skeleton of a recording:

| Format | Contents |
|---|---|
| BVH | Animation for Blender, MotionBuilder and other 3D tools, with a skeleton built from your body proportions |
| CSV | One row per joint per frame: frame, time, pose, joint, valid, source, confidence, position and rotation |
| JSON | The same data as structured JSON (`schemas/motion.schema.json`) |

## Command line

The engine can analyse and export without the app, using the active profile's settings:

```powershell
KineForge.Engine.exe --analyze  <recording.kfrec> <report.json>
KineForge.Engine.exe --export   <recording.kfrec> bvh|csv|json <output-file>
```

Both print a one-line JSON result and exit with code 0 on success. They can run while the live
engine is running.
