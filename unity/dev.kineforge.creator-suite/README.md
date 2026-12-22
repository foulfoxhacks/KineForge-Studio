# KineForge Creator Suite

Unity Editor tools that prepare humanoid avatars for full-body tracking with KineForge.
Open it from **Tools → KineForge → Creator Suite**.

| Section | What it does |
|---|---|
| Overview | Pick an avatar; summary of the latest analysis. |
| Avatar Analysis | Errors, warnings, recommendations and information about the rig and the avatar. |
| Rig Mapping | The humanoid bones Unity mapped, and which ones are missing. |
| Tracking Preparation | Where trackers go for this avatar and which joints KineForge must estimate. |
| Optimization | Proposed changes. They are applied to a **copy** of the avatar after you confirm, then measured again. The original is never changed. |
| Calibration | Proportion preset and joint limits stored in the profile. |
| Export | Writes or reads a KineForge Avatar Profile (`*.kfavatar.json`). |
| Diagnostics | Optional: shows the live skeleton KineForge sends as generic OSC (off by default, listens on 127.0.0.1 only). |
| Package Information | Versions, detected VRChat SDK, links. |

Nothing here changes an avatar unless you press a button that says so. Avatar profiles hold
proportions and rig facts only: no user names, file paths or account data.

The VRChat Avatars SDK is optional. When it is installed, the suite reads the avatar
descriptor's view position and the SDK's own performance rank; without it the same checks run
on the plain humanoid rig.

Profile format: `Documentation~/avatar-profile.schema.json` (identical to `schemas/avatar-profile.schema.json` in the KineForge repository).
