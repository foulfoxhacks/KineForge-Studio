# Avatar profiles

An avatar profile (`*.kfavatar.json`) describes an avatar's proportions and rig. The
[Creator Suite](creator-suite.md) writes it in Unity; KineForge Studio reads it to fit the
estimated skeleton to that avatar.

An avatar profile contains **no** user names, file paths or account data, and it never changes
*your* height. It only adjusts the proportions of the skeleton.

## Using one

**Profiles → Apply avatar profile…**, choose the file. KineForge lists every change it made, for
example `body.legScale: 1.00 → 1.08`, and any warnings.

- Applied to a built-in profile, the result is saved as a new profile named
  `<profile> (<avatar>)`, so built-in profiles stay as shipped.
- Applied to your own profile, that profile is updated.

## What it changes

| Profile setting | From |
|---|---|
| `body.armScale` | (upper arm + forearm) / height, relative to reference proportions |
| `body.legScale` | (thigh + shin) / height |
| `body.torsoScale` | torso / height |
| `body.shoulderScale` | half the shoulder width / height |
| `body.hipScale` | half the hip width / height |
| `constraints.*` | Copied as they are, when the avatar profile has a `constraints` section |

Scales are limited to 0.7-1.3. A value outside that range is limited and reported as a warning.
The full avatar profile is also stored in the tracking profile under `avatar`.

Warnings are also shown for avatars that are not Humanoid (VRChat full-body tracking needs a
Humanoid rig) and for digitigrade legs (tracked as a two-bone leg; the extra joint is animated by
the avatar).

## Format

JSON schema: [`schemas/avatar-profile.schema.json`](../schemas/avatar-profile.schema.json).

```json
{
  "$schema": "https://kineforge.dev/schemas/avatar-profile-1.schema.json",
  "format": "kineforge-avatar-profile",
  "schemaVersion": 1,
  "name": "My Avatar",
  "preset": "standard",
  "generator": { "name": "KineForge Creator Suite", "version": "0.2.0", "unity": "2022.3.22f1" },
  "measurements": {
    "height": 1.62, "eyeHeight": 1.50,
    "upperArm": 0.29, "forearm": 0.24, "shoulderWidth": 0.36, "hipWidth": 0.17,
    "torso": 0.47, "thigh": 0.40, "shin": 0.39, "ankleHeight": 0.07, "footLength": 0.24
  },
  "rig": { "humanoid": true, "legType": "plantigrade", "vrchatDescriptor": true },
  "constraints": { "kneeMaxFlexionDeg": 150 }
}
```

| Field | Required | Rules |
|---|---|---|
| `format` | yes | Exactly `kineforge-avatar-profile` |
| `schemaVersion` | yes | Integer. Files from a newer KineForge are refused with a clear message. |
| `name` | yes | 1-64 characters |
| `preset` | no | `standard`, `tall`, `short`, `long-arm`, `long-leg`, `nonstandard`, `digitigrade`, `custom` |
| `measurements` | yes | Meters. `height` 0.1-10. Every other measurement must be within a plausible fraction of `height`: eyeHeight 0.4-1.1, upperArm 0.03-0.6, forearm 0.03-0.6, shoulderWidth 0.03-1.0, hipWidth 0.01-0.8, torso 0.05-0.9, thigh 0.03-0.7, shin 0.03-0.7, ankleHeight 0-0.3, footLength 0.01-0.6. |
| `generator`, `rig`, `tracking` | no | Information about the tool, the rig and suggested tracker placement |
| `constraints` | no | Numbers or booleans copied into the profile's `constraints` section |

Unknown top-level fields are refused, so nothing unexpected can be carried in a shared file.
