"""KineForge - KineForge.Vision: webcam pose estimation with MediaPipe Pose Landmarker.

Runs independently of the engine. Captures frames, runs MediaPipe locally on the CPU and
publishes 33 *world* landmarks (meters) into shared memory "Local\\KineForge.Vision.v1"
(layout: engine/synchronization/shared_layout.hpp, CameraBlock). The engine reads the latest
snapshot when it is fresh and never waits for this process.

Privacy: frames are processed in memory only. Nothing is written to disk, nothing is sent
over the network. The optional --preview window shows the camera locally.

Status lines are printed to stdout as JSON for the desktop application.
SPDX-License-Identifier: Apache-2.0
"""
import argparse
import json
import math
import mmap
import os
import signal
import struct
import sys
import time

SHM_NAME = "Local\\KineForge.Vision.v1"
SHM_SIZE = 1024
MAGIC = 0x4353464B
VERSION = 1
LANDMARKS = 33
STATUS_IDLE, STATUS_RUNNING, STATUS_ERROR, STATUS_NO_CAMERA = 0, 1, 2, 3

running = True


def emit(**kw):
    print(json.dumps(kw), flush=True)


def resource_path(rel):
    base = getattr(sys, "_MEIPASS", None)
    candidates = []
    if base:
        candidates.append(os.path.join(base, rel))
    here = os.path.dirname(os.path.abspath(sys.argv[0]))
    candidates += [os.path.join(here, rel), os.path.join(here, "..", rel),
                   os.path.join(here, "..", "..", rel)]
    for c in candidates:
        if os.path.exists(c):
            return os.path.abspath(c)
    return None


# ---------------------------------------------------------------- image and pose health
def lighting(gray):
    """Exposure of a grayscale image: mean and spread (0..1), a label and a confidence factor."""
    mean = float(gray.mean()) / 255.0
    spread = float(gray.std()) / 255.0
    if mean < 0.12:
        return dict(mean=mean, contrast=spread, label="too dark", factor=0.4)
    if mean > 0.92:
        return dict(mean=mean, contrast=spread, label="overexposed", factor=0.4)
    if mean < 0.22:
        return dict(mean=mean, contrast=spread, label="dim", factor=0.75)
    if spread < 0.05:
        return dict(mean=mean, contrast=spread, label="low contrast", factor=0.7)
    return dict(mean=mean, contrast=spread, label="good", factor=1.0)


BODY = {"shoulders": (11, 12), "hips": (23, 24), "knees": (25, 26), "ankles": (27, 28), "feet": (31, 32)}


def occlusion(image_landmarks, min_visibility=0.5):
    """Body parts that are hidden or outside the picture, and the share of parts that are usable."""
    hidden, outside = [], []
    for name, ids in BODY.items():
        pts = [image_landmarks[i] for i in ids]
        if any(not (0 <= p.x <= 1 and 0 <= p.y <= 1) for p in pts):
            outside.append(name)
        elif min((1.0 if p.visibility is None else p.visibility) for p in pts) < min_visibility:
            hidden.append(name)
    return dict(hidden=hidden, outside=outside, visible=1 - (len(hidden) + len(outside)) / len(BODY))


def placement(world, image, width, height, fov_deg):
    """Distance to the person (from the horizontal field of view) and apparent body tilt.

    The tilt equals the camera's pitch/roll only while the person stands upright.
    """
    fx = width / 2 / math.tan(math.radians(fov_deg) / 2)
    top = [(world[11].x + world[12].x) / 2, (world[11].y + world[12].y) / 2, (world[11].z + world[12].z) / 2]
    low = [(world[23].x + world[24].x) / 2, (world[23].y + world[24].y) / 2, (world[23].z + world[24].z) / 2]
    v = [t - l for t, l in zip(top, low)]
    size_m = math.hypot(v[0], v[1])
    du = ((image[11].x + image[12].x) - (image[23].x + image[24].x)) / 2 * width
    dv = ((image[11].y + image[12].y) - (image[23].y + image[24].y)) / 2 * height
    size_px = math.hypot(du, dv)
    if size_px < 4 or size_m < 0.05:
        return None
    return dict(distance=fx * size_m / size_px, pitchDeg=math.degrees(math.atan2(v[2], -v[1])),
                rollDeg=math.degrees(math.atan2(v[0], -v[1])))


class RateGovernor:
    """Chooses how many captured frames to skip so that inference keeps up with the camera."""

    def __init__(self, capture_fps):
        self.budget = 1000.0 / max(1, capture_fps)
        self.avg = 0.0
        self.skip = 0

    def update(self, infer_ms):
        self.avg = infer_ms if self.avg == 0 else self.avg + (infer_ms - self.avg) * 0.1
        need = math.ceil(self.avg / (0.85 * self.budget)) - 1
        if need > self.skip or self.avg < 0.7 * self.budget * max(1, self.skip):   # hysteresis
            self.skip = min(max(0, need), 5)
        return self.skip


class SharedCamera:
    """Seqlock writer for CameraBlock. seq is odd while a write is in progress."""

    def __init__(self):
        self.m = mmap.mmap(-1, SHM_SIZE, tagname=SHM_NAME, access=mmap.ACCESS_WRITE)
        self.seq = struct.unpack_from("<I", self.m, 8)[0] & ~1
        self.frame = 0

    def write(self, status, cam_index=0, width=0, height=0, fps=0.0, infer_ms=0.0, landmarks=None, factor=1.0):
        self.seq += 1
        struct.pack_into("<I", self.m, 8, self.seq)            # odd: writing
        detected = 1 if landmarks else 0
        if landmarks:
            self.frame += 1
        struct.pack_into("<IIIIQQffIIIIII", self.m, 0, MAGIC, VERSION, self.seq, LANDMARKS,
                         self.frame, time.perf_counter_ns(), fps, infer_ms, detected,
                         cam_index, width, height, status, 0)
        if landmarks:
            f = max(0.0, min(1.0, factor))
            buf = bytearray(LANDMARKS * 20)
            for i, lm in enumerate(landmarks[:LANDMARKS]):
                vis = getattr(lm, "visibility", None)
                pres = getattr(lm, "presence", None)
                struct.pack_into("<5f", buf, i * 20, lm.x, lm.y, lm.z,
                                 f if vis is None else f * float(vis), 1.0 if pres is None else float(pres))
            self.m[64:64 + len(buf)] = bytes(buf)
        self.seq += 1
        struct.pack_into("<I", self.m, 8, self.seq)            # even: consistent

    def close(self):
        try:
            self.write(STATUS_IDLE)
            self.m.close()
        except Exception:
            pass


def list_cameras(max_index=6):
    import cv2
    found = []
    for i in range(max_index):
        cap = cv2.VideoCapture(i, cv2.CAP_DSHOW)
        if cap.isOpened():
            w = int(cap.get(cv2.CAP_PROP_FRAME_WIDTH))
            h = int(cap.get(cv2.CAP_PROP_FRAME_HEIGHT))
            found.append({"index": i, "width": w, "height": h})
        cap.release()
    return found


def lighting_unknown():
    return dict(mean=0.0, contrast=0.0, label="unknown", factor=1.0)


def run(args):
    import cv2
    import mediapipe as mp
    from mediapipe.tasks import python as mp_python
    from mediapipe.tasks.python import vision

    shm = SharedCamera()
    model = args.model or resource_path(os.path.join("assets", "models", "pose_landmarker_full.task"))
    if not model or not os.path.exists(model):
        emit(event="error", message="Pose model not found (assets/models/pose_landmarker_full.task)")
        shm.write(STATUS_ERROR)
        return 3

    from_file = bool(args.source)
    cap = cv2.VideoCapture(args.source) if from_file else cv2.VideoCapture(args.camera, cv2.CAP_DSHOW)
    if not cap.isOpened():
        emit(event="error", message=f"Video file {args.source} could not be opened" if from_file else f"Camera {args.camera} could not be opened")
        shm.write(STATUS_NO_CAMERA, args.camera)
        return 2
    if not from_file:
        cap.set(cv2.CAP_PROP_FRAME_WIDTH, args.width)
        cap.set(cv2.CAP_PROP_FRAME_HEIGHT, args.height)
        cap.set(cv2.CAP_PROP_FPS, args.fps)
        cap.set(cv2.CAP_PROP_BUFFERSIZE, 1)   # latest frame, minimal latency
    width = int(cap.get(cv2.CAP_PROP_FRAME_WIDTH))
    height = int(cap.get(cv2.CAP_PROP_FRAME_HEIGHT))

    delegate = mp_python.BaseOptions.Delegate.GPU if args.gpu else mp_python.BaseOptions.Delegate.CPU
    try:
        options = vision.PoseLandmarkerOptions(
            base_options=mp_python.BaseOptions(model_asset_path=model, delegate=delegate),
            running_mode=vision.RunningMode.VIDEO, num_poses=1,
            min_pose_detection_confidence=0.5, min_pose_presence_confidence=0.5,
            min_tracking_confidence=0.5)
        landmarker = vision.PoseLandmarker.create_from_options(options)
    except Exception as e:
        if args.gpu:
            emit(event="warning", message=f"GPU delegate unavailable ({e}); using CPU")
            options.base_options = mp_python.BaseOptions(model_asset_path=model, delegate=mp_python.BaseOptions.Delegate.CPU)
            landmarker = vision.PoseLandmarker.create_from_options(options)
        else:
            raise

    emit(event="started", camera=args.camera, width=width, height=height, model=os.path.basename(model),
         delegate="gpu" if args.gpu else "cpu", source="file" if from_file else "camera")
    governor = RateGovernor(args.fps)
    light, occ, place = lighting_unknown(), None, None
    skipped = 0
    t0 = time.perf_counter()
    last_ts = -1
    frames = 0
    total = 0
    fps = 0.0
    fps_window = time.perf_counter()
    last_status = 0.0
    failures = 0
    while running:
        # Inference slower than the camera: drop whole frames instead of building up delay.
        if skipped < governor.skip and not from_file:
            skipped += 1
            cap.grab()
            continue
        skipped = 0
        ok, frame = cap.read()
        if not ok and from_file:
            break
        if not ok:
            failures += 1
            if failures > 30:
                emit(event="error", message="Camera stopped delivering frames")
                shm.write(STATUS_ERROR, args.camera, width, height)
                break
            time.sleep(0.01)
            continue
        failures = 0
        if args.mirror:
            frame = cv2.flip(frame, 1)
        rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
        image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
        ts = int((time.perf_counter() - t0) * 1000)
        if ts <= last_ts:
            ts = last_ts + 1
        last_ts = ts
        ti = time.perf_counter()
        result = landmarker.detect_for_video(image, ts)
        infer_ms = (time.perf_counter() - ti) * 1000.0
        world = result.pose_world_landmarks[0] if result.pose_world_landmarks else None
        governor.update(infer_ms)
        frames += 1
        total += 1
        if total % 15 == 1:
            light = lighting(cv2.cvtColor(cv2.resize(frame, (64, 48)), cv2.COLOR_BGR2GRAY))
        if world:
            image_lm = result.pose_landmarks[0]
            occ = occlusion(image_lm)
            place = placement(world, image_lm, width, height, args.fov)
        else:
            occ = place = None
        now = time.perf_counter()
        if now - fps_window >= 1.0:
            fps = frames / (now - fps_window)
            frames = 0
            fps_window = now
        shm.write(STATUS_RUNNING, args.camera, width, height, fps, infer_ms, world, light["factor"])
        if now - last_status >= 2.0:
            emit(event="status", fps=round(fps, 1), inferenceMs=round(infer_ms, 2), person=world is not None,
                 lighting=light["label"], brightness=round(light["mean"], 3), confidenceFactor=light["factor"],
                 hidden=occ["hidden"] if occ else [], outside=occ["outside"] if occ else [],
                 visible=round(occ["visible"], 2) if occ else 0.0, skippedFrames=governor.skip,
                 distance=round(place["distance"], 2) if place else None,
                 tiltDeg=round(place["pitchDeg"], 1) if place else None)
            last_status = now
        if args.preview:
            if result.pose_landmarks:
                for lm in result.pose_landmarks[0]:
                    cv2.circle(frame, (int(lm.x * width), int(lm.y * height)), 3, (80, 220, 255), -1)
            cv2.putText(frame, f"{fps:.0f} fps  {infer_ms:.0f} ms  (preview only - nothing is recorded)",
                        (10, 24), cv2.FONT_HERSHEY_SIMPLEX, 0.55, (255, 255, 255), 1)
            cv2.imshow("KineForge - camera preview", frame)
            if cv2.waitKey(1) & 0xFF == 27:
                break
        if args.duration and now - t0 > args.duration:
            break
    cap.release()
    landmarker.close()
    if args.preview:
        cv2.destroyAllWindows()
    shm.close()
    emit(event="stopped", frames=total)
    return 0


def self_test():
    """Verifies MediaPipe + model load and the shared-memory writer without a camera."""
    import numpy as np
    import mediapipe as mp
    from mediapipe.tasks import python as mp_python
    from mediapipe.tasks.python import vision
    model = resource_path(os.path.join("assets", "models", "pose_landmarker_full.task"))
    assert model, "model not found"
    opts = vision.PoseLandmarkerOptions(base_options=mp_python.BaseOptions(model_asset_path=model),
                                        running_mode=vision.RunningMode.IMAGE, num_poses=1)
    lm = vision.PoseLandmarker.create_from_options(opts)
    img = mp.Image(image_format=mp.ImageFormat.SRGB, data=np.zeros((256, 256, 3), dtype=np.uint8))
    t = time.perf_counter()
    res = lm.detect(img)
    ms = (time.perf_counter() - t) * 1000
    lm.close()
    shm = SharedCamera()
    shm.write(STATUS_IDLE)
    magic, ver = struct.unpack_from("<II", shm.m, 0)
    shm.close()
    ok = magic == MAGIC and ver == VERSION
    emit(event="selftest", ok=ok, modelLoaded=True, inferenceMs=round(ms, 2),
         personOnBlankImage=bool(res.pose_world_landmarks), mediapipe=mp.__version__)
    return 0 if ok else 1


def main():
    p = argparse.ArgumentParser(description="KineForge camera host (MediaPipe Pose)")
    p.add_argument("--camera", type=int, default=0)
    p.add_argument("--width", type=int, default=640)
    p.add_argument("--height", type=int, default=480)
    p.add_argument("--fps", type=int, default=30)
    p.add_argument("--model", default=None)
    p.add_argument("--source", default=None, help="process a video file instead of a camera")
    p.add_argument("--fov", type=float, default=70.0, help="horizontal field of view in degrees, for the distance estimate")
    p.add_argument("--gpu", action="store_true", help="try the MediaPipe GPU delegate (falls back to CPU)")
    p.add_argument("--mirror", action="store_true")
    p.add_argument("--preview", action="store_true", help="show a local preview window (never recorded)")
    p.add_argument("--duration", type=float, default=0)
    p.add_argument("--list", action="store_true", help="list cameras as JSON and exit")
    p.add_argument("--self-test", action="store_true")
    args = p.parse_args()

    def stop(*_):
        global running
        running = False
    signal.signal(signal.SIGINT, stop)
    signal.signal(signal.SIGTERM, stop)
    if hasattr(signal, "SIGBREAK"):
        signal.signal(signal.SIGBREAK, stop)

    try:
        if args.list:
            emit(event="cameras", cameras=list_cameras())
            return 0
        if args.self_test:
            return self_test()
        return run(args)
    except Exception as e:  # report, never hang
        emit(event="error", message=str(e))
        return 1


if __name__ == "__main__":
    sys.exit(main())
