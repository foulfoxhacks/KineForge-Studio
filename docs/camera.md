# Camera tracking

KineForge Vision (`vision\KineForge.Vision.exe`) tracks your body with a normal webcam using Google
MediaPipe Pose Landmarker. It runs as its own process, entirely on your PC.

## Privacy

- Frames are processed in memory and discarded. **No video or images are ever saved.**
- Nothing is sent over the network.
- A preview window is only shown if you turn on **Show preview window**, and it is never recorded.
- Recordings made in Motion Studio contain joint positions only, never camera images.

## Set up

1. Put the camera where it sees your whole body, about 2-3 m away, at roughly hip height. Even
   lighting and a plain background help.
2. Open **Camera Tracking** and press **Find cameras**. Note the index of your camera.
3. Choose the index, resolution and frame rate. 640×480 at 30 fps is a good start.
4. Press **Start camera**. The status line shows frames per second, inference time and whether a
   person is detected.
5. Turn on **Use camera data in tracking** and choose which joints the camera may drive (hips,
   chest, knees, ankles and feet by default; elbows are off).
6. **Align the camera** (below). Camera joints are not useful until this is done.

## Alignment

The camera sees you in its own coordinate system. KineForge must know how that relates to
SteamVR's.

- **Align facing camera** (quick): stand facing the camera and press it. KineForge uses your
  headset's facing direction.
- **Precise alignment** (Calibration page): move both controllers slowly around your body for
  8 seconds while the camera sees you. KineForge fits the camera space to SteamVR space and
  reports the remaining error. It accepts the result when the error is 12 cm or less.

## Requirements and limits

- The camera skeleton is anchored to your headset, so camera tracking needs PC VR with SteamVR.
  It does not work with VRChat running natively on a Quest.
- The camera has the lowest weight of all sources (default 1, trackers 10). Real trackers always
  win for the joints they measure.
- Landmarks below **Minimum landmark visibility** (default 0.55) are ignored, so a leg hidden
  behind furniture falls back to estimation instead of jumping.
- **GPU inference** tries MediaPipe's GPU delegate and falls back to the CPU when it is not
  available.

Camera tracking is implemented and its components are tested without a camera; it has not yet
been verified across many webcams. See [feature status](feature-status.md).
