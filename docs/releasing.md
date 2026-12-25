# Releasing

## Checklist

1. **Version.** Set the same version in `CMakeLists.txt` (`project(KineForge VERSION x.y.z ...)`),
   `Directory.Build.props` (`<Version>`) and `unity/dev.kineforge.creator-suite/package.json`.
   The scripts refuse to package when they differ.
2. **Notes.** Update `RELEASE_NOTES.md` and `unity/dev.kineforge.creator-suite/CHANGELOG.md`.
3. **Feature status.** Update [feature-status.md](feature-status.md) with anything newly verified
   on hardware. Do not upgrade a status without a real test.
4. **Build and package** on a clean checkout:

   ```powershell
   git clean -xdf -e fbs-buildenv     # optional: start from a clean tree
   .\scripts\prerequisites.ps1
   .\scripts\release.ps1 -RequireClean
   ```

   This compares the checkout with GitHub `main` (it stops if you are behind or have uncommitted
   changes), builds, runs every test suite, builds Vision, stages, smoke-tests the staged engine,
   and writes `dist\`: the installer exe, the MSI, the portable zip, the Creator Suite packages,
   `CHANGELOG-X.Y.Z.md`, `RELEASE_NOTES.md` and `checksums.txt`. It then checks that every file
   was made by this run and matches its checksum.

   The changelog is generated from git (`scripts\make-changelog.ps1`): a summary, the highlights
   and limitations from `RELEASE_NOTES.md`, a table of changes per area, every commit with its
   description grouped by area, and every changed file. It compares with the newest `v*` tag, or
   when there is none, with the commit that set the previous version. `-Since <tag or commit>`
   chooses another starting point.
5. **Validate the VPM package:** `python tests\vpm\validate_vpm.py dist\vpm`.
6. **Manual check on a real PC** (at least): install, start, run the setup guide, live tracking
   with a headset, VRChat OSC, SteamVR driver registration and unregistration, uninstall. Note
   what was tested in the release notes.
7. **Sign** the installer and executables once a code-signing certificate is available (see
   below).
8. **Tag and publish:**

   ```powershell
   git tag -a vX.Y.Z -m "KineForge X.Y.Z"
   git push origin vX.Y.Z
   gh release create vX.Y.Z --title "KineForge X.Y.Z" --notes-file RELEASE_NOTES.md `
     dist\KineForge-Setup-x64.exe dist\KineForge-x64.msi dist\KineForge-Portable-x64.zip dist\CHANGELOG-X.Y.Z.md `
     dist\KineForge-CreatorSuite-X.Y.Z.unitypackage dist\vpm\dev.kineforge.creator-suite-X.Y.Z.zip `
     dist\checksums.txt
   ```

9. **VPM listing:** copy `dist\vpm\index.json` and `dist\vpm\dev.kineforge.creator-suite-X.Y.Z.zip`
   into the `vpm/` folder of the `gh-pages` branch and push it. GitHub Pages serves them at
   `https://foulfoxhacks.github.io/KineForge-Studio/vpm/`; the listing points at the zip there.
   Keep the zips of earlier versions in that folder, and merge their entries into the new
   `index.json` (under `packages.dev.kineforge.creator-suite.versions`) so VCC can still install
   them. The branch's `index.html` is the landing page with the "Add to VCC" link.

## Testing the installer on a PC that already has KineForge

`.\scripts\build-installer.ps1 -TestInstaller` also writes `out\KineForge-Setup-x64-test.exe`. It
contains the same files but installs as "KineForge Test" with its own AppId, shortcuts, uninstall
entry and Start-with-Windows value, so installing and uninstalling it never touches a real
KineForge installation. Remove it with `.\scripts\uninstall.ps1 -AppId '{B0E3C9A4-6A2F-4C55-9C1E-7D0F3E5A2B11}'`.
Start the installed copy with `KINEFORGE_DATA_DIR` set to a scratch folder so it does not use your
real data.

## What `dist\` contains

| File | Purpose |
|---|---|
| `KineForge-Setup-x64.exe` | Per-user installer (Inno Setup) |
| `KineForge-Portable-x64.zip` | Same files plus `portable.flag` |
| `KineForge-CreatorSuite-<v>.unitypackage` | Creator Suite for manual import |
| `vpm/dev.kineforge.creator-suite-<v>.zip`, `vpm/index.json` | Creator Suite for VCC |
| `checksums.txt` | SHA-256 of all of the above |
| `RELEASE_NOTES.md` | Copy of the release notes |

## Code signing

Unsigned installers trigger SmartScreen warnings until the file builds reputation. Options:

- An OV or EV code-signing certificate from a commercial CA (EV removes the warning fastest).
- [SignPath Foundation](https://signpath.org/) offers free signing for qualifying open-source
  projects.
- Azure Trusted Signing.

Sign `KineForge.exe`, `KineForge.Engine.exe`, `KineForge.Presence.exe`, `driver_kineforge.dll`,
`KineForge.Vision.exe` and the installer, then regenerate `checksums.txt`. Inno Setup can sign the
installer and uninstaller with a `SignTool` entry in `installer/kineforge.iss`.

## Third-party notices

When a dependency changes, update [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md).
`build-installer.ps1` copies the license files of bundled native and Python components into
`licenses\` in the package.
