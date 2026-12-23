// SPDX-License-Identifier: Apache-2.0
using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KineForge.Common;
using KineForge.Common.Ipc;
using KineForge.Common.Model;
using KineForge.Common.Storage;
using KineForge.Studio.Services;

namespace KineForge.Studio.ViewModels;

public abstract partial class PageViewModel : ObservableObject
{
    protected PageViewModel(MainViewModel main, string title, string icon, string subtitle)
    {
        Main = main; Title = title; Icon = icon; Subtitle = subtitle;
    }
    public MainViewModel Main { get; }
    public string Title { get; }
    public string Subtitle { get; }
    /// <summary>SVG path data (24x24 box) for the navigation icon.</summary>
    public string Icon { get; }
    /// <summary>Sidebar section label shown above this page; set on the first page of each section.</summary>
    public string? GroupHeader { get; set; }
    public virtual void OnStatus(JsonObject status) { }
    public virtual void OnPose(PoseSnapshot snap) { }
    public virtual void OnShown() { }
}

public partial class MainViewModel : ObservableObject
{
    public AppSettings Settings { get; }
    public Database Db { get; }
    public EngineService Engine { get; } = new();
    public CameraHostService Camera { get; } = new();
    public DiscordHostService Discord { get; } = new();
    public SpatialHostService Spatial { get; } = new();
    public GpuMonitor Gpu { get; } = new();
    public PoseReader Pose { get; } = new();
    public PoseSnapshot Snapshot { get; } = new();

    public ObservableCollection<PageViewModel> Pages { get; } = new();
    [ObservableProperty] private PageViewModel? _selectedPage;
    [ObservableProperty] private bool _showOnboarding;
    [ObservableProperty] private OnboardingViewModel? _onboarding;
    [ObservableProperty] private string _toast = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EngineOff))] private bool _engineOnline;
    [ObservableProperty] private string _engineSummary = "Engine not running";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EngineOff))] private bool _engineStarting;
    /// <summary>Neither running nor starting: the sidebar shows a grey dot and Start engine.</summary>
    public bool EngineOff => !EngineOnline && !EngineStarting;
    [ObservableProperty] private string _modeLabel = "OFFLINE";
    [ObservableProperty] private JsonObject? _status;

    /// <summary>The active profile document (schemas/profile.schema.json).</summary>
    public JsonObject Profile { get; private set; } = new();
    public string ProfileName => ProfileDocument.Name(Profile);
    public event Action? ProfileChanged;

    private readonly DispatcherTimer _statusTimer, _poseTimer;
    private bool _statusBusy;
    private readonly string[] _args;

    public MainViewModel(string[] args)
    {
        _args = args;
        Settings = AppSettings.Load(AppPaths.SettingsFile);
        Db = new Database(AppPaths.Database);
        SeedBuiltinProfiles();
        LoadActiveProfile(Settings.ActiveProfile);

        // Sidebar sections: what you do most first, advanced and app pages last.
        void Section(string header, params PageViewModel[] pages)
        {
            pages[0].GroupHeader = header;
            foreach (var p in pages) Pages.Add(p);
        }
        Section("TRACK", new DashboardViewModel(this), new LiveTrackingViewModel(this), new CalibrationViewModel(this), new ProfilesViewModel(this));
        Section("INPUTS", new DevicesViewModel(this), new EstimationViewModel(this), new CameraViewModel(this), new TrackersViewModel(this));
        Section("OUTPUTS", new VrchatViewModel(this), new SteamVrViewModel(this));
        Section("EXTRAS", new SpatialViewModel(this), new DiscordViewModel(this), new MotionStudioViewModel(this), new ExtensionsViewModel(this));
        Section("APP", new DiagnosticsViewModel(this), new SettingsViewModel(this), new AboutViewModel(this));
        SelectedPage = Pages[0];

        ShowOnboarding = !Settings.FirstRunCompleted || args.Contains("--onboarding");
        if (ShowOnboarding) Onboarding = new OnboardingViewModel(this);

        _statusTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, async (_, _) => await PollStatusAsync());
        _poseTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => PollPose());
    }

    public async Task InitializeAsync()
    {
        if (Program.Migration.Attempted) ShowToast(Program.Migration.Summary, 12);
        if (Settings.AutoStartEngine) await StartEngineAsync();
        if (Settings.DiscordEnabled) Discord.Start();
        if (Settings.Camera.AutoStart && Profile["inputs"]?["camera"]?["enabled"]?.GetValue<bool>() == true) Camera.Start(Settings.Camera);
        foreach (var page in Pages.OfType<ExtensionsViewModel>()) page.AutoStart();
        _statusTimer.Start();
        _poseTimer.Start();
    }

    partial void OnSelectedPageChanged(PageViewModel? value) => value?.OnShown();

    [RelayCommand]
    public async Task StartEngineAsync()
    {
        if (EngineStarting) return;
        EngineStarting = true;
        ModeLabel = "STARTING";
        EngineSummary = "Starting engine…";
        try
        {
            if (await Engine.EnsureRunningAsync())
            {
                await PushProfileAsync();
                ShowToast("Engine running");
            }
            else ShowToast(Engine.LastError);
        }
        finally { EngineStarting = false; }
    }

    [RelayCommand]
    public async Task StopEngineAsync()
    {
        await Engine.StopAsync();
        ShowToast("Engine stopped");
    }

    public async Task<JsonObject?> CallAsync(string cmd, params (string, JsonNode?)[] args) => await Engine.Client.CallAsync(cmd, args);

    [RelayCommand]
    public async Task SetModeAsync(string mode)
    {
        var r = await CallAsync("setMode", ("mode", mode));
        ShowToast(r?["ok"]?.GetValue<bool>() == true ? $"Mode: {mode}" : "Engine not running");
    }

    private async Task PollStatusAsync()
    {
        if (_statusBusy) return;
        _statusBusy = true;
        try
        {
            var s = await Engine.Client.CallAsync(new JsonObject { ["cmd"] = "status" }, 1500);
            EngineOnline = s != null;
            if (s != null)
            {
                Status = s;
                string mode = s["mode"]?.GetValue<string>() ?? "";
                ModeLabel = mode switch { "live" => "LIVE", "simulation" => "SIMULATION", "replay" => "REPLAY", _ => "STOPPED" };
                EngineSummary = $"{s["stats"]?["loopHz"]?.GetValue<double>():0} Hz · {s["pose"]?.GetValue<string>()}";
                foreach (var p in Pages) p.OnStatus(s);
                Onboarding?.OnStatus(s);
            }
            else
            {
                if (EngineStarting) { ModeLabel = "STARTING"; EngineSummary = "Starting engine…"; }
                else
                {
                    ModeLabel = "OFFLINE";
                    EngineSummary = Engine.LastError.Length > 0 ? Engine.LastError : "Engine not running";
                }
            }
        }
        finally { _statusBusy = false; }
    }

    private void PollPose()
    {
        if (!Pose.TryRead(Snapshot)) return;
        if (SelectedPage is LiveTrackingViewModel or DashboardViewModel or MotionStudioViewModel) SelectedPage.OnPose(Snapshot);
        Onboarding?.OnPose(Snapshot);
    }

    // ------------------------------------------------------------------ profiles
    private void SeedBuiltinProfiles()
    {
        var dir = AppPaths.FindResourceDir("profiles");
        if (dir == null) return;
        foreach (var f in Directory.GetFiles(dir, "*.json"))
        {
            try
            {
                var j = ProfileDocument.Load(File.ReadAllText(f));
                if (Db.Profile(ProfileDocument.Name(j)) == null) Db.UpsertProfile(ProfileDocument.Name(j), j.ToJsonString(), builtin: true);
            }
            catch { }
        }
    }

    public void LoadActiveProfile(string name)
    {
        var row = Db.Profile(name) ?? Db.Profile("Default") ?? Db.Profiles().FirstOrDefault();
        Profile = row != null ? ProfileDocument.Load(row.Json) : new JsonObject { ["schemaVersion"] = ProfileDocument.SchemaVersion, ["name"] = "Default" };
        Settings.ActiveProfile = ProfileName;
        Settings.Save(AppPaths.SettingsFile);
        OnPropertyChanged(nameof(ProfileName));
        ProfileChanged?.Invoke();
    }

    public async Task ActivateProfileAsync(string name)
    {
        LoadActiveProfile(name);
        await PushProfileAsync();
        ShowToast($"Profile '{ProfileName}' active");
    }

    /// <summary>Save the active profile (DB + engine). Returns engine warnings, if any.</summary>
    public async Task<string> SaveProfileAsync()
    {
        Db.UpsertProfile(ProfileName, Profile.ToJsonString());
        return await PushProfileAsync();
    }

    public async Task<string> PushProfileAsync()
    {
        var r = await CallAsync("setProfile", ("profile", Profile.DeepClone()));
        return r?["warnings"]?.GetValue<string>() ?? (r == null ? "engine offline - saved locally" : "");
    }

    /// <summary>Calibrations run inside the engine; pull the updated profile back and persist it.</summary>
    public async Task PullProfileFromEngineAsync()
    {
        var r = await CallAsync("getProfile");
        if (r?["profile"] is JsonObject p)
        {
            p["name"] = ProfileName;
            Profile = p;
            Db.UpsertProfile(ProfileName, Profile.ToJsonString());
            ProfileChanged?.Invoke();
        }
    }

    public void ShowToast(string message, int seconds = 4)
    {
        Toast = message;
        var stamp = message;
        DispatcherTimer.RunOnce(() => { if (Toast == stamp) Toast = ""; }, TimeSpan.FromSeconds(seconds));
    }

    public void CompleteOnboarding()
    {
        Settings.FirstRunCompleted = true;
        Settings.Save(AppPaths.SettingsFile);
        ShowOnboarding = false;
        Onboarding = null;
    }

    [RelayCommand]
    public void RestartOnboarding()
    {
        Onboarding = new OnboardingViewModel(this);
        ShowOnboarding = true;
    }

    public void Shutdown()
    {
        _statusTimer.Stop();
        _poseTimer.Stop();
        foreach (var p in Pages.OfType<ExtensionsViewModel>()) p.StopAll();
        Camera.Stop();
        // Spatial started from this window closes with it; one the user started separately keeps running.
        if (Spatial.StartedByUs) Spatial.StopAsync().Wait(5000);
        if (Settings.StopEngineOnExit && Engine.StartedByUs) Engine.StopAsync().Wait(3000);
        Settings.Save(AppPaths.SettingsFile);
        Pose.Dispose();
        Db.Dispose();
    }
}

/// <summary>Read/write helpers for nested profile JSON paths like "estimation.smoothing".</summary>
public static class Json
{
    public static JsonNode? Get(JsonObject root, string path)
    {
        JsonNode? n = root;
        foreach (var part in path.Split('.')) n = n is JsonObject o ? o[part] : null;
        return n;
    }

    public static void Set(JsonObject root, string path, JsonNode? value)
    {
        var parts = path.Split('.');
        JsonObject o = root;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (o[parts[i]] is not JsonObject child) { child = new JsonObject(); o[parts[i]] = child; }
            o = child;
        }
        o[parts[^1]] = value;
    }

    public static double D(JsonObject root, string path, double def = 0)
    {
        var n = Get(root, path);
        try { return n?.GetValue<double>() ?? def; } catch { return def; }
    }
    public static bool B(JsonObject root, string path, bool def = false)
    {
        var n = Get(root, path);
        try { return n?.GetValue<bool>() ?? def; } catch { return def; }
    }
    public static string S(JsonObject? root, string path, string def = "")
    {
        if (root == null) return def;
        var n = Get(root, path);
        try { return n?.GetValue<string>() ?? def; } catch { return n?.ToJsonString() ?? def; }
    }
}
