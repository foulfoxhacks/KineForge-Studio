// SPDX-License-Identifier: Apache-2.0
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KineForge.Common.Model;
using KineForge.Studio.Services;

namespace KineForge.Studio.ViewModels;

public sealed record SetupChoice(string Profile, string Title, string Description);

/// <summary>Eight-step first-run setup. Every step can be skipped; nothing is invented on the user's behalf.</summary>
public sealed partial class OnboardingViewModel : ObservableObject
{
    public OnboardingViewModel(MainViewModel main)
    {
        Main = main;
        Calibration = main.Pages.OfType<CalibrationViewModel>().First();
        _vrchatEnabled = Json.B(main.Profile, "outputs.vrchatOsc.enabled", true);
        _steamVrEnabled = Json.B(main.Profile, "outputs.steamvr.enabled");
        _discordEnabled = main.Settings.DiscordEnabled;
        Choice = Choices[0];
    }
    public MainViewModel Main { get; }
    public CalibrationViewModel Calibration { get; }

    public static readonly string[] StepTitles = { "Welcome", "System check", "Your setup", "Body", "Outputs", "Calibrate", "Test", "Finish" };
    public string[] Steps => StepTitles;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepTitle), nameof(CanBack), nameof(IsLast), nameof(NextLabel), nameof(Progress),
        nameof(IsStep0), nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(IsStep4), nameof(IsStep5), nameof(IsStep6), nameof(IsStep7))]
    private int _step;
    public string StepTitle => $"Step {Step + 1} of 8 · {StepTitles[Step]}";
    public double Progress => (Step + 1) / 8.0 * 100;
    public bool CanBack => Step > 0;
    public bool IsLast => Step == 7;
    public string NextLabel => IsLast ? "Finish" : "Next";
    public bool IsStep0 => Step == 0; public bool IsStep1 => Step == 1; public bool IsStep2 => Step == 2; public bool IsStep3 => Step == 3;
    public bool IsStep4 => Step == 4; public bool IsStep5 => Step == 5; public bool IsStep6 => Step == 6; public bool IsStep7 => Step == 7;

    // Step 2: system check
    [ObservableProperty] private string _checkEngine = "Checking…", _checkSteamVr = "Checking…", _checkHmd = "Checking…", _checkDriver = "", _cameraCheck = "Not checked", _checkDiscord = "";

    // Step 3: setup choice
    public SetupChoice[] Choices { get; } =
    {
        new("VRChat", "Headset + controllers only", "Estimates hips, legs and feet from your headset and controllers and sends them to VRChat over OSC."),
        new("Hybrid", "Headset + some trackers", "Uses real trackers where you have them (e.g. hips) and estimates the rest."),
        new("Physical Trackers", "Full tracker set", "SteamVR or SlimeVR trackers drive the body; estimation only fills gaps."),
        new("Webcam", "Headset + webcam", "Adds MediaPipe webcam body tracking (processed locally, never recorded)."),
    };
    [ObservableProperty] private SetupChoice _choice;

    // Step 5: outputs
    [ObservableProperty] private bool _vrchatEnabled, _steamVrEnabled, _discordEnabled;
    [ObservableProperty] private string _outputMessage = "";

    // Step 7: test
    public event Action<PoseSnapshot>? PoseArrived;
    [ObservableProperty] private string _liveInfo = "";
    [ObservableProperty] private bool _hmd;

    public void OnPose(PoseSnapshot s)
    {
        if (Step != 6) return;
        PoseArrived?.Invoke(s);
        LiveInfo = $"{Skeleton.Pose(s.Pose)} · {s.EngineHz:0} Hz · {s.State}" + (s.Flags.HasFlag(PoseFlags.Simulated) ? " · DEMO DATA" : "");
    }

    public void OnStatus(JsonObject s)
    {
        CheckEngine = $"Running ({St.S(s, "version")}, {St.D(s, "stats.loopHz"):0} Hz)";
        CheckSteamVr = !St.B(s, "openvr.runtimeInstalled") ? "Not installed - VRChat OSC works without it only if you use Quest standalone; estimation needs a PC VR headset pose."
            : St.B(s, "openvr.connected") ? "Running" : "Installed, not running - start SteamVR before tracking.";
        Hmd = St.B(s, "openvr.hmdPresent");
        CheckHmd = Hmd ? "Headset is tracking" : "No headset pose yet";
        CheckDriver = SteamVrDriver.IsRegistered(out _) ? "Registered" : SteamVrDriver.BundledDriverDir() != null ? "Not registered (optional, step 5)" : "Driver files not found";
        CheckDiscord = System.Diagnostics.Process.GetProcessesByName("Discord").Length > 0 ? "Discord is running (Rich Presence is optional)" : "Discord not running (optional)";
    }

    [RelayCommand]
    private async Task ScanCamera()
    {
        CameraCheck = "Looking for cameras…";
        var list = await Main.Camera.ListCamerasAsync();
        CameraCheck = Main.Camera.ExePath == null ? "Camera host not installed" : list.Count == 0 ? "No camera found" : $"{list.Count} camera(s) found";
    }

    [RelayCommand]
    private async Task Next()
    {
        if (Step == 0 && !Main.EngineOnline) await Main.StartEngineAsync();
        if (Step == 2) await Main.ActivateProfileAsync(Choice.Profile);
        if (Step == 4) await ApplyOutputs();
        if (IsLast) { Finish(); return; }
        Step++;
    }

    [RelayCommand] private void Back() { if (Step > 0) Step--; }
    [RelayCommand] private void Skip() => Finish();

    private async Task ApplyOutputs()
    {
        Json.Set(Main.Profile, "outputs.vrchatOsc.enabled", VrchatEnabled);
        Json.Set(Main.Profile, "outputs.steamvr.enabled", SteamVrEnabled);
        await Main.SaveProfileAsync();
        if (SteamVrEnabled && !SteamVrDriver.IsRegistered(out _) && SteamVrDriver.BundledDriverDir() is { } dir)
        {
            var (ok, o) = SteamVrDriver.Run(true, dir);
            OutputMessage = ok ? "SteamVR driver registered - restart SteamVR to load it." : "Driver registration failed: " + o;
        }
        Main.Settings.DiscordEnabled = DiscordEnabled;
        Main.Settings.Save(KineForge.Common.AppPaths.SettingsFile);
        if (DiscordEnabled) Main.Discord.Start();
    }

    [RelayCommand] private Task Simulate() => Main.SetModeAsync("simulation");
    [RelayCommand] private Task Live() => Main.SetModeAsync("live");

    private void Finish() => Main.CompleteOnboarding();
}
