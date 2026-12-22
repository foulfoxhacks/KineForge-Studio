# Creator Suite for Unity

The KineForge Creator Suite is a Unity Editor package that checks and prepares humanoid avatars
for full-body tracking, and exports an [avatar profile](avatar-profiles.md) for KineForge
Studio.

- Package: `dev.kineforge.creator-suite`
- Unity 2022.3 or newer (the version VRChat uses)
- The VRChat Avatars SDK is optional

## Install

**With the VRChat Creator Companion (VCC):** add the KineForge package listing
(`https://foulfoxhacks.github.io/KineForge-Studio/vpm/index.json`) under
**Settings → Packages → Add Repository**, then add *KineForge Creator Suite* to your project.

**Without VCC:** download `KineForge-CreatorSuite-<version>.unitypackage` from the
[Releases page](https://github.com/foulfoxhacks/KineForge-Studio/releases) and import it with
**Assets → Import Package → Custom Package**.

Open it from **Tools → KineForge → Creator Suite**.

## Sections

| Section | What it does |
|---|---|
| Overview | Pick an avatar; summary of the latest analysis. |
| Avatar Analysis | Errors, warnings and recommendations: Humanoid rig, missing bones, proportions, meshes, triangles, materials, missing scripts, PhysBones and contacts. With the VRChat SDK installed it also shows the SDK's own PC and mobile performance rank. |
| Rig Mapping | The humanoid bones Unity mapped, and which ones are missing. |
| Tracking Preparation | Where trackers go on this avatar and which joints KineForge must estimate. |
| Optimization | Proposed changes: remove missing-script components, turn off *Update When Offscreen*, use one light probe anchor for all skinned meshes, delete disabled empty objects. |
| Calibration | Proportion preset and joint limits stored in the avatar profile. |
| Export | Writes a `.kfavatar.json` avatar profile, or opens and checks an existing one. |
| Diagnostics | Optional live view of KineForge's generic skeleton OSC output. Off by default; listens on `127.0.0.1` only (port 9020). |
| Package Information | Versions, detected VRChat SDK, links. |

## What it changes

Nothing, unless you press a button that says so.

**Optimization never changes your avatar.** The selected changes are applied to a **copy** after
you confirm, and the copy is analysed again so you can compare before and after. Unity's Undo
works as usual.

## Use the profile in KineForge

1. **Export → Export KineForge Avatar Profile…**.
2. In KineForge Studio: **Profiles → Apply avatar profile…**.

See [Avatar profiles](avatar-profiles.md) for what is applied.

## Status

The Creator Suite is built and validated by the release scripts (package structure and VPM
listing). It has not yet been tested with a wide range of avatars; please report problems with
the avatar's rig type and the Unity and SDK versions.
