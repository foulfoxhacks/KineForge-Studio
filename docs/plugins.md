# Plugins

Plugins add inputs, outputs and diagnostics to KineForge. They run as separate programs; KineForge
never loads plugin code into the tracking engine or the app.

## Installing a plugin

1. **Extensions → Open plugins folder.** Each plugin is a folder there containing `plugin.json`
   and its program.
2. **Rescan.** The plugin appears with the permissions it asks for.
3. Read the permissions, then **Start**. Optionally tick **Start automatically with KineForge**.

**Only install plugins you trust.** The isolation below limits what a plugin can do *through
KineForge*. A plugin is still a program running on your computer with your user rights; it is not
a full security sandbox.

## Permissions

| Permission | Allows |
|---|---|
| `pose.read` | Reading the live skeleton (joint positions and rotations) |
| `observations.submit` | Sending tracking data for body joints into the engine |
| `log.write` | Writing messages to the KineForge log |

A request without the matching permission is refused and counted on the Extensions page.

## How plugins are isolated

- Each plugin runs in a Windows Job Object: 256 MB memory limit, it cannot start other programs,
  and it is closed when KineForge closes.
- A plugin never talks to the engine directly. It gets a private pipe to a broker in KineForge
  that checks every request against the granted permissions and allows at most 300 requests per
  second. Requests larger than 16 KB disconnect the plugin.
- Plugins may submit data only as **tracker** or **IMU** sources, never as headset or controller
  poses.

## Writing a plugin

A plugin is any Windows executable. The C# SDK in `plugins/sdk/KineForge.Plugin.Sdk` handles the
connection; `plugins/examples/HipHeightLogger` is a complete example.

### Manifest (`plugin.json`)

```json
{
  "schemaVersion": 1,
  "id": "com.example.myplugin",
  "name": "My plugin",
  "version": "1.0.0",
  "author": "You",
  "description": "What it does.",
  "kind": "diagnostics",
  "entry": "MyPlugin.exe",
  "permissions": ["pose.read", "log.write"]
}
```

`kind` is one of `input`, `output`, `estimation`, `pose`, `diagnostics`, `ui`. Unknown kinds or
permissions make the manifest invalid.

### Protocol

KineForge starts the entry program with two environment variables: `KF_PLUGIN_PIPE` (the pipe
name) and `KF_PLUGIN_ID`. The plugin connects to `\\.\pipe\<KF_PLUGIN_PIPE>` within 10 seconds and
exchanges one JSON object per line:

| Request | Permission | Reply |
|---|---|---|
| `{"cmd":"hello"}` | none | `{"ok":true,"id":...,"granted":[...]}` |
| `{"cmd":"log","message":"..."}` | `log.write` | `{"ok":true}` |
| `{"cmd":"readPose"}` | `pose.read` | `{"ok":true,"frame":N,"simulated":false,"joints":[{"name","valid","confidence","source","position":[x,y,z],"rotation":[w,x,y,z]}]}` |
| `{"cmd":"submitObservation","joint":"Hips","position":[x,y,z],"rotation":[w,x,y,z],"confidence":0.8,"source":"tracker"}` | `observations.submit` | The engine's reply |

Positions are meters in KineForge's frame (right-handed, Y up). `source` may be `tracker` or
`imu`. Check `simulated` in `readPose`: when it is true the skeleton is demo motion.

### With the SDK

```csharp
await using var client = await PluginClient.ConnectAsync();
var pose = await client.CallAsync(new JsonObject { ["cmd"] = "readPose" });
```

Build the example with `dotnet build plugins/examples/HipHeightLogger`, copy the output and
`plugin.json` into a folder under the plugins folder, and Rescan.
