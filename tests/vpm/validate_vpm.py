"""Validates a VPM listing and installs its package the way VPM clients do: fetch the listing
over HTTP, check the package metadata, download the zip, verify zipSHA256, extract it into a
Unity project's Packages/<name> and record it in Packages/vpm-manifest.json.

Usage: python validate_vpm.py <dist/vpm> [unity project]
The listing's download URLs are mapped to a local HTTP server serving <dist/vpm>.
SPDX-License-Identifier: Apache-2.0
"""
import hashlib
import http.server
import io
import json
import os
import re
import sys
import threading
import urllib.request
import zipfile

SEMVER = re.compile(r"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$")
REQUIRED = ["name", "displayName", "version", "unity", "description", "url", "zipSHA256"]


def serve(directory):
    class Handler(http.server.SimpleHTTPRequestHandler):
        def __init__(self, *a, **k):
            super().__init__(*a, directory=directory, **k)

        def log_message(self, *a):
            pass

    srv = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    return srv


def main(vpm_dir, project):
    errors = []
    srv = serve(vpm_dir)
    base = f"http://127.0.0.1:{srv.server_port}"
    raw = urllib.request.urlopen(base + "/index.json").read()
    if raw.startswith(b"\xef\xbb\xbf"):
        errors.append("listing: starts with a UTF-8 byte order mark")
    listing = json.loads(raw.decode("utf-8-sig"))
    for k in ("name", "id", "url", "packages"):
        if k not in listing:
            errors.append(f"listing: missing '{k}'")
    installed = []
    for name, pkg in listing.get("packages", {}).items():
        for ver, m in pkg["versions"].items():
            for k in REQUIRED:
                if k not in m:
                    errors.append(f"{name}@{ver}: missing '{k}'")
            if m.get("name") != name or m.get("version") != ver:
                errors.append(f"{name}@{ver}: name/version do not match their keys")
            if not SEMVER.match(ver):
                errors.append(f"{name}@{ver}: version is not semver")
            if not re.match(r"^\d{4}\.\d+$", m.get("unity", "")):
                errors.append(f"{name}@{ver}: 'unity' must look like 2022.3")
            if not isinstance(m.get("vpmDependencies", {}), dict):
                errors.append(f"{name}@{ver}: vpmDependencies must be an object")
            if not m["url"].startswith("https://"):
                errors.append(f"{name}@{ver}: download URL must be https")
            data = urllib.request.urlopen(base + "/" + m["url"].rsplit("/", 1)[1]).read()
            if hashlib.sha256(data).hexdigest() != m["zipSHA256"]:
                errors.append(f"{name}@{ver}: zipSHA256 does not match the zip")
            z = zipfile.ZipFile(io.BytesIO(data))
            names = z.namelist()
            if "package.json" not in names:
                errors.append(f"{name}@{ver}: package.json is not at the zip root")
                continue
            inner = json.loads(z.read("package.json"))
            for k, v in inner.items():
                if m.get(k) != v:
                    errors.append(f"{name}@{ver}: listing '{k}' differs from package.json")
            if any("\\" in n for n in names):
                errors.append(f"{name}@{ver}: zip uses backslashes")
            assets = [n for n in names if not n.endswith(".meta") and "~/" not in n and not n.endswith("/")]
            missing = [n for n in assets if n + ".meta" not in names]
            if missing:
                errors.append(f"{name}@{ver}: files without .meta: {missing[:5]}")
            if project:
                dest = os.path.join(project, "Packages", name)
                os.makedirs(dest, exist_ok=True)
                z.extractall(dest)
                installed.append((name, ver))
    srv.shutdown()
    if project and installed:
        p = os.path.join(project, "Packages", "vpm-manifest.json")
        vm = json.load(open(p)) if os.path.exists(p) else {"dependencies": {}, "locked": {}}
        for name, ver in installed:
            vm["dependencies"][name] = {"version": ver}
            vm["locked"][name] = {"version": ver, "dependencies": {}}
        json.dump(vm, open(p, "w"), indent=2)
    for e in errors:
        print("FAIL", e)
    print(json.dumps({"ok": not errors, "packages": [f"{n}@{v}" for n, v in installed] or list(listing.get("packages", {}))}))
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else ""))
