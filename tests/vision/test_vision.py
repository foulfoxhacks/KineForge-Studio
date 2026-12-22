"""KineForge.Vision tests. No camera is opened: helpers are tested directly and the program is
run on a generated video file. Usage: python test_vision.py [path to KineForge.Vision.exe]
SPDX-License-Identifier: Apache-2.0
"""
import json
import math
import os
import subprocess
import sys
import tempfile
import unittest
from types import SimpleNamespace as P

import cv2
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
SCRIPT = os.path.join(HERE, "..", "..", "apps", "vision-host", "kineforge_vision.py")
sys.path.insert(0, os.path.dirname(SCRIPT))
import kineforge_vision as v  # noqa: E402

PROGRAM = [sys.argv.pop(1)] if len(sys.argv) > 1 and os.path.exists(sys.argv[1]) else [sys.executable, SCRIPT]


def events(*args):
    r = subprocess.run(PROGRAM + list(args), capture_output=True, text=True, timeout=100)
    return r.returncode, [json.loads(l) for l in r.stdout.splitlines() if l.startswith("{")]


class Helpers(unittest.TestCase):
    def test_lighting(self):
        noise = np.random.default_rng(1).integers(-40, 40, (48, 64))
        img = lambda m: np.clip(m + noise, 0, 255).astype(np.uint8)
        self.assertEqual("good", v.lighting(img(128))["label"])
        self.assertEqual("too dark", v.lighting(np.full((48, 64), 8, np.uint8))["label"])
        self.assertEqual("overexposed", v.lighting(np.full((48, 64), 250, np.uint8))["label"])
        self.assertEqual("low contrast", v.lighting(np.full((48, 64), 128, np.uint8))["label"])
        self.assertLess(v.lighting(img(10))["factor"], v.lighting(img(128))["factor"])

    def test_occlusion(self):
        pts = [P(x=.5, y=.5, visibility=.9) for _ in range(33)]
        self.assertEqual(1, v.occlusion(pts)["visible"])
        pts[27].visibility = .1
        pts[31].y = 1.2
        o = v.occlusion(pts)
        self.assertEqual((["ankles"], ["feet"]), (o["hidden"], o["outside"]))
        self.assertAlmostEqual(.6, o["visible"])

    def test_placement_recovers_distance(self):
        for dist in (1.5, 2.5, 4.0):
            w, h, fov = 640, 480, 70
            fx = w / 2 / math.tan(math.radians(fov / 2))
            world = [P(x=0, y=0, z=0) for _ in range(33)]
            for i, (x, y) in {11: (.18, -.5), 12: (-.18, -.5), 23: (.1, 0), 24: (-.1, 0)}.items():
                world[i] = P(x=x, y=y, z=0)
            image = [P(x=.5 + p.x * fx / dist / w, y=.5 + p.y * fx / dist / h) for p in world]
            r = v.placement(world, image, w, h, fov)
            self.assertAlmostEqual(dist, r["distance"], 6)
            self.assertAlmostEqual(0, r["pitchDeg"], 6)
        self.assertIsNone(v.placement([P(x=0, y=0, z=0)] * 33, [P(x=.5, y=.5)] * 33, 640, 480, 70))

    def test_governor_drops_frames_and_recovers(self):
        g = v.RateGovernor(30)
        for _ in range(100):
            g.update(10)
        self.assertEqual(0, g.skip)
        for _ in range(100):
            g.update(80)
        self.assertGreaterEqual(g.skip, 2)
        for _ in range(100):
            g.update(10)
        self.assertEqual(0, g.skip)


class Program(unittest.TestCase):
    def test_self_test(self):
        code, ev = events("--self-test")
        self.assertEqual(0, code, ev)
        self.assertTrue(ev[-1]["ok"] and ev[-1]["modelLoaded"])

    def test_file_source(self):
        with tempfile.TemporaryDirectory() as d:
            f = os.path.join(d, "blank.avi")
            w = cv2.VideoWriter(f, cv2.VideoWriter_fourcc(*"MJPG"), 30, (320, 240))
            for i in range(40):
                w.write(np.full((240, 320, 3), 100 + i, np.uint8))
            w.release()
            code, ev = events("--source", f)
        self.assertEqual(0, code, ev)
        kinds = [e["event"] for e in ev]
        self.assertEqual(("started", "stopped"), (kinds[0], kinds[-1]))
        self.assertEqual("file", ev[0]["source"])
        self.assertEqual(40, ev[-1]["frames"])
        self.assertFalse(any(e.get("person") for e in ev))

    def test_missing_source_is_reported(self):
        code, ev = events("--source", "does-not-exist.avi")
        self.assertEqual(2, code)
        self.assertIn("could not be opened", ev[-1]["message"])


if __name__ == "__main__":
    unittest.main()
