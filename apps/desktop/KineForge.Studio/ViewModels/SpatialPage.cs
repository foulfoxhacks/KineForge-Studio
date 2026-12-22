// SPDX-License-Identifier: Apache-2.0
// Studio page for KineForge Spatial (VR overlays). Everything here goes through the host's control pipe, so the
// desktop and the headset show the same state (TRK-08). Spatial is optional and off until the user starts it.
using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace KineForge.Studio.ViewModels;

public sealed partial class SpatialSurfaceItem : ObservableObject
{
    private readonly SpatialViewModel _owner;
    private bool _sync;
    public SpatialSurfaceItem(SpatialViewModel owner, string id) { _owner = owner; Id = id; }
    public string Id { get; }
    public static string[] Anchors { get; } = ["World", "Head", "LeftHand", "RightHand"];
    [ObservableProperty] private string _name = "", _source = "", _statusText = "", _stats = "";
    [ObservableProperty] private string _anchor = "World";
    [ObservableProperty] private bool _visible = true;

    internal void Apply(JsonObject s)
    {
        _sync = true;
        Name = St.S(s, "name"); Source = St.S(s, "source"); Anchor = St.S(s, "anchor") is { Length: > 0 } a && Anchors.Contains(a) ? a : Anchor;
        Visible = St.B(s, "visible");
        var status = St.S(s, "status");
        StatusText = status + (St.S(s, "statusText") is { Length: > 0 } t ? " · " + t : "") + (St.S(s, "overlayError") is { Length: > 0 } oe ? " · overlay error: " + oe : "");
        Stats = s["captureWidth"] is null ? "" :
            $"{St.D(s, "captureWidth"):0}×{St.D(s, "captureHeight"):0} · {St.D(s, "framesAccepted"):0} frames, {St.D(s, "framesDropped"):0} dropped · age p95 {St.D(s, "frameAgeP95Ms"):0.0} ms · {St.D(s, "textureBytes") / 1048576:0.0} MiB";
        _sync = false;
    }

    partial void OnVisibleChanged(bool value) { if (!_sync) _owner.Update(this, "visible", value); }
    partial void OnAnchorChanged(string value) { if (!_sync && value is not null) _owner.Update(this, "anchor", value); }
}

public sealed record SpatialSourceItem(long Token, string Kind, string Title, string Note);
public sealed record SpatialWorkspaceItem(string Id, string Name, int Surfaces);
public sealed record SpatialNotificationItem(string Title, string Detail);
public sealed record SpatialPairingItem(string Id, string Client, string Scopes);

public sealed partial class SpatialViewModel : PageViewModel
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private bool _busy, _syncApi;

    public SpatialViewModel(MainViewModel m) : base(m, "Spatial", Icons.Spatial, "Desktop windows, wrist dashboard and alerts inside SteamVR (optional)")
    {
        _timer.Tick += async (_, _) => { if (Main.SelectedPage == this) await RefreshAsync(); };
        _timer.Start();
    }

    [ObservableProperty] private bool _hostRunning;
    [ObservableProperty] private string _hostStatus = "Not running", _steamVr = "", _adapter = "", _workspaceName = "", _message = "";
    [ObservableProperty] private string _tracking = "", _system = "", _notificationSummary = "", _apiState = "";
    [ObservableProperty] private string _newWorkspaceName = "";
    [ObservableProperty] private bool _doNotDisturb, _apiEnabled;
    [ObservableProperty] private SpatialSourceItem? _selectedSource;
    public ObservableCollection<SpatialSurfaceItem> Surfaces { get; } = [];
    public ObservableCollection<SpatialSourceItem> Sources { get; } = [];
    public ObservableCollection<SpatialWorkspaceItem> Workspaces { get; } = [];
    public ObservableCollection<SpatialNotificationItem> Notifications { get; } = [];
    public ObservableCollection<SpatialPairingItem> Pairings { get; } = [];
    public ObservableCollection<SpatialPairingItem> Clients { get; } = [];

    public override void OnShown() => _ = RefreshAsync(sources: Sources.Count == 0);

    private Services.SpatialHostService Host => Main.Spatial;

    private async Task<JsonNode?> Call(string cmd, JsonObject? args = null, bool report = true)
    {
        var r = await Host.CallAsync(cmd, args);
        if (r is null) { if (report) Message = "KineForge Spatial is not running."; return null; }
        if (St.B(r, "ok")) return r["result"] ?? JsonValue.Create(true);
        if (report) Message = St.S(r, "error");
        return null;
    }

    public async Task RefreshAsync(bool sources = false, bool wait = false)
    {
        // A timer refresh may be in flight; after Start/Stop, wait for it so its stale result cannot win.
        for (int i = 0; wait && _busy && i < 100; i++) await Task.Delay(50);
        if (_busy) return;
        _busy = true;
        try
        {
            var st = await Call("status", report: false) as JsonObject;
            bool cameUp = st is not null && !HostRunning;
            HostRunning = st is not null;
            if (cameUp) sources = true;   // the host may answer only after Start's first refresh
            if (st is null)
            {
                HostStatus = Host.Running ? "Starting…" : "Not running";
                SteamVr = Adapter = WorkspaceName = Tracking = System = NotificationSummary = ApiState = "";
                Surfaces.Clear(); Workspaces.Clear(); Notifications.Clear(); Pairings.Clear(); Clients.Clear();
                return;
            }
            HostStatus = St.S(st, "status");
            SteamVr = St.S(st, "steamvr") switch { "Ready" => "Connected", "NotRunning" => "Not running", "Connecting" => "Connecting…", "Failed" => "Connection failed", var x => x };
            Adapter = St.S(st, "adapter");
            WorkspaceName = St.S(st, "workspace");
            if (St.S(st, "inputError") is { Length: > 0 } ie) Message = "Input: " + ie;
            SyncSurfaces(st["surfaces"] as JsonArray ?? []);

            if (await Call("tracking", report: false) is JsonObject t)
                Tracking = St.B(t, "engineRunning") ? $"{St.S(t, "state")} · {St.D(t, "hz"):0} Hz · confidence {St.D(t, "confidence") * 100:0}%" + (St.B(t, "cameraActive") ? " · camera on" : "") : St.S(t, "state");
            if (await Call("telemetry", report: false) is JsonObject tel)
            {
                string Gb(string k) => tel[k] is null ? "unknown" : $"{St.D(tel, k) / 1073741824:0.0} GB";
                var gpu = (tel["gpus"] as JsonArray)?.OfType<JsonObject>().Select(g => $"{St.S(g, "name")} {(g["utilization"] is null ? "unknown" : $"{St.D(g, "utilization"):0}%")}");
                System = $"CPU {(tel["cpuPercent"] is null ? "unknown" : $"{St.D(tel, "cpuPercent"):0}%")} · RAM {Gb("ramUsedBytes")} of {Gb("ramTotalBytes")}" + (gpu is null ? "" : " · " + string.Join(", ", gpu));
            }
            if (await Call("workspaces", report: false) is JsonArray ws)
                Replace(Workspaces, ws.OfType<JsonObject>().Select(w => new SpatialWorkspaceItem(St.S(w, "id"), St.S(w, "name"), (int)St.D(w, "surfaces"))));
            if (await Call("notifications", report: false) is JsonObject n)
            {
                _syncApi = true; DoNotDisturb = St.B(n, "doNotDisturb"); _syncApi = false;
                NotificationSummary = $"{St.D(n, "unread"):0} unread";
                Replace(Notifications, (n["items"] as JsonArray ?? []).OfType<JsonObject>().Select(i =>
                    new SpatialNotificationItem(St.S(i, "title"), $"{St.S(i, "source")} · {DateTimeOffset.Parse(St.S(i, "received")).ToLocalTime():HH:mm}" + (St.S(i, "body") is { Length: > 0 } b ? " · " + b : ""))));
            }
            if (await Call("api.status", report: false) is JsonObject api)
            {
                _syncApi = true; ApiEnabled = St.B(api, "enabled"); _syncApi = false;
                ApiState = St.S(api, "state") == "Available" ? $"Listening on 127.0.0.1:{St.D(api, "port"):0}" : St.S(api, "state") + (St.S(api, "reason") is { Length: > 0 } r ? ": " + r : "");
                Replace(Pairings, (api["pairings"] as JsonArray ?? []).OfType<JsonObject>().Select(p => new SpatialPairingItem(St.S(p, "id"), St.S(p, "client"), Scopes(p))));
                Replace(Clients, (api["clients"] as JsonArray ?? []).OfType<JsonObject>().Select(p => new SpatialPairingItem(St.S(p, "id"), St.S(p, "name"), Scopes(p))));
            }
            await RefreshExtrasAsync();
            if (sources) await RefreshSources();
        }
        finally { _busy = false; }
    }

    private static string Scopes(JsonObject o) => string.Join(", ", (o["scopes"] as JsonArray ?? []).Select(x => x?.GetValue<string>()));

    private static void Replace<T>(ObservableCollection<T> c, IEnumerable<T> items)
    {
        var list = items.ToList();
        if (list.SequenceEqual(c)) return;
        c.Clear();
        foreach (var i in list) c.Add(i);
    }

    private void SyncSurfaces(JsonArray arr)
    {
        var objs = arr.OfType<JsonObject>().ToList();
        var ids = objs.Select(o => St.S(o, "id")).ToList();
        if (!ids.SequenceEqual(Surfaces.Select(s => s.Id)))
        {
            Surfaces.Clear();
            foreach (var id in ids) Surfaces.Add(new SpatialSurfaceItem(this, id));
        }
        for (int i = 0; i < objs.Count; i++) Surfaces[i].Apply(objs[i]);
    }

    internal async void Update(SpatialSurfaceItem item, string key, JsonNode? value)
    {
        await Call("surface.update", new JsonObject { ["id"] = item.Id, [key] = value });
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task Start()
    {
        Message = Host.Start() ? "" : Host.LastError;
        await Task.Delay(1200);
        await RefreshAsync(sources: true, wait: true);
    }

    [RelayCommand]
    private async Task Stop()
    {
        await Host.StopAsync();
        await RefreshAsync(wait: true);
    }

    [RelayCommand]
    private async Task RefreshSources()
    {
        if (await Call("sources") is not JsonArray arr) return;
        Replace(Sources, arr.OfType<JsonObject>().Select(s => new SpatialSourceItem((long)St.D(s, "token"), St.S(s, "kind"), St.S(s, "title"),
            St.S(s, "process") + (St.B(s, "elevated") ? " · runs as administrator: view only" : "") + (St.B(s, "minimized") ? " · minimized" : ""))));
    }

    [RelayCommand]
    private async Task AddSelected()
    {
        if (SelectedSource is not { } s) { Message = "Choose a window or display first."; return; }
        if (await Call("surface.add", new JsonObject { ["token"] = s.Token }) is not null) Message = $"Added '{s.Title}'. It appears in front of you in the headset.";
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task AddPanel(string panel)
    {
        if (await Call("surface.addPanel", new JsonObject { ["panel"] = panel }) is not null)
            Message = panel switch
            {
                "wrist" => "Wrist panel added to your left controller.",
                "keyboard" => "Keyboard added below your view. Text goes nowhere until you press its Send button.",
                _ => $"Added the {panel} panel.",
            };
        await RefreshAsync();
    }

    [RelayCommand] private async Task Remove(SpatialSurfaceItem item) { await Call("surface.remove", new JsonObject { ["id"] = item.Id }); await RefreshAsync(); }
    [RelayCommand] private async Task Recenter() { await Call("recenter"); await RefreshAsync(); }
    [RelayCommand] private async Task HideAll() { await Call("hideAll"); await RefreshAsync(); }

    [RelayCommand]
    private async Task SaveWorkspace()
    {
        var name = NewWorkspaceName.Trim();
        if (name.Length == 0) { Message = "Type a name for the workspace."; return; }
        if (await Call("workspace.saveAs", new JsonObject { ["name"] = name }) is not null) { Message = $"Saved workspace '{name}'."; NewWorkspaceName = ""; }
        await RefreshAsync();
    }

    [RelayCommand] private async Task LoadWorkspace(SpatialWorkspaceItem w) { await Call("workspace.load", new JsonObject { ["id"] = w.Id }); await RefreshAsync(); }
    [RelayCommand] private async Task DeleteWorkspace(SpatialWorkspaceItem w) { await Call("workspace.delete", new JsonObject { ["id"] = w.Id }); await RefreshAsync(); }

    [RelayCommand] private async Task TestNotification() { await Call("notifications.test"); await RefreshAsync(); }
    [RelayCommand] private async Task ClearNotifications() { await Call("notifications.clear"); await RefreshAsync(); }

    partial void OnDoNotDisturbChanged(bool value) { if (!_syncApi) _ = Call("notifications.dnd", new JsonObject { ["on"] = value }); }

    partial void OnApiEnabledChanged(bool value)
    {
        if (_syncApi) return;
        _ = SetApiAsync(value);
    }

    private async Task SetApiAsync(bool on)
    {
        // Runs on the UI thread: Call and RefreshAsync update bound properties.
        var r = await Call("api.enable", new JsonObject { ["on"] = on });
        if (r is JsonObject o && St.S(o, "reason") is { Length: > 0 } why) Message = why;
        await RefreshAsync();
    }

    [RelayCommand] private async Task Approve(SpatialPairingItem p) { await Call("api.approve", new JsonObject { ["id"] = p.Id }); await RefreshAsync(); }
    [RelayCommand] private async Task Deny(SpatialPairingItem p) { await Call("api.deny", new JsonObject { ["id"] = p.Id }); await RefreshAsync(); }
    [RelayCommand] private async Task Revoke(SpatialPairingItem p) { await Call("api.revoke", new JsonObject { ["id"] = p.Id }); await RefreshAsync(); }
}
