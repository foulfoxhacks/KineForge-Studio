// SPDX-License-Identifier: Apache-2.0
using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KineForge.Common;
using KineForge.Common.Discord;
using KineForge.Common.Model;
using KineForge.Studio.Services;

namespace KineForge.Studio.ViewModels;

// ======================================================================== Camera
public sealed partial class CameraViewModel : PageViewModel
{
    public CameraViewModel(MainViewModel m) : base(m, "Camera Tracking", Icons.Camera, "Webcam body tracking with MediaPipe (local, nothing is recorded)")
    {
        var c = m.Settings.Camera;
        _cameraIndex = c.Index; _resolution = $"{c.Width}x{c.Height}"; _fps = c.Fps; _gpu = c.Gpu; _mirror = c.Mirror; _preview = c.Preview; _autoStart = c.AutoStart;
        Groups = new[]
        {
            new FieldGroup("Camera input", "Camera landmarks are fused with lower weight than trackers. Align the camera before relying on it.",
                new BoolField(m, "inputs.camera.enabled", "Use camera data in tracking"),
                new NumberField(m, "inputs.camera.minVisibility", "Minimum landmark visibility", 0.1, 0.95, 0.05),
                new NumberField(m, "inputs.camera.scale", "Scale", 0.5, 1.5, 0.01)),
            new FieldGroup("Joints taken from the camera", "",
                new BoolField(m, "inputs.camera.useHips", "Hips"),
                new BoolField(m, "inputs.camera.useChest", "Chest"),
                new BoolField(m, "inputs.camera.useKnees", "Knees"),
                new BoolField(m, "inputs.camera.useFeet", "Ankles & feet"),
                new BoolField(m, "inputs.camera.useElbows", "Elbows")),
        };
    }

    public FieldGroup[] Groups { get; }
    public ObservableCollection<string> Cameras { get; } = new();
    public string[] Resolutions { get; } = { "640x480", "960x540", "1280x720" };
    public int[] Rates { get; } = { 15, 30, 60 };
    [ObservableProperty] private int _cameraIndex;
    [ObservableProperty] private string _resolution;
    [ObservableProperty] private int _fps;
    [ObservableProperty] private bool _gpu, _mirror, _preview, _autoStart;
    [ObservableProperty] private string _hostStatus = "Stopped";
    [ObservableProperty] private string _engineView = "";
    [ObservableProperty] private bool _running;
    [ObservableProperty] private string _scan = "";

    partial void OnCameraIndexChanged(int value) => SaveSettings();
    partial void OnResolutionChanged(string value) => SaveSettings();
    partial void OnFpsChanged(int value) => SaveSettings();
    partial void OnGpuChanged(bool value) => SaveSettings();
    partial void OnMirrorChanged(bool value) => SaveSettings();
    partial void OnPreviewChanged(bool value) => SaveSettings();
    partial void OnAutoStartChanged(bool value) => SaveSettings();

    private void SaveSettings()
    {
        var c = Main.Settings.Camera;
        c.Index = CameraIndex; c.Fps = Fps; c.Gpu = Gpu; c.Mirror = Mirror; c.Preview = Preview; c.AutoStart = AutoStart;
        var p = (Resolution ?? "640x480").Split('x');
        c.Width = int.Parse(p[0]); c.Height = int.Parse(p[1]);
        Main.Settings.Save(AppPaths.SettingsFile);
    }

    public override void OnStatus(JsonObject s)
    {
        Running = Main.Camera.Running;
        HostStatus = Main.Camera.ExePath == null ? "Camera host is not installed with this build." : Main.Camera.Status;
        EngineView = !St.B(s, "camera.hostRunning") ? "Engine sees no camera data."
            : $"{(St.B(s, "camera.fresh") ? "Receiving" : "Stale")} · {St.D(s, "camera.fps"):0} fps · inference {St.D(s, "camera.inferenceMs"):0} ms · " +
              $"{(St.B(s, "camera.personDetected") ? "person detected" : "no person")} · {(St.B(s, "camera.aligned") ? "aligned" : "NOT aligned")} · {St.D(s, "camera.observations")} joints used";
    }

    [RelayCommand]
    private async Task ScanCameras()
    {
        Scan = "Looking for cameras…";
        var list = await Main.Camera.ListCamerasAsync();
        Cameras.Clear();
        foreach (var c in list) Cameras.Add($"#{c.index}  {c.w}×{c.h}");
        Scan = list.Count == 0 ? (Main.Camera.ExePath == null ? "Camera host not installed." : "No cameras found.") : $"{list.Count} camera(s). Use the number as the camera index.";
    }

    [RelayCommand] private void Start() { Main.Camera.Start(Main.Settings.Camera); Running = true; Main.ShowToast("Camera host starting (frames stay in memory, nothing is saved)"); }
    [RelayCommand] private void Stop() { Main.Camera.Stop(); Running = false; }
    [RelayCommand] private async Task AlignFacing() => Main.ShowToast(St.S(await Main.CallAsync("calibrate", ("type", "cameraFacing")), "message") is { Length: > 0 } m ? m : "Engine not running");
    [RelayCommand] private void OpenCalibration() => Main.SelectedPage = Main.Pages.OfType<CalibrationViewModel>().First();
}

// ======================================================================== Physical trackers
public sealed partial class TrackersViewModel : PageViewModel
{
    public TrackersViewModel(MainViewModel m) : base(m, "Physical Trackers", Icons.Trackers, "SteamVR trackers, SlimeVR and other network trackers")
    {
        Groups = new[]
        {
            new FieldGroup("SteamVR devices (OpenVR input)", "Reads the headset, controllers and any Vive / Tundra / other SteamVR trackers. Assign trackers on the Devices page.",
                new BoolField(m, "inputs.openvr.enabled", "Read SteamVR devices"),
                new BoolField(m, "inputs.openvr.useTrackers", "Use SteamVR trackers for body joints")),
            new FieldGroup("Network input (OSC over UDP, localhost only)",
                "Accepts the VRChat OSC tracker format (as sent by SlimeVR Server and similar tools) and /kineforge/joint, /kineforge/imu messages. Point the sender at 127.0.0.1 and this port, NOT at VRChat's 9000.",
                new BoolField(m, "inputs.network.enabled", "Listen for network trackers"),
                new NumberField(m, "inputs.network.port", "UDP port", 1024, 65535, 1, format: "0"),
                new ChoiceField(m, "inputs.network.vrchatFormatSource", "Treat VRChat-format data as", new[] { "tracker", "imu" },
                    "imu = rotation only (IMUs cannot measure absolute position).")),
        };
    }
    public FieldGroup[] Groups { get; }
    [ObservableProperty] private string _openVrState = "";
    [ObservableProperty] private string _networkState = "";
    [ObservableProperty] private string _trackedJoints = "";

    public override void OnStatus(JsonObject s)
    {
        OpenVrState = !St.B(s, "openvr.runtimeInstalled") ? "SteamVR is not installed." : St.B(s, "openvr.connected") ? "Connected to SteamVR." : "Waiting for SteamVR (retrying every 3 s)." + (St.S(s, "openvr.error").Length > 0 ? " " + St.S(s, "openvr.error") : "");
        NetworkState = !St.B(s, "network.enabled") ? "Disabled." : St.B(s, "network.listening")
            ? $"Listening on 127.0.0.1:{St.D(s, "network.port")} · {St.D(s, "network.packets")} packets · {St.D(s, "network.rejected")} rejected"
            : $"Could not listen on port {St.D(s, "network.port")} (in use?).";
        var tracked = s["joints"]?.AsArray().Where(j => j?["source"]?.ToString() is "Tracker" or "IMU" or "Fused").Select(j => $"{j!["name"]} ({j["source"]})").ToList() ?? new();
        TrackedJoints = tracked.Count == 0 ? "No joints are currently driven by trackers." : string.Join(", ", tracked);
    }
    [RelayCommand] private void OpenDevices() => Main.SelectedPage = Main.Pages.OfType<DevicesViewModel>().First();
}

// ======================================================================== SteamVR
public sealed partial class JointToggle : ObservableObject
{
    private readonly SteamVrViewModel _owner;
    public JointToggle(SteamVrViewModel owner, string joint) { _owner = owner; Joint = joint; }
    public string Joint { get; }
    [ObservableProperty] private bool _enabled;
    internal bool Loading;
    partial void OnEnabledChanged(bool value) { if (!Loading) _owner.StoreJoints(); }
}

public sealed partial class SteamVrViewModel : PageViewModel
{
    public SteamVrViewModel(MainViewModel m) : base(m, "SteamVR", Icons.SteamVr, "Virtual trackers through the SteamVR driver")
    {
        Enabled = new BoolField(m, "outputs.steamvr.enabled", "Publish virtual trackers to SteamVR", "Only real (live) tracking is ever published. Simulation and replay are not.");
        foreach (var j in Skeleton.TrackableJoints.Where(j => j != "Head")) Joints.Add(new JointToggle(this, j));
        m.ProfileChanged += LoadJoints;
        LoadJoints();
        RefreshDriver();
    }
    public BoolField Enabled { get; }
    public ObservableCollection<JointToggle> Joints { get; } = new();
    [ObservableProperty] private string _runtime = "";
    [ObservableProperty] private string _driver = "";
    [ObservableProperty] private string _driverLive = "";
    [ObservableProperty] private bool _registered;
    [ObservableProperty] private string _output = "";
    private uint _hb; private int _still;

    private void LoadJoints()
    {
        var arr = Json.Get(Main.Profile, "outputs.steamvr.joints") as JsonArray;
        var set = arr?.Select(n => n?.ToString()).ToHashSet() ?? new();
        foreach (var t in Joints) { t.Loading = true; t.Enabled = set.Contains(t.Joint); t.Loading = false; }
    }
    internal void StoreJoints()
    {
        Json.Set(Main.Profile, "outputs.steamvr.joints", new JsonArray(Joints.Where(t => t.Enabled).Select(t => (JsonNode)JsonValue.Create(t.Joint)!).ToArray()));
        Main.ScheduleSave();
    }

    [RelayCommand]
    private void RefreshDriver()
    {
        var rt = SteamVrDriver.RuntimePath();
        Runtime = rt ?? "SteamVR not found (no runtime in openvrpaths.vrpath).";
        Registered = SteamVrDriver.IsRegistered(out var path);
        var bundled = SteamVrDriver.BundledDriverDir();
        Driver = Registered ? "Registered: " + path : bundled == null ? "Driver files not found in this installation." : "Not registered. Bundled driver: " + bundled;
    }

    [RelayCommand]
    private void Register()
    {
        var dir = SteamVrDriver.BundledDriverDir();
        if (dir == null) { Output = "Driver files not found."; return; }
        var (ok, o) = SteamVrDriver.Run(true, dir);
        Output = (ok ? "Registered. Restart SteamVR to load the driver.\n" : "Failed.\n") + o;
        RefreshDriver();
    }

    [RelayCommand]
    private void Unregister()
    {
        SteamVrDriver.IsRegistered(out var path);
        var dir = path ?? SteamVrDriver.BundledDriverDir();
        if (dir == null) return;
        var (ok, o) = SteamVrDriver.Run(false, dir);
        Output = (ok ? "Removed. Restart SteamVR.\n" : "Failed.\n") + o;
        RefreshDriver();
    }

    public override void OnStatus(JsonObject s)
    {
        uint hb = (uint)St.D(s, "outputs.steamvr.driverHeartbeat");
        _still = hb == _hb ? _still + 1 : 0;
        _hb = hb;
        DriverLive = hb == 0 ? "The driver has not connected to the engine yet (SteamVR not running, or driver not registered/enabled)."
            : _still < 4 ? $"Driver connected · {St.D(s, "outputs.steamvr.driverTrackers")} virtual tracker(s) active" + (St.S(s, "mode") != "live" ? " · trackers idle (not in live mode)" : "")
            : "Driver heartbeat stopped (SteamVR closed?).";
    }
}

// ======================================================================== VRChat OSC
public sealed partial class SlotItem : ObservableObject
{
    private readonly VrchatViewModel _owner;
    public SlotItem(VrchatViewModel o, int i) { _owner = o; Number = i + 1; }
    public int Number { get; }
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _joint = "Hips";
    internal bool Loading;
    partial void OnEnabledChanged(bool value) { if (!Loading) _owner.StoreSlots(); }
    public string[] Choices => Skeleton.JointNames;
    private string _known = "Hips";
    partial void OnJointChanged(string value)
    {
        // A ComboBox writes null while its page is being taken down; that is not a choice of the user.
        if (value == null) { Joint = _known; return; }
        if (value == _known) return;
        _known = value;
        if (!Loading) _owner.StoreSlots();
    }
}

public sealed partial class VrchatViewModel : PageViewModel
{
    public VrchatViewModel(MainViewModel m) : base(m, "VRChat OSC", Icons.Osc, "Send up to 8 trackers to VRChat over OSC")
    {
        Groups = new[]
        {
            new FieldGroup("Connection", "",
                new BoolField(m, "outputs.vrchatOsc.enabled", "Send trackers to VRChat"),
                new TextField(m, "outputs.vrchatOsc.host", "Host", "127.0.0.1 when VRChat runs on this PC. For Quest standalone, the headset's IP.", TextField.Host),
                new NumberField(m, "outputs.vrchatOsc.port", "Port", 1024, 65535, 1, "", "VRChat listens on 9000 by default.", "0"),
                new NumberField(m, "outputs.vrchatOsc.rateHz", "Send rate", 10, 120, 1, "Hz", format: "0")),
            new FieldGroup("Options", "",
                new BoolField(m, "outputs.vrchatOsc.sendHeadReference", "Send head reference (align tracker space to the headset)",
                    "Recommended for Quest standalone where the tracking spaces differ."),
                new BoolField(m, "outputs.vrchatOsc.useBundle", "Send as OSC bundles"),
                new NumberField(m, "outputs.vrchatOsc.minConfidence", "Minimum confidence to send", 0, 1, 0.05)),
            new FieldGroup("Generic OSC output", "Full skeleton as /kineforge/joint/<Name> (px py pz qw qx qy qz confidence) for other tools.",
                new BoolField(m, "outputs.genericOsc.enabled", "Send generic skeleton OSC"),
                new TextField(m, "outputs.genericOsc.host", "Host", "", TextField.Host),
                new NumberField(m, "outputs.genericOsc.port", "Port", 1024, 65535, 1, format: "0"),
                new NumberField(m, "outputs.genericOsc.rateHz", "Rate", 10, 240, 1, "Hz", format: "0")),
            new FieldGroup("VMC output (Virtual Motion Capture protocol)", "Humanoid bones for VMC receivers such as Unity (EVMC4U), Unreal (VMC4UE), Warudo or VSeeFace. Runs at the same time as the other outputs.",
                new BoolField(m, "outputs.vmc.enabled", "Send VMC"),
                new TextField(m, "outputs.vmc.host", "Host", "", TextField.Host),
                new NumberField(m, "outputs.vmc.port", "Port", 1024, 65535, 1, "", "39539 is the usual port of VMC receivers.", "0"),
                new NumberField(m, "outputs.vmc.rateHz", "Rate", 10, 120, 1, "Hz", format: "0")),
        };
        for (int i = 0; i < 8; i++) Slots.Add(new SlotItem(this, i));
        m.ProfileChanged += LoadSlots;
        LoadSlots();
    }
    public FieldGroup[] Groups { get; }
    public ObservableCollection<SlotItem> Slots { get; } = new();
    public ObservableCollection<string> Monitor { get; } = new();
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private bool _monitorOn;

    private void LoadSlots()
    {
        var arr = Json.Get(Main.Profile, "outputs.vrchatOsc.slots") as JsonArray;
        for (int i = 0; i < 8; i++)
        {
            var s = Slots[i];
            s.Loading = true;
            s.Enabled = arr != null && i < arr.Count && arr[i]?["enabled"]?.GetValue<bool>() == true;
            s.Joint = arr != null && i < arr.Count ? arr[i]?["joint"]?.ToString() ?? "Hips" : "Hips";
            s.Loading = false;
        }
    }
    internal void StoreSlots()
    {
        Json.Set(Main.Profile, "outputs.vrchatOsc.slots", new JsonArray(Slots.Select(s => (JsonNode)new JsonObject { ["enabled"] = s.Enabled, ["joint"] = s.Joint }).ToArray()));
        Main.ScheduleSave();
    }

    public override void OnStatus(JsonObject s)
    {
        State = !St.B(s, "outputs.vrchatOsc.enabled") ? "Disabled" : !St.B(s, "outputs.vrchatOsc.open") ? "Socket not open (invalid host?)"
            : $"Sending to {St.S(s, "outputs.vrchatOsc.target")} · {St.D(s, "outputs.vrchatOsc.packetsPerSecond"):0} msg/s · {St.D(s, "outputs.vrchatOsc.packets")} total · {St.D(s, "outputs.vrchatOsc.errors")} errors" +
              (St.S(s, "mode") is "simulation" or "replay" ? " · NOTE: demo/replay data is being sent" : "");
        if (MonitorOn && Main.SelectedPage == this) _ = RefreshMonitor();
    }

    [RelayCommand]
    private async Task RefreshMonitor()
    {
        var r = await Main.CallAsync("oscMonitor");
        Monitor.Clear();
        foreach (var m in (r?["messages"]?.AsArray() ?? new JsonArray()).Reverse()) Monitor.Add(m?.ToString() ?? "");
    }

    [RelayCommand]
    private async Task SendTest()
    {
        var r = await Main.CallAsync("sendTestOsc");
        Main.ShowToast(r == null ? "Engine not running" : r["ok"]?.GetValue<bool>() == true ? "Sent /kineforge/test (VRChat ignores it; use an OSC monitor to see it)" : "Send failed - is the output enabled?");
        await RefreshMonitor();
    }
}

// ======================================================================== Discord
public sealed partial class DiscordViewModel : PageViewModel
{
    private readonly PresenceSettings _p;
    private bool _loading = true;
    public DiscordViewModel(MainViewModel m) : base(m, "Discord", Icons.Discord, "Rich Presence (optional, works without Discord)")
    {
        _p = PresenceSettings.Load(AppPaths.DiscordSettingsFile);
        _enabled = m.Settings.DiscordEnabled;
        _useCustomApplication = _p.UseCustomApplication; _applicationId = _p.ApplicationId; _detailsTemplate = _p.DetailsTemplate; _stateTemplate = _p.StateTemplate;
        _largeImageKey = _p.LargeImageKey; _largeImageText = _p.LargeImageText; _smallImageKey = _p.SmallImageKey; _smallImageText = _p.SmallImageText;
        _showElapsed = _p.ShowElapsed; _showVrApp = _p.ShowVrApp; _showSessionInfo = _p.ShowSessionInfo; _privacyMode = _p.PrivacyMode; _showWhenIdle = _p.ShowWhenIdle;
        _loading = false;
        Validate();
    }

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _applicationId, _detailsTemplate, _stateTemplate, _largeImageKey, _largeImageText, _smallImageKey, _smallImageText;
    [ObservableProperty] private bool _showElapsed, _showVrApp, _showSessionInfo, _privacyMode, _showWhenIdle, _useCustomApplication;
    [ObservableProperty] private string _idError = "", _assetError = "";
    [ObservableProperty] private string _connection = "";
    [ObservableProperty] private string _previewDetails = "", _previewState = "";
    public string Variables => string.Join("  ", PresenceTemplate.Variables);

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName is nameof(IdError) or nameof(AssetError) or nameof(Connection) or nameof(PreviewDetails) or nameof(PreviewState)) return;
        if (e.PropertyName == nameof(Enabled))
        {
            Main.Settings.DiscordEnabled = Enabled;
            Main.Settings.Save(AppPaths.SettingsFile);
        }
        Validate();
        _p.Enabled = Enabled; _p.UseCustomApplication = UseCustomApplication; _p.ApplicationId = ApplicationId.Trim(); _p.DetailsTemplate = DetailsTemplate; _p.StateTemplate = StateTemplate;
        _p.LargeImageKey = LargeImageKey.Trim(); _p.LargeImageText = LargeImageText; _p.SmallImageKey = SmallImageKey.Trim(); _p.SmallImageText = SmallImageText;
        _p.ShowElapsed = ShowElapsed; _p.ShowVrApp = ShowVrApp; _p.ShowSessionInfo = ShowSessionInfo; _p.PrivacyMode = PrivacyMode; _p.ShowWhenIdle = ShowWhenIdle;
        _p.Save(AppPaths.DiscordSettingsFile);   // the host process reloads this file
        if (e.PropertyName == nameof(Enabled)) { if (Enabled) Main.Discord.Start(); else Main.Discord.Stop(); }
    }

    private void Validate()
    {
        IdError = !UseCustomApplication || PresenceSettings.IsValidApplicationId(ApplicationId.Trim()) ? ""
                : "An Application ID is a 17-20 digit number. Until it is valid, the built-in KineForge application is used.";
        AssetError = new[] { LargeImageKey, SmallImageKey }.Any(k => k.Trim().Length > 0 && !PresenceSettings.IsValidAssetKey(k.Trim()))
            ? "Asset keys are the names of images you uploaded under Rich Presence → Art Assets (or an https URL)." : "";
    }

    public override void OnStatus(JsonObject s)
    {
        var ctx = new PresenceContext(St.S(s, "mode"), St.S(s, "pose"), St.S(s, "profile"), "VRChat", (int)St.D(s, "outputs.vrchatOsc.slots"), St.D(s, "stats.loopHz"), St.B(s, "simulated"), St.S(s, "mode") == "live",
            DiscordHostService.ReadStatus() is { } st && St.S(st, "trackingState").Length > 0 ? St.S(st, "trackingState") : "Idle");
        PreviewDetails = PresenceTemplate.Render(DetailsTemplate, ctx, PrivacyMode);
        PreviewState = ShowSessionInfo ? PresenceTemplate.Render(StateTemplate, ctx, PrivacyMode) : "";
        var ds = DiscordHostService.ReadStatus();
        Connection = !Enabled ? "Rich Presence is off." : !Main.Discord.Running ? "Presence host is not running." : ds == null ? "Starting…"
            : $"{St.S(ds, "state")}" + (St.S(ds, "user").Length > 0 ? " as " + St.S(ds, "user") : "") + (St.S(ds, "error").Length > 0 ? " · " + St.S(ds, "error") : "");
    }

    [RelayCommand] private void Restart() { Main.Discord.Stop(); if (Enabled) Main.Discord.Start(); }
}
