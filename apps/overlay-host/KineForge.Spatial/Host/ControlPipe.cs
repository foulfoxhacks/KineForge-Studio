// SPDX-License-Identifier: Apache-2.0
// \\.\pipe\KineForge.Spatial.v1 — Studio's control channel. One JSON object per line.
// Security: PipeOptions.CurrentUserOnly (Windows checks the client's user), FirstPipeInstance on the first
// instance so we never share a name another program already created, 64 KB line limit.
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KineForge.Spatial.Contracts;
using KineForge.Spatial.Core;
using KineForge.Spatial.Vr;

namespace KineForge.Spatial.Host;

internal sealed class ControlPipe(SpatialHost host)
{
    public const string Name = "KineForge.Spatial.v1";
    private const int MaxLine = 64 * 1024;
    private bool _first = true;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                var opts = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (_first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
                server = new NamedPipeServerStream(Name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, opts);
                _first = false;
            }
            catch (IOException e) when (_first)
            {
                Log.Error($"Control pipe name is already in use by another program; Studio control is disabled. ({e.Message})");
                return;
            }
            catch (IOException) { await Task.Delay(500, ct).ConfigureAwait(false); continue; }   // all instances busy
            try { await server.WaitForConnectionAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { await server.DisposeAsync(); return; }
            _ = Task.Run(() => ServeAsync(server, ct), ct);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        var buf = new StringBuilder();
        var chars = new char[4096];
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                int n = await reader.ReadAsync(chars, ct).ConfigureAwait(false);
                if (n == 0) break;
                for (int i = 0; i < n; i++)
                {
                    if (chars[i] != '\n') { buf.Append(chars[i]); if (buf.Length > MaxLine) return; continue; }
                    var line = buf.ToString().Trim(); buf.Clear();
                    if (line.Length == 0) continue;
                    await writer.WriteLineAsync(await HandleAsync(line).ConfigureAwait(false)).ConfigureAwait(false);
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    internal async Task<string> HandleAsync(string line)
    {
        JsonNode? id = null;
        try
        {
            var req = JsonNode.Parse(line) as JsonObject ?? throw new ArgumentException("request must be a JSON object");
            id = req["id"]?.DeepClone();
            var cmd = req["cmd"]?.GetValue<string>() ?? throw new ArgumentException("missing cmd");
            var args = req["args"] as JsonObject ?? [];
            JsonNode? result;
            if (cmd == "api.enable")
            {
                // SDK-05: only an explicit request from Studio turns the listener on.
                bool on = args["on"]!.GetValue<bool>();
                int port = args["port"]?.GetValue<int>() ?? host.Settings.LocalApiPort;
                if (port is < 1024 or > 65535) throw new ArgumentException("port must be 1024..65535");
                var cap = await host.Services.SetApiAsync(on, port, CancellationToken.None).ConfigureAwait(false);
                await host.Invoke(() => { host.Settings.LocalApiEnabled = on && cap.IsAvailable; host.Settings.LocalApiPort = port; host.SaveSettings(); return true; }).ConfigureAwait(false);
                result = new JsonObject { ["state"] = cap.State.ToString(), ["reason"] = cap.Reason };
            }
            else if (AsyncCommand(cmd, args) is { } pending) result = await pending.ConfigureAwait(false);
            else result = await host.Invoke(() => Execute(cmd, args)).ConfigureAwait(false);
            return new JsonObject { ["id"] = id, ["ok"] = true, ["result"] = result }.ToJsonString();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or JsonException or FormatException or KeyNotFoundException or InvalidDataException or NullReferenceException)
        {
            return new JsonObject { ["id"] = id, ["ok"] = false, ["error"] = e.Message }.ToJsonString();
        }
    }

    private JsonNode? Execute(string cmd, JsonObject a)
    {
        switch (cmd)
        {
            case "status":
                return new JsonObject
                {
                    ["status"] = host.Status,
                    ["steamvr"] = host.Vr.State.ToString(),
                    ["adapter"] = host.Graphics?.AdapterName,
                    ["workspace"] = host.Workspace.Name,
                    ["inputError"] = host.LastInputError,
                    ["surfaces"] = new JsonArray(host.Surfaces.Values.Select(SurfaceJson).ToArray()),
                };
            case "sources":
                return new JsonArray(host.ListSources().Select(s => (JsonNode)new JsonObject
                {
                    ["token"] = s.Handle, ["kind"] = s.Kind.ToString(), ["title"] = s.Title, ["process"] = s.ProcessName,
                    ["minimized"] = s.Minimized, ["elevated"] = s.Elevated, ["width"] = s.Bounds.Width, ["height"] = s.Bounds.Height,
                }).ToArray());
            case "surface.add":
            {
                long token = a["token"]!.GetValue<long>();
                var src = host.ListSources().FirstOrDefault(s => s.Handle == token) ?? throw new KeyNotFoundException("That window or display is no longer available.");
                var s = host.AddSurface(SourceResolver.Describe(src), a["name"]?.GetValue<string>() ?? Shorten(src.Title));
                return s.Id.ToString();
            }
            case "surface.addPanel":
            {
                var panel = a["panel"]!.GetValue<string>();
                if (panel is not ("wrist" or "performance" or "devices" or "media" or "keyboard")) throw new ArgumentException("unknown panel");
                var s = host.AddSurface(new SourceDescriptor(SourceKind.Panel, PanelId: panel), a["name"]?.GetValue<string>() ?? panel);
                if (panel == "wrist")
                {
                    // HUD-02: on the back of the left wrist, facing up toward the eyes. Swap hands with surface.update.
                    s.Anchor = new Anchor(AnchorKind.LeftHand);
                    s.Local = new Pose(new System.Numerics.Vector3(0, 0.03f, 0.10f), System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, -1.2f));
                    s.WidthMeters = 0.16f;
                }
                else if (panel == "keyboard")
                {
                    // Below eye level, tilted toward the user, so the controller rays reach it comfortably.
                    s.Local = new Pose(s.Local.Position + new System.Numerics.Vector3(0, -0.45f, 0.25f),
                        s.Local.Rotation * System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, -0.6f));
                    s.WidthMeters = 0.7f;
                }
                else s.WidthMeters = panel == "media" ? 0.45f : 0.6f;
                host.MarkDirty();
                return s.Id.ToString();
            }
            case "surface.remove":
                return host.RemoveSurface(Guid.Parse(a["id"]!.GetValue<string>()));
            case "surface.update":
            {
                var rt = Find(a);
                var m = rt.Model;
                if (a["name"] is { } n) m.Name = n.GetValue<string>();
                if (a["visible"] is { } v) m.Visible = v.GetValue<bool>();
                if (a["width"] is { } w) m.WidthMeters = w.GetValue<float>();
                if (a["opacity"] is { } o) m.Appearance.Opacity = o.GetValue<float>();
                if (a["curvature"] is { } c) m.Appearance.Curvature = c.GetValue<float>();
                if (a["brightness"] is { } b) m.Appearance.Brightness = b.GetValue<float>();
                if (a["maxFps"] is { } f) m.Capture.MaxFps = f.GetValue<int>();
                if (a["idleFps"] is { } fi) m.Capture.IdleFps = fi.GetValue<int>();
                if (a["interactive"] is { } it) m.Behavior.Interactive = it.GetValue<bool>();
                if (a["locked"] is { } l) m.Behavior.Locked = l.GetValue<bool>();
                if (a["gazeFade"] is { } gf) m.Behavior.GazeFade = gf.GetValue<bool>();
                if (a["anchor"] is { } an)
                {
                    var kind = Enum.Parse<AnchorKind>(an.GetValue<string>(), true);
                    var target = new Anchor(kind, kind == AnchorKind.Tracker ? a["tracker"]?.GetValue<string>() : null);
                    if (!Layout.ChangeAnchor(m, target, Pose.Identity * OriginOf(), host.Vr)) throw new InvalidOperationException("That anchor is not tracked right now.");
                }
                m.Clamp();
                host.MarkDirty();
                return SurfaceJson(rt);
            }
            case "surface.choose":
            {
                var rt = Find(a);
                long token = a["token"]!.GetValue<long>();
                var src = rt.Candidates.FirstOrDefault(s => s.Handle == token) ?? host.ListSources().FirstOrDefault(s => s.Handle == token)
                    ?? throw new KeyNotFoundException("That window is no longer available.");
                rt.Choose(src);
                host.MarkDirty();
                return true;
            }
            case "workspaces":
                return new JsonArray(host.Store.List().Select(w => (JsonNode)new JsonObject { ["id"] = w.Id, ["name"] = w.Name, ["favorite"] = w.Favorite, ["surfaces"] = w.Surfaces.Count }).ToArray());
            case "workspace.load":
                return host.LoadWorkspace(a["id"]!.GetValue<string>());
            case "workspace.saveAs":
            {
                host.Workspace.Name = a["name"]!.GetValue<string>();
                host.Workspace.Id = WorkspaceStore.Slug(host.Workspace.Name);
                host.SaveWorkspace();
                return host.Workspace.Id;
            }
            case "workspace.delete":
                return host.Store.Delete(a["id"]!.GetValue<string>());
            case "workspace.export":
            {
                var w = host.Store.Load(a["id"]!.GetValue<string>(), out var problem) ?? throw new InvalidDataException(problem ?? "not found");
                return WorkspaceStore.Serialize(WorkspaceStore.ForExport(w, a["keepTitles"]?.GetValue<bool>() ?? false));
            }
            case "workspace.import":
            {
                var w = WorkspaceStore.Parse(a["json"]!.GetValue<string>());
                w.Id = "";
                foreach (var s in w.Surfaces) s.Visible = true;
                host.Store.Save(w);
                return w.Id;
            }
            case "recenter":
                host.Recenter();
                return true;
            case "tracking":
            {
                var t = host.Services.Tracking();
                return new JsonObject { ["engineRunning"] = t.EngineRunning, ["state"] = t.State, ["hz"] = t.Hz, ["latencyMs"] = t.LatencyMs, ["confidence"] = t.Confidence, ["cameraActive"] = t.CameraActive };
            }
            case "telemetry":
            {
                var s = host.Services.Telemetry.Latest;
                if (s is null) return null;
                return new JsonObject
                {
                    ["cpuPercent"] = s.CpuPercent.Value, ["ramUsedBytes"] = s.RamUsedBytes.Value, ["ramTotalBytes"] = s.RamTotalBytes.Value,
                    ["gpus"] = new JsonArray(s.Gpus.Select(g => (JsonNode)new JsonObject { ["name"] = g.AdapterName, ["utilization"] = g.UtilizationPercent.Value, ["vramUsedBytes"] = g.VramUsedBytes.Value, ["vramBudgetBytes"] = g.VramBudgetBytes.Value }).ToArray()),
                };
            }
            case "devices":
                return new JsonArray((host.Vr.State == Vr.VrState.Ready ? host.Vr.Devices() : []).Select(d => (JsonNode)new JsonObject
                {
                    ["role"] = d.Role.ToString(), ["model"] = d.Model, ["tracked"] = d.PoseValid, ["battery"] = d.Battery.Value, ["charging"] = d.Charging,
                }).ToArray());
            case "notifications":
                return new JsonObject
                {
                    ["unread"] = host.Services.Hub.UnreadCount, ["doNotDisturb"] = host.Services.Hub.DoNotDisturb,
                    ["items"] = new JsonArray(host.Services.Hub.History.Reverse().Take(50).Select(n => (JsonNode)new JsonObject
                    {
                        ["id"] = n.Id, ["source"] = n.SourceName, ["title"] = n.Request.Title, ["body"] = n.Request.Body,
                        ["urgency"] = n.Request.Urgency.ToString(), ["received"] = n.Received.ToString("o"), ["read"] = n.Read,
                    }).ToArray()),
                };
            case "notifications.clear":
                host.Services.Hub.ClearAll();
                return true;
            case "notifications.dnd":
                host.Services.Hub.DoNotDisturb = host.Settings.DoNotDisturb = a["on"]!.GetValue<bool>();
                host.SaveSettings();
                return true;
            case "notifications.test":
            {
                var r = host.Services.Hub.Enqueue(SpatialServices.SourceStudio, "KineForge Studio", new NotificationRequest("Test notification", "Notifications are working.", Urgency.Normal, 5));
                return r.Outcome.ToString();
            }
            case "api.status":
            {
                var api = host.Services.Api;
                return new JsonObject
                {
                    ["enabled"] = host.Settings.LocalApiEnabled, ["port"] = host.Settings.LocalApiPort,
                    ["state"] = api?.Capability.State.ToString() ?? "Disabled", ["reason"] = api?.Capability.Reason,
                    ["pairings"] = new JsonArray((api?.PendingPairings ?? []).Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["client"] = p.ClientName, ["scopes"] = new JsonArray(p.RequestedScopes.Select(x => (JsonNode)x).ToArray()) }).ToArray()),
                    ["clients"] = new JsonArray((api?.Clients ?? []).Select(c => (JsonNode)new JsonObject { ["id"] = c.ClientId, ["name"] = c.Name, ["scopes"] = new JsonArray(c.Scopes.Select(x => (JsonNode)x).ToArray()) }).ToArray()),
                };
            }
            case "api.approve":
                return host.Services.Api?.ApprovePairing(a["id"]!.GetValue<string>()) ?? false;
            case "api.deny":
                return host.Services.Api?.DenyPairing(a["id"]!.GetValue<string>()) ?? false;
            case "api.revoke":
                return host.Services.Api?.RevokeClient(a["id"]!.GetValue<string>()) ?? false;
            case "media":
            {
                var m = host.Services.Media;
                return new JsonObject
                {
                    ["state"] = m.Capability.State.ToString(), ["reason"] = m.Capability.Reason, ["selected"] = m.SelectedSessionId,
                    ["sessions"] = new JsonArray(m.Sessions.Select(s => (JsonNode)new JsonObject
                    {
                        ["id"] = s.Id, ["app"] = s.AppDisplayName ?? s.AppId, ["title"] = s.Title, ["artist"] = s.Artist,
                        ["state"] = s.State.ToString(), ["controls"] = s.Controls.ToString(), ["current"] = s.IsCurrent,
                        ["position"] = s.Position?.TotalSeconds, ["duration"] = s.Duration?.TotalSeconds,
                    }).ToArray()),
                };
            }
            case "obs.status":
            {
                var o = host.Services.Obs.Status;
                return new JsonObject
                {
                    ["connected"] = o.Connected, ["problem"] = o.Problem, ["version"] = o.Version, ["scene"] = o.CurrentScene,
                    ["scenes"] = new JsonArray(o.Scenes.Select(x => (JsonNode)x).ToArray()), ["recording"] = o.Recording, ["streaming"] = o.Streaming,
                    ["port"] = host.Settings.ObsPort, ["passwordSaved"] = host.Settings.ObsPasswordProtected is not null,
                };
            }
            case "obs.forget":
                host.Settings.ObsPasswordProtected = null; host.SaveSettings();
                return true;
            case "media.select":
                host.Services.Media.SelectedSessionId = a["id"]?.GetValue<string>();
                return true;
            case "audio":
            {
                var x = host.Services.Mixer;
                return new JsonObject
                {
                    ["state"] = x.Capability.State.ToString(), ["reason"] = x.Capability.Reason,
                    ["endpoints"] = new JsonArray(x.Endpoints.Select(e => (JsonNode)new JsonObject
                    { ["id"] = e.Id, ["name"] = e.Name, ["flow"] = e.Flow.ToString(), ["default"] = e.IsDefault, ["volume"] = e.Volume, ["muted"] = e.Muted }).ToArray()),
                    ["apps"] = new JsonArray(x.AppSessions.Select(s => (JsonNode)new JsonObject
                    { ["id"] = s.Id, ["endpoint"] = s.EndpointId, ["name"] = s.DisplayName, ["volume"] = s.Volume, ["muted"] = s.Muted, ["active"] = s.Active }).ToArray()),
                };
            }
            case "vrchat.status":
            {
                var v = host.Services.Vrchat;
                return new JsonObject
                {
                    ["enabled"] = host.Settings.VrchatEnabled, ["state"] = v?.Capability.State.ToString() ?? "Disabled", ["reason"] = v?.Capability.Reason,
                    ["target"] = v?.Target is { } t ? $"{t.Name} ({t.Host}:{t.OscPort})" : null, ["isVrchat"] = v?.Target?.IsVrchatClient ?? false,
                    ["parametersKnown"] = v?.AvatarParametersKnown ?? false, ["parametersProblem"] = v?.AvatarParametersProblem,
                    ["mappings"] = new JsonArray((v?.MappingStatuses ?? []).Select(s => (JsonNode)JsonValue.Create($"{s.Mapping.Parameter}: {s.State}" + (s.Reason is null ? "" : $" ({s.Reason})"))!).ToArray()),
                };
            }
            case "speech.status":
            {
                var sp = host.Services.Speech;
                if (host.Services.InstallingModel is null && sp.State == SpeechState.Idle) sp.Refresh();   // microphones plugged in since
                return new JsonObject
                {
                    ["state"] = sp.State.ToString(), ["capability"] = sp.Capability.State.ToString(), ["reason"] = sp.Capability.Reason, ["error"] = sp.LastError,
                    ["model"] = host.Settings.SpeechModel, ["microphone"] = host.Settings.SpeechMicrophone,
                    ["installing"] = host.Services.InstallingModel, ["progress"] = host.Services.InstallProgress, ["installError"] = host.Services.InstallError,
                    ["microphones"] = new JsonArray(sp.Microphones.Select(m => (JsonNode)new JsonObject { ["id"] = m.Id, ["name"] = m.Name, ["default"] = m.IsDefault }).ToArray()),
                    ["models"] = new JsonArray(sp.Models.Select(m => (JsonNode)new JsonObject
                    { ["id"] = m.Id, ["name"] = m.DisplayName, ["languages"] = m.Languages, ["sizeMB"] = Math.Round(m.SizeBytes / 1048576.0), ["license"] = m.License, ["installed"] = m.Installed }).ToArray()),
                };
            }
            case "speech.select":
                if (a["model"] is { } mo) host.Settings.SpeechModel = mo.GetValue<string>();
                if (a["microphone"] is { } mi) host.Settings.SpeechMicrophone = mi.GetValue<string>();
                host.SaveSettings();
                return true;
            case "speech.install":
                // The download happens only because the user pressed Install for this model (checked against its SHA-256).
                return host.Services.BeginInstallModel(a["model"]!.GetValue<string>());
            case "shutdown":
                host.RequestShutdown();
                return true;
            case "hideAll":
                host.HideAll();
                return true;
            default:
                throw new ArgumentException($"unknown command '{cmd}'");
        }
    }

    /// <summary>Commands that wait on a module (they must not block the host thread).</summary>
    private Task<JsonNode?>? AsyncCommand(string cmd, JsonObject a)
    {
        var s = host.Services;
        string Id() => a["id"]?.GetValue<string>() ?? throw new ArgumentException("missing id");
        return cmd switch
        {
            "media.play" => Res(s.Media.PlayAsync(Id())),
            "media.pause" => Res(s.Media.PauseAsync(Id())),
            "media.next" => Res(s.Media.NextAsync(Id())),
            "media.previous" => Res(s.Media.PreviousAsync(Id())),
            "audio.endpointVolume" => Res(s.Mixer.SetEndpointVolumeAsync(Id(), Volume(a))),
            "audio.endpointMute" => Res(s.Mixer.SetEndpointMuteAsync(Id(), a["muted"]!.GetValue<bool>())),
            "audio.appVolume" => Res(s.Mixer.SetAppVolumeAsync(Id(), Volume(a))),
            "audio.appMute" => Res(s.Mixer.SetAppMuteAsync(Id(), a["muted"]!.GetValue<bool>())),
            "vrchat.enable" => EnableVrchat(a["on"]!.GetValue<bool>()),
            "obs.connect" => ConnectObs(a),
            "browser.open" => OpenBrowser(a["private"]?.GetValue<bool>() ?? false, a["url"]?.GetValue<string>()),
            "obs.disconnect" => s.Obs.DisconnectAsync().ContinueWith(_ => (JsonNode?)true, TaskScheduler.Default),
            "obs.scene" => Res(s.Obs.SetSceneAsync(a["scene"]!.GetValue<string>())),
            "obs.record" => Res(s.Obs.SetRecordingAsync(a["on"]!.GetValue<bool>())),
            // Going live is never implied: Studio sends confirm only after the user confirmed.
            "obs.stream" => a["on"]!.GetValue<bool>() && a["confirm"]?.GetValue<bool>() != true
                ? throw new ArgumentException("Starting a stream needs confirm: true.")
                : Res(s.Obs.SetStreamingAsync(a["on"]!.GetValue<bool>())),
            // VRC-02: only ever sent from an explicit Send in Studio or on the VR keyboard.
            "vrchat.chatbox" => Res(s.Vrchat is { } v ? v.SendChatboxAsync(a["text"]!.GetValue<string>(), a["sound"]?.GetValue<bool>() ?? true)
                                                       : Task.FromResult(CommandResult.Unavailable("VRChat integration is turned off."))),
            _ => null,
        };
    }

    private async Task<JsonNode?> ConnectObs(JsonObject a)
    {
        int port = a["port"]?.GetValue<int>() ?? host.Settings.ObsPort;
        string? password = a["password"]?.GetValue<string>();
        bool remember = a["remember"]?.GetValue<bool>() ?? false;
        if (string.IsNullOrEmpty(password)) password = SpatialServices.UnprotectSecret(await host.Invoke(() => host.Settings.ObsPasswordProtected).ConfigureAwait(false));
        var r = await host.Services.Obs.ConnectAsync("127.0.0.1", port, password).ConfigureAwait(false);
        await host.Invoke(() =>
        {
            host.Settings.ObsPort = port;
            if (r.Succeeded && remember && !string.IsNullOrEmpty(password)) host.Settings.ObsPasswordProtected = SpatialServices.ProtectSecret(password);
            if (a["forget"]?.GetValue<bool>() == true) host.Settings.ObsPasswordProtected = null;
            host.SaveSettings();
            return true;
        }).ConfigureAwait(false);
        if (!r.Succeeded) throw new InvalidOperationException(r.Message);
        return true;
    }

    /// <summary>WEB-01: starts KineForge Browser and shows its window as a panel (window capture + pointer input).</summary>
    private async Task<JsonNode?> OpenBrowser(bool isPrivate, string? url)
    {
        if (await host.Invoke(() => host.Vr.State).ConfigureAwait(false) != VrState.Ready) throw new InvalidOperationException("SteamVR is not connected.");
        var exe = KineForge.Common.AppPaths.FindProgram("KineForge.Browser.exe", "../../KineForge.Browser/release", "../../KineForge.Browser/debug")
                  ?? throw new InvalidOperationException("KineForge.Browser.exe was not found next to KineForge.");
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        if (isPrivate) psi.ArgumentList.Add("--private");
        if (!string.IsNullOrWhiteSpace(url)) { psi.ArgumentList.Add("--url"); psi.ArgumentList.Add(url); }
        using var proc = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("The browser did not start.");
        for (int i = 0; i < 60; i++)   // up to 15 s for its window
        {
            await Task.Delay(250).ConfigureAwait(false);
            if (proc.HasExited) throw new InvalidOperationException($"The browser closed (exit code {proc.ExitCode}). Is the WebView2 Runtime installed?");
            var id = await host.Invoke(() =>
            {
                var src = host.ListSources().FirstOrDefault(s => s.Kind == SourceKind.Window && Native.Win32.GetWindowThreadProcessId((IntPtr)s.Handle, out uint wp) != 0 && wp == (uint)proc.Id);
                if (src is null) return (string?)null;
                var s = host.AddSurface(SourceResolver.Describe(src), isPrivate ? "Browser (private)" : "Browser");
                s.WidthMeters = 1.0f;
                host.MarkDirty();
                return s.Id.ToString();
            }).ConfigureAwait(false);
            if (id is not null) return id;
        }
        throw new InvalidOperationException("The browser window did not appear in time.");
    }

    private static float Volume(JsonObject a) => a["volume"]!.GetValue<float>() is var v && v is >= 0 and <= 1 ? v : throw new ArgumentException("volume must be 0..1");

    private static async Task<JsonNode?> Res(Task<CommandResult> t)
    {
        var r = await t.ConfigureAwait(false);
        if (!r.Succeeded) throw new InvalidOperationException($"{r.Status}: {r.Message}");
        return true;
    }

    private async Task<JsonNode?> EnableVrchat(bool on)
    {
        var cap = await host.Services.SetVrchatAsync(on, CancellationToken.None).ConfigureAwait(false);
        await host.Invoke(() => { host.Settings.VrchatEnabled = on; host.SaveSettings(); return true; }).ConfigureAwait(false);
        return new JsonObject { ["state"] = cap.State.ToString(), ["reason"] = cap.Reason };
    }

    private Pose OriginOf() => Pose.Identity;   // anchors change relative to the live origin inside the host

    private SurfaceRuntime Find(JsonObject a) =>
        host.Surfaces.TryGetValue(Guid.Parse(a["id"]!.GetValue<string>()), out var rt) ? rt : throw new KeyNotFoundException("No such surface.");

    private static JsonNode SurfaceJson(SurfaceRuntime rt)
    {
        var m = rt.Model;
        var cap = rt.Capture?.Metrics;
        return new JsonObject
        {
            ["id"] = m.Id.ToString(), ["name"] = m.Name, ["source"] = m.Source.Describe(), ["anchor"] = m.Anchor.ToString(),
            ["visible"] = m.Visible, ["width"] = m.WidthMeters, ["status"] = rt.Status.ToString(), ["statusText"] = rt.StatusText,
            ["overlayError"] = rt.Overlay.LastError,
            ["captureWidth"] = rt.Capture?.Width, ["captureHeight"] = rt.Capture?.Height,
            ["framesAccepted"] = cap?.FramesAccepted, ["framesDropped"] = cap?.FramesDropped,
            ["frameAgeP95Ms"] = cap?.FrameAgeMs.Percentile(95), ["copyP95Ms"] = cap?.CopyMs.Percentile(95),
            ["textureBytes"] = cap?.TextureBytes,
            ["candidates"] = new JsonArray(rt.Candidates.Select(c => (JsonNode)new JsonObject { ["token"] = c.Handle, ["title"] = c.Title }).ToArray()),
        };
    }

    private static string Shorten(string t) => t.Length <= 40 ? t : t[..39] + "…";
}
