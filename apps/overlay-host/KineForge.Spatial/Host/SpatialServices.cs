// SPDX-License-Identifier: Apache-2.0
// HUD-01..05, PERF-01..04, NOTIF-01..05, TRK-02/06/07: the modules the Spatial host runs, and the panels and
// toasts that show them in the headset. Everything shown here is measured; unknown values say "unknown".
using System.Numerics;
using KineForge.Common;
using KineForge.Common.Ipc;
using KineForge.Common.Model;
using KineForge.Notifications;
using KineForge.Notifications.Api;
using KineForge.Spatial.Contracts;
using KineForge.Spatial.Core;
using KineForge.Spatial.Gfx;
using KineForge.Spatial.Vr;
using KineForge.Telemetry;
using SkiaSharp;

namespace KineForge.Spatial.Host;

internal sealed partial class SpatialServices : IAsyncDisposable
{
    public const string SourceBattery = "kineforge.battery";
    public const string SourceTracking = "kineforge.tracking";
    public const string SourceStudio = "kineforge.studio";

    private readonly SpatialHost _host;
    private readonly PoseReader _pose = new();
    private readonly PoseSnapshot _snap = new();
    private readonly Dictionary<Guid, (PanelCanvas Canvas, double Next)> _panels = [];
    private readonly Dictionary<string, double> _batteryAlerted = [];
    private readonly Queue<Notification> _toasts = new();
    private OverlaySurface? _toastOverlay;
    private PanelCanvas? _toastCanvas;
    private double _toastUntil = -1, _nextAlertCheck, _sessionStart = -1;
    private bool _trackingWasLive;
    private double _nextPublish;

    public NotificationHub Hub { get; } = new();
    public SystemTelemetry Telemetry { get; } = new();
    public LocalApiServer? Api { get; private set; }
    private NotificationApi? _notificationApi;

    public SpatialServices(SpatialHost host)
    {
        _host = host;
        // Raised on the hub's thread: hand it to the host thread, which owns the overlays.
        Hub.Show += n => _ = host.Invoke(() =>
        {
            _toasts.Enqueue(n);
            while (_toasts.Count > 5) _toasts.Dequeue();   // bounded: only the newest toasts are worth showing (history keeps the rest)
            return true;
        });
    }

    public async Task StartAsync(bool apiEnabled, int apiPort, CancellationToken ct)
    {
        await Hub.StartAsync(ct).ConfigureAwait(false);
        await Telemetry.StartAsync(ct).ConfigureAwait(false);
        if (apiEnabled) await SetApiAsync(true, apiPort, ct).ConfigureAwait(false);
        Media.SessionsChanged += () => _ = _host.Invoke(() => { Invalidate("media"); return true; });
        Mixer.Changed += () => _ = _host.Invoke(() => { Invalidate("media"); return true; });
        Obs.Changed += () => _ = _host.Invoke(() => { Invalidate("media"); return true; });
        await StartExtrasAsync(_host.Settings.VrchatEnabled, ct).ConfigureAwait(false);
    }

    /// <summary>SDK-05: the local WebSocket API only listens after the user turns it on.</summary>
    public async Task<Capability> SetApiAsync(bool enabled, int port, CancellationToken ct)
    {
        if (Api is not null)
        {
            _notificationApi?.Dispose(); _notificationApi = null;
            await Api.DisposeAsync().ConfigureAwait(false);
            Api = null;
        }
        if (!enabled) return Capability.Disabled("The local API is turned off.");
        var api = new LocalApiServer(new LocalApiOptions
        {
            Enabled = true, Port = port, DataDirectory = Path.Combine(AppPaths.DataDir, "spatial"),
            Log = m => Log.Info("Local API: " + m),
        });
        _notificationApi = NotificationApi.Register(api, Hub);
        await api.StartAsync(ct).ConfigureAwait(false);
        Api = api;
        return api.Capability;
    }

    // ------------------------------------------------------------------ host thread

    public void OnConnected(double now) { _sessionStart = now; }

    public void OnDisconnected()
    {
        foreach (var p in _panels.Values) p.Canvas.Dispose();
        _panels.Clear();
        _toastOverlay?.Dispose(); _toastOverlay = null;
        _toastCanvas?.Dispose(); _toastCanvas = null;
        _toastUntil = -1;
        _sessionStart = -1;
    }

    public void Tick(double now, VrRuntime vr, GraphicsDevice gfx)
    {
        Hub.DashboardOpen = vr.DashboardVisible;
        if (now >= _nextAlertCheck) { _nextAlertCheck = now + 10; Alerts(now, vr); }
        Toasts(now, gfx);
        SetKeyboardVisible(_host.Surfaces.Values.Any(s => s.Model.Visible && s.Model.Source.PanelId == "keyboard"));
        if (now >= _nextPublish) { _nextPublish = now + 0.5; PublishParameters(vr); }
    }

    /// <summary>Panel surfaces ("wrist", "performance", "devices"). Returns a canvas only when it was redrawn.</summary>
    public PanelCanvas? Render(SurfaceRuntime rt, GraphicsDevice gfx)
    {
        double now = _host.Now;
        foreach (var dead in _panels.Keys.Where(k => !_host.Surfaces.ContainsKey(k)).ToList())
        { _panels[dead].Canvas.Dispose(); _panels.Remove(dead); _hits.Remove(dead); _hover.Remove(dead); }
        var id = rt.Model.Source.PanelId ?? "";
        if (!_panels.TryGetValue(rt.Model.Id, out var p))
        {
            var (w, h) = id switch { "wrist" => (640, 440), "performance" => (800, 560), "media" => (800, 480), "keyboard" => (1000, 720), _ => (800, 480) };
            p = (new PanelCanvas(gfx, w, h), 0);
        }
        if (now < p.Next) { _panels[rt.Model.Id] = p; return null; }
        if (!rt.Model.Visible) { _panels[rt.Model.Id] = (p.Canvas, now + 1); return null; }
        var c = p.Canvas.Canvas;
        c.Clear(Theme.Background);
        double rate = id switch
        {
            "wrist" => DrawWrist(c, p.Canvas, now),
            "performance" => DrawPerformance(c, p.Canvas),
            "devices" => DrawDevices(c, p.Canvas),
            "media" => DrawMedia(c, p.Canvas, rt.Model.Id),
            "keyboard" => DrawKeyboard(c, p.Canvas, rt.Model.Id),
            _ => DrawUnknown(c, id),
        };
        p.Canvas.Upload();
        _panels[rt.Model.Id] = (p.Canvas, now + 1.0 / rate);
        return p.Canvas;
    }

    // ------------------------------------------------------------------ tracking state (TRK-02, TRK-06)

    public sealed record TrackingView(bool EngineRunning, string State, double Hz, double LatencyMs, double Confidence, bool CameraActive, double AgeMs);

    public TrackingView Tracking()
    {
        if (!_pose.TryRead(_snap)) return new(false, "Tracking engine not running", 0, 0, 0, false, double.NaN);
        double age = PoseReader.AgeMs(_snap.HeartbeatNs);
        bool live = age < 2000 && _snap.State != EngineState.Stopped;
        string state = !live ? "Tracking engine not responding" : _snap.State switch
        {
            EngineState.Running => "Tracking",
            EngineState.Simulation => "Simulation (not real tracking)",
            EngineState.Replay => "Replaying a recording",
            EngineState.NoInput => "Running, no input source",
            _ => "Stopped",
        };
        return new(live, state, _snap.EngineHz, _snap.PipelineLatencyMs, _snap.PoseConfidence, (_snap.Flags & PoseFlags.CameraActive) != 0, age);
    }

    // ------------------------------------------------------------------ panels

    private double DrawWrist(SKCanvas c, PanelCanvas pc, double now)
    {
        float w = pc.Width;
        using (var bar = Theme.Fill(Theme.Accent)) c.DrawRect(0, 0, w, 6, bar);
        var t = DateTime.Now;
        Theme.DrawText(c, t.ToString("HH:mm"), 28, 78, 60, Theme.Text, bold: true);
        Theme.DrawText(c, t.ToString("ddd d MMM"), 210, 58, 24, Theme.Muted);
        Theme.DrawText(c, _sessionStart >= 0 ? "In VR " + Duration(now - _sessionStart) : "SteamVR not connected", 210, 88, 22, Theme.Muted);

        float y = 136;
        var tr = Tracking();
        Row(c, ref y, "Tracking", tr.EngineRunning ? $"{tr.State} · {tr.Hz:0} Hz · {tr.Confidence * 100:0}%" : tr.State,
            tr.EngineRunning && tr.State == "Tracking" ? Theme.Accent : Theme.Muted, w);
        foreach (var d in _host.Vr.State == VrState.Ready ? _host.Vr.Devices() : [])
        {
            if (d.Role is not (TrackedRole.Hmd or TrackedRole.LeftHand or TrackedRole.RightHand)) continue;
            Row(c, ref y, RoleName(d.Role), Battery(d), BatteryColor(d), w);
        }
        var s = Telemetry.Latest;
        Row(c, ref y, "PC", s is null ? "unknown" : $"CPU {Pct(s.CpuPercent)} · RAM {Ram(s)}" + (s.Gpus.Count > 0 ? $" · GPU {Pct(s.Gpus[0].UtilizationPercent)}" : ""), Theme.Text, w);
        int unread = Hub.UnreadCount;
        var last = Hub.History.LastOrDefault();
        Row(c, ref y, "Alerts", unread == 0 ? (Hub.DoNotDisturb ? "Do not disturb" : "None") : $"{unread} unread · {last?.Request.Title}", unread > 0 ? Theme.Warn : Theme.Muted, w);
        // HUD-05: privacy indicators are always drawn, never hidden by a theme.
        if (tr.CameraActive)
        {
            using var dot = Theme.Fill(Theme.Error);
            c.DrawCircle(w - 40, 40, 10, dot);
            Theme.DrawText(c, "Camera", w - 128, 48, 20, Theme.Error);
        }
        return 1;
    }

    private double DrawPerformance(SKCanvas c, PanelCanvas pc)
    {
        float w = pc.Width;
        using (var bar = Theme.Fill(Theme.Accent)) c.DrawRect(0, 0, w, 6, bar);
        Theme.DrawText(c, "Performance", 28, 56, 34, Theme.Text, bold: true);
        float y = 104;
        var s = Telemetry.Latest;
        if (s is null) Row(c, ref y, "System", "waiting for the first sample", Theme.Muted, w);
        else
        {
            Row(c, ref y, "CPU", Pct(s.CpuPercent), Theme.Text, w);
            Row(c, ref y, "Memory", Ram(s), Theme.Text, w);
            foreach (var g in s.Gpus.Take(2))
                Row(c, ref y, "GPU", $"{Pct(g.UtilizationPercent)} · VRAM {Bytes(g.VramUsedBytes)} of {Bytes(g.VramBudgetBytes)}", Theme.Text, w);
        }
        var t = _host.Vr.State == VrState.Ready ? _host.Vr.Timing() : null;
        if (t is null) Row(c, ref y, "SteamVR", "not connected", Theme.Muted, w);
        else
        {
            Row(c, ref y, "Refresh", t.RefreshHz > 0 ? $"{t.RefreshHz:0} Hz (budget {1000 / t.RefreshHz:0.0} ms)" : "unknown", Theme.Text, w);
            Row(c, ref y, "App GPU", Ms(t.AppGpuMs), Theme.Text, w);
            Row(c, ref y, "Compositor", $"CPU {Ms(t.CompositorCpuMs)} · GPU {Ms(t.CompositorGpuMs)}", Theme.Text, w);
            Row(c, ref y, "Frames", $"{t.DroppedFrames} dropped · {t.ReprojectedFrames} reprojected of {t.FramePresents}", t.DroppedFrames > 0 ? Theme.Warn : Theme.Text, w);
        }
        var tr = Tracking();
        Row(c, ref y, "Tracking", tr.EngineRunning ? $"{tr.Hz:0} Hz · latency {tr.LatencyMs:0.0} ms" : tr.State, Theme.Text, w);
        return 2;
    }

    private double DrawDevices(SKCanvas c, PanelCanvas pc)
    {
        float w = pc.Width;
        using (var bar = Theme.Fill(Theme.Accent)) c.DrawRect(0, 0, w, 6, bar);
        Theme.DrawText(c, "Devices", 28, 56, 34, Theme.Text, bold: true);
        float y = 104;
        if (_host.Vr.State != VrState.Ready) { Row(c, ref y, "SteamVR", "not connected", Theme.Muted, w); return 1; }
        foreach (var d in _host.Vr.Devices().Where(d => d.Role != TrackedRole.BaseStation).Take(9))
            Row(c, ref y, $"{RoleName(d.Role)}", $"{Shorten(d.Model, 24)} · {(d.PoseValid ? "tracked" : "not tracked")} · {Battery(d)}", BatteryColor(d), w);
        return 1;
    }

    private static double DrawUnknown(SKCanvas c, string id)
    {
        Theme.DrawText(c, $"Unknown panel '{id}'", 28, 60, 28, Theme.Error);
        return 0.2;
    }

    private static void Row(SKCanvas c, ref float y, string label, string value, SKColor color, float width)
    {
        Theme.DrawText(c, label, 28, y, 22, Theme.Muted);
        Theme.DrawText(c, value, 170, y, 24, color, maxWidth: width - 198);
        y += 44;
    }

    // ------------------------------------------------------------------ alerts (HUD-03, TRK-07, NOTIF-05)

    private void Alerts(double now, VrRuntime vr)
    {
        if (vr.State == VrState.Ready)
            foreach (var d in vr.Devices())
            {
                if (d.Battery.Value is not { } b || d.Charging == true || b > 0.15f) continue;
                string key = d.Serial ?? d.Index.ToString();
                if (_batteryAlerted.TryGetValue(key, out var at) && now - at < 900) continue;   // per-device cooldown
                _batteryAlerted[key] = now;
                Hub.Enqueue(SourceBattery, "KineForge", new NotificationRequest($"{RoleName(d.Role)} battery low", $"{b * 100:0}% left", Urgency.High, 8, DedupeKey: "battery:" + key));
            }
        var tr = Tracking();
        bool live = tr.EngineRunning && tr.State == "Tracking";
        if (_trackingWasLive && !live)
            Hub.Enqueue(SourceTracking, "KineForge", new NotificationRequest("Tracking stopped", tr.State, Urgency.High, 8, DedupeKey: "tracking-lost"));
        _trackingWasLive = live;
    }

    // ------------------------------------------------------------------ toasts (NOTIF-01)

    private void Toasts(double now, GraphicsDevice gfx)
    {
        if (_toastUntil >= 0 && now < _toastUntil) return;
        if (_toastUntil >= 0) { _toastOverlay?.Show(false); _toastUntil = -1; }
        if (!_toasts.TryDequeue(out var n)) return;
        if (_toastOverlay is null)
        {
            _toastOverlay = new OverlaySurface("kineforge.spatial.toast", "KineForge notification");
            _toastOverlay.SetWidth(0.42f);
            _toastOverlay.SetSortOrder(20);
            _toastCanvas = new PanelCanvas(gfx, 720, 200);
        }
        var c = _toastCanvas!.Canvas;
        c.Clear(Theme.Background);
        var accent = n.Request.Urgency >= Urgency.High ? Theme.Warn : Theme.Accent;
        using (var bar = Theme.Fill(accent)) c.DrawRect(0, 0, 10, 200, bar);
        Theme.DrawText(c, n.SourceName, 36, 42, 20, Theme.Muted, maxWidth: 650);
        Theme.DrawText(c, n.Request.Title, 36, 90, 34, Theme.Text, bold: true, maxWidth: 650);
        if (n.Request.Body is { Length: > 0 } body) Theme.DrawText(c, body, 36, 140, 24, Theme.Text, maxWidth: 650);
        _toastCanvas.Upload();
        _toastOverlay.SetTexture(_toastCanvas.Texture);
        // Below the line of sight so it never covers the game view.
        _toastOverlay.SetDeviceRelative(0, new Pose(new Vector3(0, -0.22f, -0.85f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.25f)));
        _toastOverlay.Show(true);
        _toastUntil = now + Math.Clamp(n.Request.TimeoutSeconds, 2, 30);
    }

    // ------------------------------------------------------------------ formatting

    private static string RoleName(TrackedRole r) => r switch
    {
        TrackedRole.Hmd => "Headset", TrackedRole.LeftHand => "Left", TrackedRole.RightHand => "Right", TrackedRole.Tracker => "Tracker", _ => r.ToString(),
    };
    private static string Battery(VrDevice d) => d.Battery.Value is { } b ? $"{b * 100:0}%" + (d.Charging == true ? " charging" : "") : "battery unknown";
    private static SKColor BatteryColor(VrDevice d) => d.Battery.Value is { } b && b <= 0.15f && d.Charging != true ? Theme.Warn : Theme.Text;
    private static string Pct(Measured<double> m) => m.Value is { } v ? $"{v:0}%" : "unknown";
    private static string Ms(Measured<double> m) => m.Value is { } v ? $"{v:0.0} ms" : "unknown";
    private static string Bytes(Measured<long> m) => m.Value is { } v ? $"{v / 1073741824.0:0.0} GB" : "unknown";
    private static string Ram(SystemSnapshot s) => s.RamUsedBytes.Value is { } u && s.RamTotalBytes.Value is { } t ? $"{u / 1073741824.0:0.0} / {t / 1073741824.0:0} GB" : "unknown";
    private static string Duration(double s) => s >= 3600 ? $"{(int)(s / 3600)}h {(int)(s % 3600 / 60)}m" : $"{(int)(s / 60)}m";
    private static string Shorten(string t, int n) => t.Length <= n ? t : t[..(n - 1)] + "…";

    public async ValueTask DisposeAsync()
    {
        OnDisconnected();
        if (Api is not null) { _notificationApi?.Dispose(); await Api.DisposeAsync().ConfigureAwait(false); }
        await StopExtrasAsync().ConfigureAwait(false);
        await Telemetry.DisposeAsync().ConfigureAwait(false);
        await Hub.DisposeAsync().ConfigureAwait(false);
        _pose.Dispose();
    }
}
