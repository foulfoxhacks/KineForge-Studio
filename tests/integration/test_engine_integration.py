"""KineForge - engine integration test (real process, real IPC, real UDP).

Launches KineForge.Engine.exe in simulation mode with an isolated data directory and checks:
  * named-pipe control protocol (ping, status, setProfile, getProfile, calibrate height)
  * pose shared memory (seqlock, magic, joint records, simulated flag)
  * VRChat OSC packets on a private UDP port (addresses, type tags, Unity conversion)
  * network tracker input over UDP (KineForge native format) overriding the estimate
  * SteamVR mask stays 0 in simulation (no fake data to SteamVR)
  * deterministic replay recording via the control channel
Run:  python tests/integration/test_engine_integration.py <path-to-KineForge.Engine.exe>
"""
import json
import mmap
import os
import socket
import struct
import subprocess
import sys
import tempfile
import time

PIPE = r"\\.\pipe\KineForge.Engine.v1"
OSC_PORT = 39100
VMC_PORT = 39120
NET_PORT = 39110
failures = []


def check(cond, msg):
    print(("  PASS  " if cond else "  FAIL  ") + msg)
    if not cond:
        failures.append(msg)


class Pipe:
    def __init__(self):
        for _ in range(50):
            try:
                self.f = open(PIPE, "r+b", buffering=0)
                return
            except OSError:
                time.sleep(0.1)
        raise RuntimeError("engine pipe not available")

    def call(self, obj):
        self.f.write((json.dumps(obj) + "\n").encode())
        buf = b""
        while not buf.endswith(b"\n"):
            b = self.f.read(1)
            if not b:   # the engine closed the pipe: fail instead of looping forever
                raise ConnectionError(f"engine closed the pipe before replying to {obj.get('cmd')!r}")
            buf += b
        return json.loads(buf)


def read_pose():
    m = mmap.mmap(-1, 1024, tagname="Local\\KineForge.Pose.v1", access=mmap.ACCESS_READ)
    for _ in range(20):
        s1 = struct.unpack_from("<I", m, 8)[0]
        data = bytes(m[:1024])
        s2 = struct.unpack_from("<I", m, 8)[0]
        if s1 == s2 and s1 % 2 == 0:
            break
    m.close()
    magic, ver, seq, njoints, frame, ts, state, pose, pconf, hz = struct.unpack_from("<IIIIQQIIff", data, 0)
    flags, svr_mask = struct.unpack_from("<II", data, 56)
    joints = []
    for j in range(njoints):
        px, py, pz, qw, qx, qy, qz, conf, src, valid = struct.unpack_from("<8fBB", data, 128 + 36 * j)
        joints.append(dict(p=(px, py, pz), q=(qw, qx, qy, qz), conf=conf, src=src, valid=valid))
    return dict(magic=magic, version=ver, frame=frame, state=state, pose=pose, hz=hz, flags=flags,
                steamvr_mask=svr_mask, joints=joints)


def parse_osc(data):
    end = data.index(b"\0")
    addr = data[:end].decode()
    off = (end + 4) & ~3
    tend = data.index(b"\0", off)
    tags = data[off:tend].decode()
    off = (tend + 4) & ~3
    vals = []
    for t in tags[1:]:
        if t == "f":
            vals.append(struct.unpack_from(">f", data, off)[0]); off += 4
    return addr, tags, vals


def osc_msg(addr, floats):
    def pad(b):
        return b + b"\0" * (4 - len(b) % 4)
    return pad(addr.encode()) + pad(("," + "f" * len(floats)).encode()) + b"".join(struct.pack(">f", f) for f in floats)


def main(exe):
    work = tempfile.mkdtemp(prefix="kf_it_")
    env = dict(os.environ, KINEFORGE_DATA_DIR=os.path.join(work, "KineForge"))
    profile = json.load(open(os.path.join(os.path.dirname(__file__), "..", "..", "profiles", "default.json")))
    profile["outputs"]["vrchatOsc"]["port"] = OSC_PORT
    profile["outputs"]["vrchatOsc"]["rateHz"] = 90
    profile["inputs"]["network"]["enabled"] = True
    profile["inputs"]["network"]["port"] = NET_PORT
    profile["outputs"]["steamvr"]["enabled"] = True
    profile["outputs"]["vmc"] = {"enabled": True, "host": "127.0.0.1", "port": VMC_PORT, "rateHz": 60}
    ppath = os.path.join(work, "it-profile.json")
    json.dump(profile, open(ppath, "w"))

    rx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    rx.bind(("127.0.0.1", OSC_PORT))
    rx.settimeout(2.0)

    vx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    vx.bind(("127.0.0.1", VMC_PORT))
    vx.settimeout(2.0)

    # The control pipe and shared memory have fixed names. If a KineForge engine is already running
    # (the user's own), this test would send its commands to that engine and change real settings.
    if os.path.basename(PIPE) in os.listdir("\\\\.\\pipe\\"):
        print("ERROR  a KineForge engine is already running on this PC (its control pipe exists).")
        print("       Close KineForge (Studio and the engine) and run the test again.")
        sys.exit(2)

    proc = subprocess.Popen([exe, "--simulate", "--profile", ppath], env=env,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    try:
        pipe = Pipe()
        print("[control channel]")
        r = pipe.call({"cmd": "ping", "id": 7})
        check(r.get("ok") and r.get("id") == 7, "ping round-trip with request id")
        time.sleep(1.5)
        st = pipe.call({"cmd": "status"})
        check(st["mode"] == "simulation", "engine reports simulation mode")
        check(st["simulated"] is True, "status flags simulated data")
        check(80 <= st["stats"]["loopHz"] <= 100, f"loop rate ~90 Hz (measured {st['stats']['loopHz']:.1f})")
        check(st["stats"]["estimateMsAvg"] < 10, f"estimate time < 10 ms (measured {st['stats']['estimateMsAvg']:.4f} ms)")
        r = pipe.call({"cmd": "calibrate", "type": "height", "height": 1.80})
        check(r["ok"], "height calibration accepted")
        prof = pipe.call({"cmd": "getProfile"})["profile"]
        check(abs(prof["body"]["height"] - 1.80) < 1e-4 and prof["body"]["heightSource"] == "user", "profile reflects entered height")
        check(os.path.exists(os.path.join(work, "KineForge", "active-profile.json")), "active profile persisted to data dir")
        r = pipe.call({"cmd": "calibrate", "type": "height", "height": 3.5})
        check(not r["ok"], "implausible height rejected")
        r = pipe.call({"cmd": "bogus"})
        check(not r["ok"], "unknown command rejected")

        print("[shared memory]")
        p = read_pose()
        check(p["magic"] == 0x5053464B and p["version"] == 1, "pose block magic/version")
        check(p["state"] == 2 and (p["flags"] & 1), "pose block marks simulation")
        check(p["steamvr_mask"] == 0, "SteamVR mask is 0 in simulation (no fake trackers)")
        hips = p["joints"][4]
        check(hips["valid"] == 1 and 0.5 < hips["p"][1] < 1.2, f"hips valid at plausible height ({hips['p'][1]:.2f} m)")
        f1 = p["frame"]; time.sleep(0.3); f2 = read_pose()["frame"]
        check(f2 - f1 >= 20, f"frames advancing ({f2 - f1} in 0.3 s)")

        print("[VRChat OSC output]")
        addrs = {}
        t_end = time.time() + 1.0
        while time.time() < t_end:
            data, _ = rx.recvfrom(2048)
            a, tags, vals = parse_osc(data)
            addrs.setdefault(a, (tags, vals))
        check("/tracking/trackers/1/position" in addrs, "hip position packets received")
        check("/tracking/trackers/1/rotation" in addrs, "hip rotation packets received")
        check("/tracking/trackers/2/position" in addrs and "/tracking/trackers/3/position" in addrs, "feet packets received")
        check(all(t == ",fff" for t, _ in addrs.values()), "all tracker messages typed ,fff")
        check("/tracking/trackers/4/position" not in addrs, "disabled slots are not sent")

        print("[VMC output]")
        data, _ = vx.recvfrom(2048)
        check(data.startswith(b"#bundle") and b"/VMC/Ext/" in data and len(data) <= 1400, "VMC bundle received")

        print("[network tracker input]")
        tx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        for _ in range(60):
            tx.sendto(osc_msg("/kineforge/joint/Chest", [0.33, 1.25, -0.1, 1, 0, 0, 0, 0.95]), ("127.0.0.1", NET_PORT))
            time.sleep(0.011)
        p = read_pose()
        chest = p["joints"][3]
        check(chest["src"] == 4, f"chest source = PhysicalTracker (got {chest['src']})")
        check(abs(chest["p"][0] - 0.33) < 0.05, f"chest follows network tracker x ({chest['p'][0]:.3f})")
        st = pipe.call({"cmd": "status"})
        check(st['network']['packets'] >= 60, f"network packets counted ({st['network']})")

        ov = pipe.call({"cmd": "overlay"})
        cj = ov["joints"][3]
        check(cj["raw"] and cj["fused"] and cj["sources"][0]["positionShare"] == 1.0, "overlay shows raw, fused and attribution")
        check(len(ov["feet"]) == 2 and ov["feet"][0]["state"] in ("flat", "swing", "heel", "toe"), "overlay shows foot contact")
        time.sleep(1.2)
        ov = pipe.call({"cmd": "overlay"})
        check(ov["joints"][3]["source"] == "Estimated" and ov["joints"][3]["recovery"] == "untracked", "lost tracker ends as an estimate, not as stale data")
        q = pipe.call({"cmd": "quality"})["quality"]
        check(q["score"] is not None and 0 <= q["score"] <= 100, f"quality score reported ({q['score']})")

        print("[recording / replay]")
        rec = os.path.join(work, "it.kfrec")
        check(pipe.call({"cmd": "record", "action": "start", "file": rec})["ok"], "recording started")
        time.sleep(0.5)
        check(pipe.call({"cmd": "marker", "text": "halfway"})["ok"], "marker accepted while recording")
        time.sleep(0.5)
        r = pipe.call({"cmd": "record", "action": "stop"})
        check(r["ok"] and r["frames"] > 60, f"recording captured {r.get('frames')} frames")
        r = pipe.call({"cmd": "setMode", "mode": "replay", "file": rec})
        check(r["ok"], "replay mode accepted")
        time.sleep(0.5)
        check(read_pose()["state"] == 3, "pose block reports replay state")
        def at(n):
            pipe.call({"cmd": "replayControl", "action": "seek", "frame": n})
            o = pipe.call({"cmd": "overlay"})
            return o["replay"]["frame"], [j["final"] for j in o["joints"]]
        pipe.call({"cmd": "replayControl", "action": "pause"})
        a = at(50); at(20); b = at(50)
        check(a[0] == 50 and a == b, "seeking away and back reproduces the frame exactly")
        r = pipe.call({"cmd": "replayControl", "action": "step", "frames": 1})
        check(r["replay"]["frame"] == 51 and r["replay"]["paused"], "single-frame step")
        for args, name in ((["--analyze", rec, os.path.join(work, "a.json")], "analyze"),
                           (["--export", rec, "bvh", os.path.join(work, "a.bvh")], "export")):
            c = subprocess.run([exe] + args, env=env, capture_output=True, text=True, timeout=30)
            check(c.returncode == 0 and json.loads(c.stdout)["ok"], f"offline {name} works beside the running engine {c.stdout.strip()[:0]}")
        rep = json.load(open(os.path.join(work, "a.json")))
        check(any(e.get("text") == "halfway" for e in rep["events"]), "marker survives into the analysis")
        r = pipe.call({"cmd": "setMode", "mode": "replay", "file": os.path.join(work, "missing.kfrec")})
        check(not r["ok"], "missing replay file rejected")

        print("[osc monitor / events]")
        mon = pipe.call({"cmd": "oscMonitor"})
        check(mon["ok"] and len(mon["messages"]) > 0, "OSC monitor has sampled messages")

        t0 = time.monotonic()
        try:
            r = pipe.call({"cmd": "shutdown"})
            check(r["ok"], "shutdown acknowledged")
        except (OSError, ValueError) as e:
            check(False, f"shutdown acknowledged ({e!r})")
        # Generous limit: this test runs in parallel with the native and .NET suites, so a loaded
        # machine can take longer than the engine's usual well-under-a-second shutdown.
        try:
            proc.wait(timeout=30)
            check(proc.returncode == 0, f"engine exited cleanly (exit code {proc.returncode}, {time.monotonic() - t0:.1f} s)")
        except subprocess.TimeoutExpired:
            check(False, "engine exited within 30 s of shutdown")
    finally:
        if proc.poll() is None:
            proc.kill()
    print()
    print("RESULT:", "FAILED" if failures else "ALL PASSED", f"({len(failures)} failures)")
    return 1 if failures else 0


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "build/KineForge.Engine.exe"))
    except Exception:
        # Print to stdout too: build.ps1 runs this in a background job whose log keeps only stdout.
        import traceback
        traceback.print_exc(file=sys.stdout)
        print("RESULT: FAILED (exception)")
        sys.exit(1)
