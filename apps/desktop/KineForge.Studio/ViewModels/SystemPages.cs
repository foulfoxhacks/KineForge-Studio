// SPDX-License-Identifier: Apache-2.0
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KineForge.Common;
using KineForge.Common.Plugins;
using KineForge.Common.Storage;
using KineForge.Studio.Services;

namespace KineForge.Studio.ViewModels;

public partial class MainViewModel
{
    /// <summary>Set by MainWindow; used for file pickers.</summary>
    public TopLevel? Top { get; set; }

    public async Task<string?> PickOpenAsync(string title, string pattern)
    {
        if (Top == null) return null;
        var files = await Top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType(pattern) { Patterns = new[] { pattern } } },
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> PickSaveAsync(string title, string suggested, string pattern)
    {
        if (Top == null) return null;
        var f = await Top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = suggested,
            FileTypeChoices = new[] { new FilePickerFileType(pattern) { Patterns = new[] { pattern } } },
        });
        return f?.TryGetLocalPath();
    }

    public static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false }); } catch { }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}

// ======================================================================== Profiles
public sealed partial class ProfilesViewModel : PageViewModel
{
    public ProfilesViewModel(MainViewModel m) : base(m, "Profiles", Icons.Profiles, "Saved configurations for different setups")
    {
        Refresh();
        m.ProfileChanged += () => Active = m.ProfileName;
        _active = m.ProfileName;
    }
    public ObservableCollection<ProfileRow> Items { get; } = new();
    [ObservableProperty] private ProfileRow? _selected;
    [ObservableProperty] private string _active;
    [ObservableProperty] private string _newName = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _details = "";

    partial void OnSelectedChanged(ProfileRow? value)
    {
        if (value == null) { Details = ""; return; }
        try
        {
            var j = ProfileDocument.Load(value.Json);
            var problems = ProfileDocument.Validate(j);
            Details = $"{(value.Builtin ? "Built-in" : "Custom")} · updated {value.Updated.ToLocalTime():g}\n" +
                      $"height {Json.D(j, "body.height"):0.00} m ({Json.S(j, "body.heightSource")}) · smoothing {Json.D(j, "estimation.smoothing"):0.00} · pose {Json.S(j, "pose.mode")}\n" +
                      $"VRChat OSC {(Json.B(j, "outputs.vrchatOsc.enabled") ? "on" : "off")} · SteamVR {(Json.B(j, "outputs.steamvr.enabled") ? "on" : "off")} · camera {(Json.B(j, "inputs.camera.enabled") ? "on" : "off")} · network {(Json.B(j, "inputs.network.enabled") ? "on" : "off")}" +
                      (problems.Count > 0 ? "\nProblems: " + string.Join("; ", problems) : "");
            NewName = value.Name;
        }
        catch (Exception e) { Details = "Invalid profile: " + e.Message; }
    }

    [RelayCommand]
    private void Refresh()
    {
        string? sel = Selected?.Name;
        Items.Clear();
        foreach (var p in Main.Db.Profiles()) Items.Add(p);
        Selected = Items.FirstOrDefault(p => p.Name == sel) ?? Items.FirstOrDefault(p => p.Name == Main.ProfileName);
    }

    [RelayCommand]
    private async Task Activate()
    {
        if (Selected == null) return;
        await Main.ActivateProfileAsync(Selected.Name);
        Active = Main.ProfileName;
    }

    private bool ValidName(string n, out string error)
    {
        n = n.Trim();
        error = n.Length is 0 or > 48 ? "Name must be 1-48 characters." : Items.Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) ? "A profile with that name exists." : "";
        return error.Length == 0;
    }

    [RelayCommand]
    private void Duplicate()
    {
        if (Selected == null) return;
        string name = NewName.Trim() == Selected.Name ? Selected.Name + " copy" : NewName.Trim();
        if (!ValidName(name, out var err)) { Message = err; return; }
        var j = ProfileDocument.Load(Selected.Json);
        j["name"] = name;
        Main.Db.UpsertProfile(name, j.ToJsonString());
        Message = $"Created '{name}'.";
        Refresh();
        Selected = Items.FirstOrDefault(p => p.Name == name);
    }

    [RelayCommand]
    private void Rename()
    {
        if (Selected == null) return;
        if (Selected.Builtin) { Message = "Built-in profiles cannot be renamed. Duplicate it instead."; return; }
        string from = Selected.Name, to = NewName.Trim();
        if (!ValidName(to, out var err)) { Message = err; return; }
        var j = ProfileDocument.Load(Selected.Json);
        j["name"] = to;
        Main.Db.UpsertProfile(from, j.ToJsonString());
        Main.Db.RenameProfile(from, to);
        if (Main.ProfileName == from) Main.LoadActiveProfile(to);
        Message = $"Renamed to '{to}'.";
        Refresh();
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected == null) return;
        if (Selected.Builtin) { Message = "Built-in profiles cannot be deleted."; return; }
        if (Selected.Name == Main.ProfileName) { Message = "Activate another profile before deleting this one."; return; }
        Main.Db.DeleteProfile(Selected.Name);
        Message = $"Deleted '{Selected.Name}'.";
        Refresh();
    }

    [RelayCommand]
    private async Task Import()
    {
        var path = await Main.PickOpenAsync("Import profile", "*.json");
        if (path == null) return;
        try
        {
            var j = ProfileDocument.Load(await File.ReadAllTextAsync(path));
            var problems = ProfileDocument.Validate(j);
            if (problems.Count > 0) { Message = "Not imported: " + string.Join("; ", problems); return; }
            string name = ProfileDocument.Name(j);
            while (Items.Any(p => p.Name == name)) name += " (imported)";
            j["name"] = name;
            Main.Db.UpsertProfile(name, j.ToJsonString());
            Message = $"Imported '{name}'.";
            Refresh();
        }
        catch (Exception e) { Message = "Not imported: " + e.Message; }
    }

    /// <summary>Applies a KineForge Avatar Profile (Unity Creator Suite) to the selected tracking profile.</summary>
    [RelayCommand]
    private async Task ImportAvatar()
    {
        if (Selected == null) return;
        var path = await Main.PickOpenAsync("Import avatar profile", "*.json");
        if (path == null) return;
        try
        {
            var avatar = AvatarProfile.Load(await File.ReadAllTextAsync(path));
            string name = Selected.Name;
            var j = ProfileDocument.Load(Selected.Json);
            var changes = AvatarProfile.Apply(avatar, j);
            if (Selected.Builtin)   // built-in profiles stay as shipped: work on a copy
            {
                name = $"{name} ({avatar["name"]})";
                while (Items.Any(p => p.Name == name)) name += "+";
                j["name"] = name;
            }
            Main.Db.UpsertProfile(name, j.ToJsonString());
            if (name == Main.ProfileName) await Main.ActivateProfileAsync(name);
            Message = $"Avatar '{avatar["name"]}' applied to '{name}'. " + (changes.Count == 0 ? "Nothing had to change." : string.Join(" · ", changes))
                    + string.Concat(AvatarProfile.Warnings(avatar).Select(w => "\nNote: " + w));
            Refresh();
            Selected = Items.FirstOrDefault(p => p.Name == name);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { Message = "Avatar profile not imported: " + e.Message; }
    }

    [RelayCommand]
    private async Task Export()
    {
        if (Selected == null) return;
        var path = await Main.PickSaveAsync("Export profile", Selected.Name + ".json", "*.json");
        if (path == null) return;
        var j = ProfileDocument.Load(Selected.Json);
        await File.WriteAllTextAsync(path, j.ToJsonString(ProfileDocument.Pretty));
        Message = "Exported to " + path;
    }
}

// ======================================================================== Diagnostics
public sealed partial class DiagnosticsViewModel : PageViewModel
{
    public DiagnosticsViewModel(MainViewModel m) : base(m, "Diagnostics", Icons.Diagnostics, "Performance, tracking events, logs and support reports") { }

    [ObservableProperty] private string _performance = "Engine not running.";
    [ObservableProperty] private string _outputs = "";
    [ObservableProperty] private string _message = "";
    public ObservableCollection<string> Joints { get; } = new();
    public ObservableCollection<string> Events { get; } = new();
    public ObservableCollection<string> Errors { get; } = new();
    private int _tick;

    public override void OnStatus(JsonObject s)
    {
        if (Main.SelectedPage != this) return;
        double? gpu = Main.Gpu.Sample();
        Performance = $"Engine {St.S(s, "version")} · mode {St.S(s, "mode")} · up {TimeSpan.FromSeconds(St.D(s, "uptimeSeconds")):hh\\:mm\\:ss}\n" +
                      $"Loop {St.D(s, "stats.loopHz"):0.0} Hz (target {St.D(s, "stats.targetHz"):0}) · max jitter {St.D(s, "stats.jitterMsMax"):0.00} ms · missed deadlines {St.D(s, "stats.missedDeadlines")}\n" +
                      $"Estimation {St.D(s, "stats.estimateMsAvg"):0.000} ms avg / {St.D(s, "stats.estimateMsMax"):0.000} ms max · frames {St.D(s, "stats.frames")}\n" +
                      $"Engine CPU {St.D(s, "stats.cpuPercent"):0.0}% · memory {St.D(s, "stats.memoryMb"):0} MB · GPU {(gpu is { } g ? $"{g:0}% (system)" : "n/a")} · lost joints {St.D(s, "stats.lostJoints")}";
        Outputs = $"VRChat OSC: {St.D(s, "outputs.vrchatOsc.packets")} packets, {St.D(s, "outputs.vrchatOsc.errors")} errors · generic OSC {St.D(s, "outputs.genericOsc.packets")} · " +
                  $"network in {St.D(s, "network.packets")} ({St.D(s, "network.rejected")} rejected) · SteamVR driver heartbeat {St.D(s, "outputs.steamvr.driverHeartbeat")}";
        Joints.Clear();
        foreach (var j in s["joints"]?.AsArray() ?? new JsonArray())
            Joints.Add($"{j?["name"],-14} {j?["source"],-10} {(j?["confidence"]?.GetValue<double>() ?? 0) * 100,4:0}%  {(j?["valid"]?.GetValue<bool>() == true ? "" : "invalid")}");
        Errors.Clear();
        foreach (var e in s["errors"]?.AsArray() ?? new JsonArray()) Errors.Add(e?.ToString() ?? "");
        if (++_tick % 4 == 0) _ = RefreshEvents();
    }

    public override void OnShown() => _ = RefreshEvents();

    [RelayCommand]
    private async Task RefreshEvents()
    {
        var r = await Main.CallAsync("trackingEvents");
        Events.Clear();
        foreach (var e in (r?["events"]?.AsArray() ?? new JsonArray()).Reverse().Take(100))
            Events.Add($"{e?["t"]?.GetValue<double>(),8:0.00}s  {e?["joint"],-12} {e?["event"]}");
    }

    [RelayCommand]
    private async Task Export()
    {
        var path = await Main.PickSaveAsync("Save diagnostics report", $"kineforge-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip", "*.zip");
        if (path == null) return;
        try
        {
            var extra = new JsonObject { ["profile"] = Main.ProfileName, ["cameraHost"] = Main.Camera.Status, ["discordEnabled"] = Main.Settings.DiscordEnabled };
            await DiagnosticsReport.ExportAsync(Main.Engine.Client, path, extra);
            Message = "Saved " + path + ". It contains status, settings and logs - no camera images or account data.";
        }
        catch (Exception e) { Message = "Export failed: " + e.Message; }
    }

    [RelayCommand]
    private async Task Snapshot()
    {
        var s = await Main.CallAsync("status");
        if (s == null) { Message = "Engine not running."; return; }
        Main.Db.AddDiagnostic("status", s);
        Message = "Status snapshot stored in the local database.";
    }

    [RelayCommand] private void OpenLogs() => MainViewModel.OpenFolder(AppPaths.Logs);
    [RelayCommand] private Task RestartEngine() => Restart();
    private async Task Restart() { await Main.StopEngineAsync(); await Main.StartEngineAsync(); }
}

// ======================================================================== Extensions
public sealed partial class PermissionItem : ObservableObject
{
    public PermissionItem(string id) { Id = id; Description = PluginManifest.KnownPermissions.GetValueOrDefault(id, "Unknown permission"); }
    public string Id { get; }
    public string Description { get; }
    [ObservableProperty] private bool _granted;
}

public sealed partial class PluginItem : ObservableObject
{
    public PluginItem(PluginManifest? m, string dir, string? error) { Manifest = m; Dir = dir; Error = error ?? ""; }
    public PluginManifest? Manifest { get; }
    public string Dir { get; }
    public string Error { get; }
    public string Title => Manifest == null ? Path.GetFileName(Dir) : $"{Manifest.Name} {Manifest.Version}";
    public string Subtitle => Manifest == null ? Error : $"{Manifest.Kind} · by {Manifest.Author} · {Manifest.Id}";
    public string Description => Manifest?.Description ?? "";
    public bool Valid => Manifest != null && Error.Length == 0;
    public ObservableCollection<PermissionItem> Permissions { get; } = new();
    public ObservableCollection<string> Log { get; } = new();
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _running;
    [ObservableProperty] private string _stats = "";
    internal PluginInstance? Instance;
}

public sealed partial class ExtensionsViewModel : PageViewModel
{
    public ExtensionsViewModel(MainViewModel m) : base(m, "Extensions", Icons.Extensions, "Plugins run in separate, restricted processes with the permissions you grant")
    {
        Refresh();
    }
    public ObservableCollection<PluginItem> Plugins { get; } = new();
    [ObservableProperty] private PluginItem? _selected;
    [ObservableProperty] private string _message = "";
    public string Folder => AppPaths.Plugins;

    private IEnumerable<string> Roots()
    {
        yield return AppPaths.Plugins;
        var bundled = Path.Combine(AppPaths.ProgramDir, "plugins");
        if (Directory.Exists(bundled)) yield return bundled;
    }

    [RelayCommand]
    private void Refresh()
    {
        foreach (var p in Plugins) if (p.Instance != null) return;   // keep running list stable
        Plugins.Clear();
        foreach (var root in Roots())
        foreach (var (manifest, dir, error) in PluginCatalog.Discover(root))
        {
            var problems = manifest?.Validate() ?? new List<string>();
            var item = new PluginItem(manifest, dir, error ?? (problems.Count > 0 ? string.Join("; ", problems) : null));
            if (manifest != null)
            {
                var grants = Main.Settings.PluginGrants.GetValueOrDefault(manifest.Id) ?? new();
                foreach (var perm in manifest.Permissions)
                {
                    var pi = new PermissionItem(perm) { Granted = grants.Contains(perm) };
                    pi.PropertyChanged += (_, _) => SaveGrants(item);
                    item.Permissions.Add(pi);
                }
                item.Enabled = Main.Settings.EnabledPlugins.Contains(manifest.Id);
            }
            item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PluginItem.Enabled)) SaveEnabled(item); };
            Plugins.Add(item);
        }
        Selected ??= Plugins.FirstOrDefault();
        Message = Plugins.Count == 0 ? "No plugins installed. Put a plugin folder (with plugin.json) in the plugins folder." : "";
    }

    private void SaveGrants(PluginItem item)
    {
        if (item.Manifest == null) return;
        Main.Settings.PluginGrants[item.Manifest.Id] = item.Permissions.Where(p => p.Granted).Select(p => p.Id).ToList();
        Main.Settings.Save(AppPaths.SettingsFile);
    }

    private void SaveEnabled(PluginItem item)
    {
        if (item.Manifest == null) return;
        Main.Settings.EnabledPlugins.Remove(item.Manifest.Id);
        if (item.Enabled) Main.Settings.EnabledPlugins.Add(item.Manifest.Id);
        Main.Settings.Save(AppPaths.SettingsFile);
    }

    public void AutoStart()
    {
        foreach (var p in Plugins.Where(p => p.Enabled && p.Valid)) StartPlugin(p);
    }

    [RelayCommand]
    private void Start(PluginItem? p) { if (p != null) StartPlugin(p); }

    private void StartPlugin(PluginItem p)
    {
        if (!p.Valid || p.Running) return;
        var inst = new PluginInstance(p.Manifest!, p.Permissions.Where(x => x.Granted).Select(x => x.Id), Main.Engine.Client);
        if (inst.MissingGrants(out var missing))
        {
            Message = $"{p.Manifest!.Name} needs: {string.Join(", ", missing)}. It will run, but those requests will be denied.";
        }
        try { inst.Start(); p.Instance = inst; p.Running = true; }
        catch (Exception e) { Message = "Could not start: " + e.Message; inst.Dispose(); }
    }

    [RelayCommand]
    private void Stop(PluginItem? p)
    {
        if (p?.Instance == null) return;
        p.Instance.Dispose();
        p.Instance = null;
        p.Running = false;
    }

    public void StopAll() { foreach (var p in Plugins) Stop(p); }

    public override void OnStatus(JsonObject s)
    {
        foreach (var p in Plugins.Where(p => p.Instance != null))
        {
            var i = p.Instance!;
            p.Running = i.Running;
            p.Stats = $"{(i.Running ? "running" : "exited")} · {i.Requests} requests · {i.Denied} denied";
            lock (i.Log)
            {
                if (i.Log.Count != p.Log.Count) { p.Log.Clear(); foreach (var l in i.Log.TakeLast(200)) p.Log.Add(l); }
            }
        }
    }

    [RelayCommand] private void OpenFolder() => MainViewModel.OpenFolder(AppPaths.Plugins);
}

// ======================================================================== Settings
public sealed partial class SettingsViewModel : PageViewModel
{
    private bool _loading = true;
    public SettingsViewModel(MainViewModel m) : base(m, "Settings", Icons.Settings, "Application behaviour, data and backups")
    {
        var s = m.Settings;
        _startWithWindows = StartupRegistration.IsEnabled();
        _startMinimized = s.StartMinimized; _autoStartEngine = s.AutoStartEngine; _stopEngineOnExit = s.StopEngineOnExit;
        _loading = false;
    }
    [ObservableProperty] private bool _startWithWindows, _startMinimized, _autoStartEngine, _stopEngineOnExit;
    [ObservableProperty] private string _message = "";
    public string DataDir => AppPaths.DataDir;
    public string Mode => AppPaths.IsPortable ? "Portable (data next to the program)" : "Installed (data in %LOCALAPPDATA%)";

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName == nameof(Message)) return;
        var s = Main.Settings;
        s.StartMinimized = StartMinimized; s.AutoStartEngine = AutoStartEngine; s.StopEngineOnExit = StopEngineOnExit;
        if (e.PropertyName == nameof(StartWithWindows))
        {
            try { StartupRegistration.Set(StartWithWindows); s.StartWithWindows = StartWithWindows; }
            catch (Exception ex) { Message = ex.Message; }
        }
        s.Save(AppPaths.SettingsFile);
    }

    [RelayCommand] private void OpenData() => MainViewModel.OpenFolder(AppPaths.DataDir);

    [RelayCommand]
    private async Task Backup()
    {
        var path = await Main.PickSaveAsync("Back up settings and profiles", $"kineforge-backup-{DateTime.Now:yyyyMMdd}.zip", "*.zip");
        if (path == null) return;
        try { AppSettings.Backup(Main.Db, path); Message = "Backup written to " + path; }
        catch (Exception e) { Message = "Backup failed: " + e.Message; }
    }

    [RelayCommand]
    private async Task Restore()
    {
        var path = await Main.PickOpenAsync("Restore backup", "*.zip");
        if (path == null) return;
        try { AppSettings.Restore(path, AppPaths.DataDir); Message = "Backup staged. Restart KineForge to apply it."; }
        catch (Exception e) { Message = "Restore failed: " + e.Message; }
    }

    [RelayCommand] private void Onboarding() => Main.RestartOnboarding();
}

// ======================================================================== About
public sealed class AboutViewModel : PageViewModel
{
    public AboutViewModel(MainViewModel m) : base(m, "About", Icons.About, "Build your movement. Connect your world.") { }
    public string Version => "Version " + (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown");
    public string Runtime => $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} · {System.Runtime.InteropServices.RuntimeInformation.OSDescription}";
    public string[] Components { get; } =
    {
        "KineForge.exe - desktop app (C# / .NET 10, Avalonia)",
        "KineForge.Engine.exe - tracking engine (C++20)",
        "KineForge.Vision.exe - camera tracking (MediaPipe Pose Landmarker, Python, isolated process)",
        "KineForge.Presence.exe - Discord Rich Presence (optional)",
        "driver_kineforge.dll - SteamVR driver (OpenVR)",
    };
    public string[] Licenses { get; } =
    {
        "KineForge - Apache License 2.0",
        "OpenVR SDK - BSD 3-Clause (Valve Corporation)",
        "MediaPipe & Pose Landmarker model - Apache 2.0 (Google)",
        "OpenCV - Apache 2.0",
        "nlohmann/json - MIT",
        "Avalonia - MIT · CommunityToolkit.Mvvm - MIT",
        "Microsoft.Data.Sqlite / SQLite - MIT / public domain",
        "GoogleTest - BSD 3-Clause · xUnit - Apache 2.0",
    };
    public IRelayCommand OpenRepo { get; } = new RelayCommand(() => MainViewModel.OpenUrl("https://github.com/foulfoxhacks/KineForge-Studio"));
    public IRelayCommand OpenNotices { get; } = new RelayCommand(() =>
    {
        var f = Path.Combine(AppPaths.ProgramDir, "THIRD_PARTY_NOTICES.md");
        if (File.Exists(f)) MainViewModel.OpenUrl(f); else MainViewModel.OpenUrl("https://github.com/foulfoxhacks/KineForge-Studio/blob/main/THIRD_PARTY_NOTICES.md");
    });
}
