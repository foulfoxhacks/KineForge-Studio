// SPDX-License-Identifier: Apache-2.0
using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KineForge.Common;
using KineForge.Common.Model;
using KineForge.Common.Storage;
using KineForge.Studio.Services;

namespace KineForge.Studio.ViewModels;

internal static class Icons
{
    public const string Dashboard = "M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z";
    public const string Live = "M12 2a2 2 0 110 4 2 2 0 010-4zm-3 6h6l1 6h-2l-1 8h-2l-1-8H8l1-6z";
    public const string Calibration = "M12 2v3m0 14v3M2 12h3m14 0h3M12 7a5 5 0 100 10 5 5 0 000-10zm0 3a2 2 0 110 4 2 2 0 010-4z";
    public const string Devices = "M4 6h16v10H4zM8 20h8M12 16v4";
    public const string Estimation = "M4 18l5-6 4 3 7-9M4 6h4M16 18h4";
    public const string Camera = "M4 7h3l2-3h6l2 3h3v12H4zM12 10a3 3 0 110 6 3 3 0 010-6z";
    public const string Trackers = "M12 3l7 4v10l-7 4-7-4V7zM12 8v8M8 10l8 4";
    public const string Spatial = "M3 5h12v9H3zM9 14v3M6 17h6M17 8h4v11h-9v-2";
    public const string SteamVr = "M3 9h18v7a2 2 0 01-2 2h-4l-3-3-3 3H5a2 2 0 01-2-2zM7 12h2m6 0h2";
    public const string Osc = "M3 12h3l3-7 4 14 3-7h5";
    public const string Discord = "M5 5h14v10H9l-4 4zM9 10h.01M15 10h.01";
    public const string Profiles = "M4 4h16v3H4zM4 10.5h16v3H4zM4 17h10v3H4z";
    public const string Diagnostics = "M3 12h4l2-5 4 10 2-5h6";
    public const string Extensions = "M10 3h4v4h4v4h-2a2 2 0 100 4h2v4h-4v-2a2 2 0 10-4 0v2H6v-4H4a2 2 0 110-4h2V7h4z";
    public const string Settings = "M12 9a3 3 0 110 6 3 3 0 010-6zM4 12h2m12 0h2M12 4v2m0 12v2M6.3 6.3l1.4 1.4m8.6 8.6l1.4 1.4m0-11.4l-1.4 1.4m-8.6 8.6l-1.4 1.4";
    public const string Motion = "M4 5h16v14H4zM10 9l5 3-5 3zM4 9h2m-2 6h2m12-6h2m-2 6h2";
    public const string About = "M12 3a9 9 0 110 18 9 9 0 010-18zm0 7v6m0-9v.01";
}

internal static class St
{
    public static double D(JsonObject? s, string p) => s == null ? 0 : Json.D(s, p);
    public static bool B(JsonObject? s, string p) => s != null && Json.B(s, p);
    public static string S(JsonObject? s, string p) => Json.S(s, p);
}

// ======================================================================== Dashboard
/// <summary>How ready one part of the setup is. Drives the dot colour on the dashboard.</summary>
public enum Readiness { Off, Good, Warn, Bad }

/// <summary>One line of the dashboard checklist: a coloured dot, what it is, its state, and a page that fixes it.</summary>
public sealed partial class CheckRow : ObservableObject
{
    private static readonly Avalonia.Media.IBrush GoodB = Avalonia.Media.Brush.Parse("#4ADE80");
    private static readonly Avalonia.Media.IBrush WarnB = Avalonia.Media.Brush.Parse("#E0A040");
    private static readonly Avalonia.Media.IBrush BadB = Avalonia.Media.Brush.Parse("#E0605A");
    private static readonly Avalonia.Media.IBrush OffB = Avalonia.Media.Brush.Parse("#5B6573");
    public CheckRow(string title, string page, string action) { Title = title; Page = page; ActionLabel = action; }
    public string Title { get; }
    /// <summary>Title of the page that sets this up.</summary>
    public string Page { get; }
    public string ActionLabel { get; }
    [ObservableProperty] private string _detail = "Waiting for the engine";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Dot))] private Readiness _state;
    public Avalonia.Media.IBrush Dot => State switch { Readiness.Good => GoodB, Readiness.Warn => WarnB, Readiness.Bad => BadB, _ => OffB };
    public void Set(Readiness state, string detail) { State = state; Detail = detail; }
    /// <summary>Opens <see cref="Page"/>; set by the dashboard.</summary>
    public Action<string>? Navigate { get; set; }
    [RelayCommand] private void Open() => Navigate?.Invoke(Page);
}

public sealed partial class DashboardViewModel : PageViewModel
{
    public DashboardViewModel(MainViewModel m) : base(m, "Dashboard", Icons.Dashboard, "Engine health and tracking at a glance")
    {
        Checks = new() { Headset, Body, Vrchat, SteamVr, Camera, Discord };
        foreach (var c in Checks) c.Navigate = Open;
        m.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.EngineOnline) or nameof(MainViewModel.EngineStarting)) UpdateHero();
        };
        UpdateHero();
    }

    // --- Hero: the one thing to know and the one thing to do next.
    [ObservableProperty] private string _heroTitle = "";
    [ObservableProperty] private string _heroText = "";
    [ObservableProperty] private Avalonia.Media.IBrush _heroBrush = Avalonia.Media.Brush.Parse("#5B6573");
    [ObservableProperty] private bool _canStartLive;
    [ObservableProperty] private bool _canDemo;
    [ObservableProperty] private bool _canStop;
    [ObservableProperty] private bool _engineUp;
    private string _mode = "";

    // --- Numbers, shown once the engine is up.
    [ObservableProperty] private string _rate = "—";
    [ObservableProperty] private string _pose = "—";
    [ObservableProperty] private string _bodyHeight = "—";
    [ObservableProperty] private string _estimate = "—";
    [ObservableProperty] private string _resources = "—";
    [ObservableProperty] private bool _simulated;

    // --- Checklist.
    public CheckRow Headset { get; } = new("Headset (SteamVR)", "SteamVR", "SteamVR");
    public CheckRow Body { get; } = new("Body size", "Calibration", "Calibrate");
    public CheckRow Vrchat { get; } = new("VRChat OSC", "VRChat OSC", "Set up");
    public CheckRow SteamVr { get; } = new("SteamVR trackers", "SteamVR", "Set up");
    public CheckRow Camera { get; } = new("Camera tracking", "Camera Tracking", "Open");
    public CheckRow Discord { get; } = new("Discord presence", "Discord", "Open");
    public ObservableCollection<CheckRow> Checks { get; }

    public ObservableCollection<string> Issues { get; } = new();
    public ObservableCollection<string> Errors { get; } = new();
    public event Action<PoseSnapshot>? PoseArrived;
    private uint _lastDriverHb;
    private int _hbTicks;

    public override void OnPose(PoseSnapshot snap) => PoseArrived?.Invoke(snap);

    [RelayCommand] private Task StartLive() => SetModeAsync("live");
    [RelayCommand] private Task Demo() => SetModeAsync("simulation");
    [RelayCommand] private Task Stop() => Main.SetModeAsync("stopped");
    private void Open(string page)
    {
        var p = Main.Pages.FirstOrDefault(x => x.Title == page);
        if (p != null) Main.SelectedPage = p;
    }

    private async Task SetModeAsync(string mode)
    {
        if (!Main.EngineOnline) await Main.StartEngineAsync();
        await Main.SetModeAsync(mode);
    }

    private void UpdateHero()
    {
        EngineUp = Main.EngineOnline;
        Avalonia.Media.IBrush B(string c) => Avalonia.Media.Brush.Parse(c);
        if (Main.EngineStarting)
        {
            (HeroTitle, HeroText, HeroBrush) = ("Starting the engine…", "This takes a few seconds.", B("#E0A040"));
            CanStartLive = CanDemo = CanStop = false;
            return;
        }
        if (!Main.EngineOnline)
        {
            (HeroTitle, HeroText, HeroBrush) = ("Ready when you are",
                "Start live tracking to drive your avatar from your headset and controllers, or try the demo to see KineForge without VR.", B("#8B5CF6"));
            CanStartLive = CanDemo = true; CanStop = false;
            foreach (var c in Checks) c.Set(Readiness.Off, "Checked once the engine runs");
            Rate = Pose = BodyHeight = Estimate = Resources = "—";
            Simulated = false;
            Issues.Clear(); Errors.Clear();
            return;
        }
        switch (_mode)
        {
            case "live":
                (HeroTitle, HeroText, HeroBrush) = ("Live tracking", "Your headset and controllers are driving the skeleton.", B("#4ADE80"));
                break;
            case "simulation":
                (HeroTitle, HeroText, HeroBrush) = ("Demo running", "This motion is generated, not read from your body. It is never sent to SteamVR; VRChat OSC receives it only if that output is on.", B("#E0A040"));
                break;
            case "replay":
                (HeroTitle, HeroText, HeroBrush) = ("Replaying a recording", "The skeleton follows a saved recording.", B("#E0A040"));
                break;
            default:
                (HeroTitle, HeroText, HeroBrush) = ("Engine running, not tracking", "Start live tracking when your headset is on.", B("#8B5CF6"));
                break;
        }
        bool tracking = _mode is "live" or "simulation" or "replay";
        CanStartLive = _mode != "live";
        CanDemo = !tracking;
        CanStop = tracking;
    }

    public override void OnStatus(JsonObject s)
    {
        _mode = St.S(s, "mode");
        Simulated = St.B(s, "simulated");
        Rate = $"{St.D(s, "stats.loopHz"):0} Hz";
        Pose = St.S(s, "pose") is { Length: > 0 } p ? $"{char.ToUpperInvariant(p[0])}{p[1..]} · {St.D(s, "poseConfidence") * 100:0}%" : "—";
        Estimate = $"Estimation {St.D(s, "stats.estimateMsAvg"):0.000} ms avg · {St.D(s, "stats.estimateMsMax"):0.00} ms max";
        double? gpu = Main.Gpu.Sample();
        Resources = $"Engine CPU {St.D(s, "stats.cpuPercent"):0.0}% · {St.D(s, "stats.memoryMb"):0} MB" + (gpu != null ? $" · GPU {gpu:0}%" : "");
        UpdateHero();

        // Headset
        if (!St.B(s, "openvr.runtimeInstalled")) Headset.Set(Readiness.Bad, "SteamVR is not installed");
        else if (!St.B(s, "openvr.connected")) Headset.Set(Readiness.Off, "SteamVR is not running");
        else if (St.B(s, "openvr.hmdPresent")) Headset.Set(Readiness.Good, "Headset tracked");
        else Headset.Set(Readiness.Warn, "SteamVR is running, but there is no headset pose");

        // Body
        int hs = (int)St.D(s, "heightSource");
        BodyHeight = $"{St.D(s, "height"):0.00} m";
        Body.Set(hs == 0 ? Readiness.Warn : Readiness.Good,
            hs switch { 1 => $"{St.D(s, "height"):0.00} m, entered by you", 2 => $"{St.D(s, "height"):0.00} m, measured", _ => "Using the 1.70 m reference: set your height" });

        // VRChat
        if (!St.B(s, "outputs.vrchatOsc.enabled")) Vrchat.Set(Readiness.Off, "Off");
        else if (St.D(s, "outputs.vrchatOsc.errors") > 0) Vrchat.Set(Readiness.Warn, $"{St.D(s, "outputs.vrchatOsc.errors")} send errors → {St.S(s, "outputs.vrchatOsc.target")}");
        else if (St.D(s, "outputs.vrchatOsc.packetsPerSecond") > 0) Vrchat.Set(Readiness.Good, $"Sending {St.D(s, "outputs.vrchatOsc.packetsPerSecond"):0} msg/s → {St.S(s, "outputs.vrchatOsc.target")}");
        else Vrchat.Set(Readiness.Good, $"On → {St.S(s, "outputs.vrchatOsc.target")} (sends while tracking)");

        // SteamVR driver
        uint hb = (uint)St.D(s, "outputs.steamvr.driverHeartbeat");
        _hbTicks = hb != _lastDriverHb ? 0 : _hbTicks + 1;
        _lastDriverHb = hb;
        bool driverAlive = hb != 0 && _hbTicks < 4;
        if (!St.B(s, "outputs.steamvr.enabled")) SteamVr.Set(Readiness.Off, "Off (not needed for VRChat OSC)");
        else if (driverAlive) SteamVr.Set(Readiness.Good, $"Driver connected · {St.D(s, "outputs.steamvr.driverTrackers")} trackers");
        else SteamVr.Set(Readiness.Warn, "On, but the driver is not loaded");

        // Camera
        if (St.B(s, "camera.fresh"))
            Camera.Set(St.B(s, "camera.personDetected") ? Readiness.Good : Readiness.Warn,
                $"{St.D(s, "camera.fps"):0} fps · {St.D(s, "camera.inferenceMs"):0} ms · " + (St.B(s, "camera.personDetected") ? "you are in view" : "no one in view"));
        else Camera.Set(Readiness.Off, Main.Camera.Running ? Main.Camera.Status : "Off");

        // Discord
        var ds = DiscordHostService.ReadStatus();
        if (!Main.Settings.DiscordEnabled) Discord.Set(Readiness.Off, "Off");
        else if (ds == null) Discord.Set(Readiness.Warn, "Starting…");
        else Discord.Set(St.S(ds, "error").Length > 0 ? Readiness.Warn : Readiness.Good,
            St.S(ds, "state") + (St.S(ds, "error").Length > 0 ? " · " + St.S(ds, "error") : ""));

        Issues.Clear();
        if (_mode == "live" && !St.B(s, "openvr.hmdPresent")) Issues.Add("Live mode needs SteamVR with a tracked headset. Start SteamVR, or try the demo.");
        if (St.B(s, "outputs.steamvr.enabled") && !driverAlive) Issues.Add("SteamVR output is on but the driver is not loaded. Register it on the SteamVR page and restart SteamVR.");
        if (St.D(s, "stats.loopHz") > 0 && St.D(s, "stats.loopHz") < St.D(s, "stats.targetHz") * 0.85) Issues.Add("The engine is running below its target rate.");
        Errors.Clear();
        foreach (var e in s["errors"]?.AsArray() ?? new JsonArray()) Errors.Add(e?.ToString() ?? "");
    }
}

// ======================================================================== Live tracking
public sealed partial class JointRow : ObservableObject
{
    public JointRow(int i) { Index = i; Name = Skeleton.JointNames[i]; DisplayName = Friendly(Name); SetSource(0); }
    public int Index { get; }
    public string Name { get; }
    /// <summary>"LeftShoulder" as "Left shoulder".</summary>
    public string DisplayName { get; }
    /// <summary>The joint's source colour, as drawn in the 3D view.</summary>
    [ObservableProperty] private Avalonia.Media.IBrush _sourceBrush = Avalonia.Media.Brushes.Transparent;
    private int _sourceIndex = -1;
    public void SetSource(int source)
    {
        if (source == _sourceIndex) return;
        _sourceIndex = source;
        var colors = KineForge.Studio.Controls.SkeletonView.SourceColors;
        SourceBrush = new Avalonia.Media.SolidColorBrush(colors[Math.Clamp(source, 0, colors.Length - 1)]);
    }
    private static string Friendly(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ") is var s && s.Length > 1
            ? s[0] + s[1..].ToLowerInvariant() : s;
    [ObservableProperty] private string _source = "";
    [ObservableProperty] private string _confidence = "";
    [ObservableProperty] private string _position = "";
    [ObservableProperty] private bool _valid;
}

public sealed partial class LiveTrackingViewModel : PageViewModel
{
    public LiveTrackingViewModel(MainViewModel m) : base(m, "Live Tracking", Icons.Live, "3D view of the estimated skeleton")
    {
        for (int i = 0; i < Skeleton.JointCount; i++) Joints.Add(new JointRow(i));
        RefreshRecordings();
    }

    public ObservableCollection<JointRow> Joints { get; } = new();
    public ObservableCollection<string> Recordings { get; } = new();
    public string[] Scripts { get; } = { "cycle", "standing", "walking", "running", "crouching", "sitting", "lying" };
    [ObservableProperty] private string _script = "cycle";
    [ObservableProperty] private string? _selectedRecording;
    [ObservableProperty] private bool _paused;
    [ObservableProperty] private bool _showTrails = true;
    [ObservableProperty] private bool _showGrid = true;
    [ObservableProperty] private int _selectedJoint = -1;
    [ObservableProperty] private bool _recording;
    [ObservableProperty] private string _frameInfo = "";
    [ObservableProperty] private string _selectedInfo = "Click a joint to inspect it.";

    public event Action<PoseSnapshot>? PoseArrived;
    // Overlays: extra skeletons and labels, fetched from the engine only while one is switched on.
    [ObservableProperty] private bool _showRaw, _showFused, _showEstimate, _showPredicted, _showContacts, _showHeatmap;
    [ObservableProperty] private string _feetInfo = "";
    public event Action<OverlayFrame?>? OverlayArrived;
    private bool _overlayBusy;
    private long _lastOverlay;
    private async Task FetchOverlay()
    {
        if (_overlayBusy) return;
        _overlayBusy = true;
        try
        {
            var r = await Main.CallAsync("overlay");
            if (!St.B(r, "ok")) { OverlayArrived?.Invoke(null); return; }
            var o = OverlayFrame.Parse(r!);
            OverlayArrived?.Invoke(o);
            FeetInfo = $"left foot {o.Feet[0]}{(o.Locked[0] ? " (locked)" : "")} · right foot {o.Feet[1]}{(o.Locked[1] ? " (locked)" : "")}" + (o.Intersecting ? " · limbs intersecting" : "");
            if (SelectedJoint is >= 0 and < Skeleton.JointCount) SelectedSources = $"recovery: {o.Recovery[SelectedJoint]}\n{(o.Attribution[SelectedJoint].Length > 0 ? o.Attribution[SelectedJoint] : "no device on this joint")}";
        }
        finally { _overlayBusy = false; }
    }
    [ObservableProperty] private string _selectedSources = "";
    public event Action? ClearTrailsRequested, ResetViewRequested;
    private long _lastTable;

    public override void OnPose(PoseSnapshot s)
    {
        if (Paused) return;
        PoseArrived?.Invoke(s);
        long now = Environment.TickCount64;
        if (now - _lastOverlay > 40) { _lastOverlay = now; _ = FetchOverlay(); }
        if (now - _lastTable < 100) return;
        _lastTable = now;
        for (int i = 0; i < Skeleton.JointCount; i++)
        {
            var j = s.Joints[i];
            var r = Joints[i];
            r.Valid = j.Valid;
            r.Source = Skeleton.Source(j.Source);
            r.SetSource(j.Source);
            r.Confidence = $"{j.Confidence * 100:0}%";
            r.Position = $"{j.Position.X:+0.00;-0.00} {j.Position.Y:+0.00;-0.00} {j.Position.Z:+0.00;-0.00}";
        }
        FrameInfo = $"frame {s.FrameIndex} · {s.EngineHz:0} Hz · {Skeleton.Pose(s.Pose)} · latency {s.PipelineLatencyMs:0.0} ms";
        if (SelectedJoint >= 0 && SelectedJoint < Skeleton.JointCount)
        {
            var j = s.Joints[SelectedJoint];
            var e = System.Numerics.Vector3.Zero;
            SelectedInfo = $"{Skeleton.JointNames[SelectedJoint]}\nsource {Skeleton.Source(j.Source)} · confidence {j.Confidence * 100:0}%\n" +
                           $"position {j.Position.X:0.000}, {j.Position.Y:0.000}, {j.Position.Z:0.000} m\n" +
                           $"rotation w{j.Rotation.W:0.000} x{j.Rotation.X:0.000} y{j.Rotation.Y:0.000} z{j.Rotation.Z:0.000}" + (j.Valid ? "" : "\n(not valid this frame)");
        }
    }

    public override void OnStatus(JsonObject s) => Recording = St.B(s, "recording");

    [RelayCommand] private Task Live() => Main.SetModeAsync("live");
    [RelayCommand] private async Task Simulate()
    {
        var r = await Main.CallAsync("setMode", ("mode", "simulation"), ("script", Script));
        Main.ShowToast(r?["ok"]?.GetValue<bool>() == true ? $"Simulation: {Script} (demo data)" : "Engine not running");
    }
    [RelayCommand] private Task StopTracking() => Main.SetModeAsync("stopped");
    [RelayCommand] private void ClearTrails() => ClearTrailsRequested?.Invoke();
    [RelayCommand] private void ResetView() => ResetViewRequested?.Invoke();

    [RelayCommand]
    private async Task ToggleRecord()
    {
        if (Recording)
        {
            var r = await Main.CallAsync("record", ("action", "stop"));
            Main.ShowToast($"Recording saved ({r?["frames"]} frames)");
            Recording = false;
            RefreshRecordings();
        }
        else
        {
            var file = Path.Combine(AppPaths.Recordings, DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".kfrec");
            var r = await Main.CallAsync("record", ("action", "start"), ("file", file));
            Recording = r?["ok"]?.GetValue<bool>() == true;
            Main.ShowToast(Recording ? "Recording tracking inputs (no camera images)" : St.S(r, "error") is { Length: > 0 } e ? e : "Engine not running");
        }
    }

    [RelayCommand]
    private void RefreshRecordings()
    {
        Recordings.Clear();
        foreach (var f in RecordingFiles.List()) Recordings.Add(f);
        SelectedRecording ??= Recordings.FirstOrDefault();
    }

    [RelayCommand]
    private async Task Replay()
    {
        if (SelectedRecording == null) { Main.ShowToast("Record something first"); return; }
        var r = await Main.CallAsync("setMode", ("mode", "replay"), ("file", Path.Combine(AppPaths.Recordings, SelectedRecording)));
        Main.ShowToast(r?["ok"]?.GetValue<bool>() == true ? "Replaying " + SelectedRecording : St.S(r, "error") is { Length: > 0 } e ? e : "Engine not running");
    }

    [RelayCommand]
    private void DeleteRecording()
    {
        if (SelectedRecording == null) return;
        try { RecordingFiles.Delete(SelectedRecording); } catch (Exception e) { Main.ShowToast(e.Message); }
        SelectedRecording = null;
        RefreshRecordings();
    }
}

// ======================================================================== Calibration
public sealed partial class CalibrationViewModel : PageViewModel
{
    public CalibrationViewModel(MainViewModel m) : base(m, "Calibration", Icons.Calibration, "Body measurements, floor, tracker and camera alignment")
    {
        m.ProfileChanged += LoadBody;
        LoadBody();
        LoadHistory();
    }

    [ObservableProperty] private decimal? _heightCm;
    [ObservableProperty] private string _bodySummary = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _hmdPresent;
    [ObservableProperty] private bool _controllersPresent;
    public ObservableCollection<CalibrationRow> History { get; } = new();

    private void LoadBody()
    {
        double h = Json.D(Main.Profile, "body.height", 1.7);
        string src = Json.S(Main.Profile, "body.heightSource", "reference");
        BodySummary = $"Height {h:0.00} m ({src switch { "user" => "entered by you", "measured" => "measured from headset", _ => "reference - not calibrated" }}) · " +
                      $"floor offset {Json.D(Main.Profile, "estimation.floorOffset") * 100:0.0} cm · arm scale {Json.D(Main.Profile, "body.armScale", 1):0.00}";
        if (src != "reference") HeightCm ??= (decimal)Math.Round(h * 100);
    }

    private void LoadHistory()
    {
        History.Clear();
        foreach (var r in Main.Db.CalibrationHistory(30)) History.Add(r);
    }

    public override void OnStatus(JsonObject s)
    {
        HmdPresent = St.B(s, "openvr.hmdPresent");
        ControllersPresent = s["joints"]?.AsArray().Any(j => j?["name"]?.ToString() is "LeftHand" or "RightHand" && j["source"]?.ToString() == "Controller") ?? false;
    }

    private async Task<bool> Run(string type, string label, params (string, JsonNode?)[] extra)
    {
        if (Busy) return false;
        Busy = true;
        try
        {
            var args = new List<(string, JsonNode?)> { ("type", type) };
            args.AddRange(extra);
            var r = await Main.CallAsync("calibrate", args.ToArray());
            if (r == null) { Message = "Engine not running."; return false; }
            Message = St.S(r, "message");
            bool ok = r["ok"]?.GetValue<bool>() == true;
            if (ok && r["pending"]?.GetValue<bool>() == true)
            {
                // Engine collects samples, then reports through status.calibration.
                for (int i = 0; i < 120; i++)
                {
                    await Task.Delay(250);
                    var s = await Main.CallAsync("status");
                    if (s == null) break;
                    if (St.S(s, "calibration.active").Length == 0)
                    {
                        ok = St.B(s, "calibration.last.ok");
                        Message = St.S(s, "calibration.last.message");
                        break;
                    }
                }
            }
            Main.Db.AddCalibration(label, ok, Message, Main.ProfileName);
            if (ok) await Main.PullProfileFromEngineAsync();
            LoadHistory();
            return ok;
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    public async Task SetHeight()
    {
        if (HeightCm is not { } cm || cm < 100 || cm > 240) { Message = "Enter your height between 100 and 240 cm."; return; }
        await Run("height", "height", ("height", (double)cm / 100.0));
    }
    [RelayCommand] public Task Standing() => Run("standing", "standing");
    [RelayCommand] private Task Floor() => Run("floor", "floor");
    [RelayCommand] private Task ArmSpan() => Run("armspan", "arm span");
    [RelayCommand] private Task TrackerOffsets() => Run("trackerOffsets", "tracker offsets");
    [RelayCommand] private Task ClearTrackerOffsets() => Run("clearTrackerOffsets", "clear tracker offsets");
    [RelayCommand] private Task CameraFacing() => Run("cameraFacing", "camera facing");
    [RelayCommand] private Task CameraPrecise() => Run("cameraPrecise", "camera precise");
    [RelayCommand] private async Task Cancel() { await Main.CallAsync("calibrate", ("type", "cancel")); Message = "Cancelled."; }
}

// ======================================================================== Devices
public sealed partial class DeviceItem : ObservableObject
{
    private readonly DevicesViewModel _owner;
    public DeviceItem(DevicesViewModel owner, string serial) { _owner = owner; Serial = serial; }
    public string Serial { get; }
    [ObservableProperty] private string _model = "";
    [ObservableProperty] private string _kind = "";
    [ObservableProperty] private string _role = "";
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private string _battery = "";
    [ObservableProperty] private bool _isTracker;
    [ObservableProperty] private string _assignment = DevicesViewModel.None;
    internal bool Updating;
    public string[] Choices => DevicesViewModel.JointChoices;
    private string _known = DevicesViewModel.None;
    partial void OnAssignmentChanged(string value)
    {
        // A ComboBox writes null while its page is being taken down; that is not a choice of the user.
        if (value == null) { Assignment = _known; return; }
        if (value == _known) return;
        _known = value;
        if (!Updating) _owner.Assign(this, value);
    }
}

public sealed partial class DevicesViewModel : PageViewModel
{
    public const string None = "(not assigned)";
    public DevicesViewModel(MainViewModel m) : base(m, "Devices", Icons.Devices, "Everything SteamVR reports, and tracker body assignments") { }

    public ObservableCollection<DeviceItem> Items { get; } = new();
    public static string[] JointChoices { get; } = new[] { None }.Concat(Skeleton.TrackableJoints).ToArray();
    [ObservableProperty] private string _summary = "";
    private int _tick;

    public override void OnShown() => _ = Refresh();
    public override void OnStatus(JsonObject s)
    {
        if (Main.SelectedPage == this && ++_tick % 2 == 0) _ = Refresh();
    }

    [RelayCommand]
    public async Task Refresh()
    {
        var r = await Main.CallAsync("devices");
        if (r == null) { Summary = "Engine not running."; return; }
        var arr = r["devices"]?.AsArray() ?? new JsonArray();
        var assignments = Json.Get(Main.Profile, "inputs.openvr.trackerAssignments") as JsonObject;
        var seen = new HashSet<string>();
        foreach (var d in arr)
        {
            if (d == null || d["virtual"]?.GetValue<bool>() == true) continue;
            string serial = d["serial"]?.ToString() ?? "";
            seen.Add(serial);
            var item = Items.FirstOrDefault(i => i.Serial == serial);
            if (item == null) { item = new DeviceItem(this, serial); Items.Add(item); }
            item.Updating = true;
            item.Model = d["model"]?.ToString() ?? "";
            item.Kind = d["class"]?.ToString() ?? "";
            item.IsTracker = item.Kind == "tracker";
            item.Role = new[] { d["role"]?.ToString(), d["trackerRole"]?.ToString() }.Where(x => !string.IsNullOrEmpty(x)).DefaultIfEmpty("—").Aggregate((a, b) => a + " · " + b)!;
            bool valid = d["poseValid"]?.GetValue<bool>() == true;
            item.State = d["connected"]?.GetValue<bool>() != true ? "disconnected" : valid ? $"tracking ({d["lastUpdateAgeMs"]?.GetValue<double>():0} ms)" : "no pose";
            double bat = d["battery"]?.GetValue<double>() ?? -1;
            item.Battery = bat >= 0 ? $"{bat * 100:0}%" : "—";
            string assigned = assignments?[serial]?.ToString() ?? "";
            item.Assignment = assigned.Length > 0 ? assigned : None;
            item.Updating = false;
        }
        foreach (var gone in Items.Where(i => !seen.Contains(i.Serial)).ToList()) Items.Remove(gone);
        Summary = arr.Count == 0 ? "No devices. Start SteamVR to see headsets, controllers and trackers." : $"{Items.Count} device(s) · {Items.Count(i => i.IsTracker)} tracker(s)";
    }

    internal void Assign(DeviceItem item, string joint)
    {
        var assignments = Json.Get(Main.Profile, "inputs.openvr.trackerAssignments") as JsonObject ?? new JsonObject();
        if (joint == None) assignments.Remove(item.Serial); else assignments[item.Serial] = joint;
        Json.Set(Main.Profile, "inputs.openvr.trackerAssignments", assignments.DeepClone());
        Main.Db.SetDevice(item.Serial, joint == None ? "" : joint, item.Model);
        Main.ScheduleSave();
        Main.ShowToast(joint == None ? $"{item.Serial}: unassigned (uses SteamVR role)" : $"{item.Serial} → {joint}");
    }
}

// ======================================================================== Estimation
public sealed class EstimationViewModel : PageViewModel
{
    public EstimationViewModel(MainViewModel m) : base(m, "Estimation", Icons.Estimation, "How the body is inferred when joints are not tracked")
    {
        string[] jm = { "auto", "estimate", "tracker", "camera", "disabled" };
        Groups = new[]
        {
            new FieldGroup("Smoothing & latency", "Smoothing trades jitter for lag. Prediction extrapolates the headset only, and stops after 120 ms without data.",
                new NumberField(m, "estimation.smoothing", "Smoothing", 0, 1, 0.01),
                new NumberField(m, "estimation.predictionMs", "Prediction", 0, 50, 1, "ms", format: "0"),
                new NumberField(m, "engine.rateHz", "Engine rate", 30, 144, 1, "Hz", "Internal solve rate. VRChat OSC is sent at its own rate.", "0")),
            new FieldGroup("Body orientation & balance", "",
                new NumberField(m, "estimation.bodyYawDeadzoneDeg", "Head-turn deadzone", 0, 90, 1, "°", "How far you can turn your head before the hips follow.", "0"),
                new NumberField(m, "estimation.leanCounterbalance", "Hip counterbalance", 0, 1, 0.01, "", "How much the hips move back when you lean forward."),
                new BoolField(m, "estimation.estimateElbows", "Estimate elbows from controllers")),
            new FieldGroup("Feet & stepping", "Procedural stepping places feet when the head moves; real trackers always take precedence.",
                new NumberField(m, "estimation.stepThreshold", "Step trigger distance", 0.05, 0.6, 0.01, "m"),
                new NumberField(m, "estimation.stepDuration", "Step duration", 0.1, 0.8, 0.01, "s"),
                new NumberField(m, "estimation.stepHeight", "Step height", 0, 0.25, 0.01, "m"),
                new NumberField(m, "estimation.floorOffset", "Floor offset", -0.3, 0.3, 0.005, "m", format: "0.000"),
                new NumberField(m, "estimation.seatHeight", "Seat height (sitting)", 0.2, 0.8, 0.01, "m"),
                new NumberField(m, "estimation.kneeStability", "Knee steadiness", 0, 1, 0.05, "", "Higher values stop the knees from swinging when you turn or step.")),
            new FieldGroup("Ground contact & foot locking", "A tracked foot that is low and slow is pinned to the floor, so it does not slide. The lock ends when the foot lifts, moves fast or drifts away. Uncertain feet are never locked.",
                new BoolField(m, "contact.enabled", "Detect ground contact"),
                new BoolField(m, "contact.lockFeet", "Lock planted feet"),
                new NumberField(m, "contact.contactHeight", "Contact height", 0.01, 0.15, 0.005, "m", format: "0.000"),
                new NumberField(m, "contact.releaseHeight", "Release height", 0.02, 0.3, 0.005, "m", format: "0.000"),
                new NumberField(m, "contact.contactSpeed", "Contact speed", 0.05, 1, 0.01, "m/s"),
                new NumberField(m, "contact.releaseSpeed", "Release speed", 0.1, 3, 0.05, "m/s"),
                new NumberField(m, "contact.releaseDistance", "Release distance", 0.02, 0.3, 0.01, "m"),
                new NumberField(m, "contact.releaseSeconds", "Release fade", 0.02, 0.5, 0.01, "s")),
            new FieldGroup("Joint limits", "Keeps estimated joints inside a human range. Joints measured by a device are never moved. Avatar profiles can bring their own limits.",
                new BoolField(m, "constraints.enabled", "Apply joint limits"),
                new NumberField(m, "constraints.kneeMaxFlexionDeg", "Knee bend", 60, 175, 1, "°", format: "0"),
                new NumberField(m, "constraints.spineMaxBendDeg", "Spine bend per segment", 5, 90, 1, "°", format: "0"),
                new NumberField(m, "constraints.hipFlexionDeg", "Hip forward", 45, 170, 1, "°", format: "0"),
                new NumberField(m, "constraints.hipExtensionDeg", "Hip backward", 0, 90, 1, "°", format: "0"),
                new NumberField(m, "constraints.hipAbductionDeg", "Hip sideways", 10, 90, 1, "°", format: "0"),
                new NumberField(m, "constraints.shoulderGirdle", "Shoulder reach", 0, 0.12, 0.005, "m", format: "0.000")),
            new FieldGroup("Loss recovery", "When a device disappears its last pose is held briefly, then blended into the estimate. Held joints are labelled Predicted, blending ones Reconstructed.",
                new NumberField(m, "recovery.holdSeconds", "Hold last pose", 0, 1, 0.05, "s"),
                new NumberField(m, "recovery.reconstructSeconds", "Blend to estimate", 0.05, 2, 0.05, "s"),
                new NumberField(m, "recovery.reacquireSeconds", "Blend back to device", 0.05, 2, 0.05, "s")),
            new FieldGroup("Synchronization", "Devices slower than the engine are shown slightly delayed so that their motion can be interpolated. Full-rate devices are never delayed.",
                new BoolField(m, "sync.interpolate", "Interpolate slow devices"),
                new NumberField(m, "sync.maxBufferMs", "Maximum added delay", 0, 100, 1, "ms", format: "0"),
                new NumberField(m, "sync.handoverSeconds", "Source handover", 0, 1, 0.05, "s"),
                new NumberField(m, "sync.imuDriftSeconds", "IMU drift correction", 0, 60, 1, "s", "Needs a tracker on the same joint. 0 turns it off.", "0")),
            new FieldGroup("Personalization (optional)", "Learns the difference between your trackers and the estimate, and uses it when trackers are off. Stored only on this computer; delete it any time below.",
                new BoolField(m, "personalization.learning", "Learn while trackers are on"),
                new BoolField(m, "personalization.enabled", "Use what was learned")),
            new FieldGroup("Pose detection", "Auto picks standing, crouching, sitting, kneeling, reclining or lying from your head height and motion. Force a pose when auto guesses wrong.",
                new ChoiceField(m, "pose.mode", "Pose mode", new[] { "auto", "standing", "sitting", "lying" }),
                new BoolField(m, "pose.allowAutoSitting", "Allow automatic sitting detection"),
                new NumberField(m, "pose.dwellSeconds", "Pose change delay", 0.1, 2, 0.05, "s"),
                new NumberField(m, "estimation.transitionSeconds", "Pose blend time", 0.1, 1.5, 0.05, "s")),
            new FieldGroup("Body proportions", "Scales are relative to proportions derived from your height. Leave at 1.00 unless the avatar looks wrong.",
                new NumberField(m, "body.armScale", "Arm length", 0.8, 1.2, 0.01),
                new NumberField(m, "body.legScale", "Leg length", 0.8, 1.2, 0.01),
                new NumberField(m, "body.torsoScale", "Torso length", 0.8, 1.2, 0.01),
                new NumberField(m, "body.shoulderScale", "Shoulder width", 0.8, 1.2, 0.01),
                new NumberField(m, "body.hipScale", "Hip width", 0.8, 1.2, 0.01)),
            new FieldGroup("Sensor fusion", "Relative trust when several sources report the same joint. A reliable tracker suppresses camera data for that joint. IMUs never set position.",
                new NumberField(m, "fusion.trackerWeight", "Tracker weight", 0, 20, 0.5, format: "0.0"),
                new NumberField(m, "fusion.imuWeight", "IMU weight", 0, 20, 0.5, format: "0.0"),
                new NumberField(m, "fusion.cameraWeight", "Camera weight", 0, 20, 0.5, format: "0.0"),
                new NumberField(m, "fusion.timeoutSeconds", "Source timeout", 0.05, 1, 0.01, "s")),
            new FieldGroup("Per-joint source", "auto = best available source; estimate ignores devices; tracker / camera prefer that source; disabled hides the joint.",
                Skeleton.JointNames.Select(j => (ProfileField)new ChoiceField(m, "fusion.jointModes." + j, j, jm)).ToArray()),
        };
    }
    public FieldGroup[] Groups { get; }
    public IAsyncRelayCommand DeletePersonalization => new AsyncRelayCommand(async () =>
        Main.ShowToast(St.B(await Main.CallAsync("personalization", ("action", "delete")), "ok") ? "Personalization data deleted" : "Engine not running"));
    public IAsyncRelayCommand ResetImuYaw => new AsyncRelayCommand(async () =>
        Main.ShowToast(await Main.CallAsync("imuYawReset") is { } r ? St.S(r, "message") + St.S(r, "error") : "Engine not running"));
}
