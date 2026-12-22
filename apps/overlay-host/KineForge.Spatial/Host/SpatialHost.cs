// SPDX-License-Identifier: Apache-2.0
// The Spatial main loop. Single thread owns OpenVR, D3D and all surfaces; other threads post work to it.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using KineForge.Common;
using KineForge.Spatial.Capture;
using KineForge.Spatial.Core;
using KineForge.Spatial.Gfx;
using KineForge.Spatial.Input;
using KineForge.Spatial.Vr;
using SkiaSharp;
using Valve.VR;

namespace KineForge.Spatial.Host;

internal sealed class HostState
{
    public string? ActiveWorkspace { get; set; }
    public float[] OriginPosition { get; set; } = [0, 0, 0];
    public float[] OriginRotation { get; set; } = [0, 0, 0, 1];
    public bool ExitWithSteamVr { get; set; } = true;
    public bool LocalApiEnabled { get; set; }
    public int LocalApiPort { get; set; } = KineForge.Notifications.Api.LocalApiOptions.DefaultPort;
    public bool DoNotDisturb { get; set; }
    public bool VrchatEnabled { get; set; }
    public string? SpeechModel { get; set; }
    public string? SpeechMicrophone { get; set; }
    public int ObsPort { get; set; } = KineForge.Obs.ObsClient.DefaultPort;
    /// <summary>OBS WebSocket password, DPAPI-protected for this Windows user; only stored when the user asked.</summary>
    public string? ObsPasswordProtected { get; set; }
}

internal sealed class SpatialHost : IDisposable
{
    private readonly VrRuntime _vr = new();
    private readonly VrInput _input = new();
    private readonly DesktopInput _desktop = new();
    private readonly InputOwnership _own = new();
    private readonly WorkspaceStore _store;
    private readonly string _statePath;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Dictionary<Guid, SurfaceRuntime> _surfaces = [];
    private readonly Dictionary<Hand, GrabState> _grabs = [];
    private readonly float[] _scrollAcc = new float[2];
    private readonly bool[] _panelClick = new bool[2];
    private readonly Guid?[] _panelHover = new Guid?[2];
    private readonly OverlaySurface?[] _cursor = new OverlaySurface?[2];
    private PanelCanvas? _cursorTex;
    private GraphicsDevice? _gfx;
    private Workspace _ws = new() { Name = "Default" };
    private HostState _state = new();
    private Pose _origin = Pose.Identity;
    private List<LiveSource>? _sourceCache;
    private double _sourceCacheTime = -10, _dirtySince = -1, _nextConnect;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public string Status { get; private set; } = "Waiting for SteamVR";
    public IReadOnlyDictionary<Guid, SurfaceRuntime> Surfaces => _surfaces;
    public Workspace Workspace => _ws;
    public WorkspaceStore Store => _store;
    public VrRuntime Vr => _vr;
    public GraphicsDevice? Graphics => _gfx;
    public string? LastInputError => _desktop.LastError;
    public Func<SurfaceRuntime, PanelCanvas?>? PanelProvider { get; set; }
    public double Now => _clock.Elapsed.TotalSeconds;
    /// <summary>Raised (on the host thread) when Studio asks the host to exit.</summary>
    public event Action? ShutdownRequested;
    public void RequestShutdown() => ShutdownRequested?.Invoke();

    public SpatialHost()
    {
        var dir = Path.Combine(AppPaths.DataDir, "spatial");
        _store = new WorkspaceStore(Path.Combine(dir, "workspaces"));
        _statePath = Path.Combine(dir, "state.json");
        LoadState();
        Services = new SpatialServices(this);
        Services.Hub.DoNotDisturb = _state.DoNotDisturb;
        PanelProvider = rt => _gfx is null ? null : Services.Render(rt, _gfx);
    }

    public SpatialServices Services { get; }
    internal HostState Settings => _state;
    public void SaveSettings() => SaveState();

    /// <summary>Runs <paramref name="a"/> on the host thread and waits for it.</summary>
    public Task<T> Invoke<T>(Func<T> a)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Enqueue(() => { try { tcs.SetResult(a()); } catch (Exception e) { tcs.SetException(e); } });
        return tcs.Task;
    }

    public void Run(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            double now = Now;
            if (_vr.State != VrState.Ready)
            {
                DrainWork();
                if (now >= _nextConnect)
                {
                    _nextConnect = now + 2;
                    if (_vr.TryConnect()) OnConnected();
                    else Status = _vr.Error ?? "Waiting for SteamVR (KineForge Spatial does not start SteamVR)";
                }
                Thread.Sleep(100);
                continue;
            }
            if (!_vr.Update())
            {
                OnDisconnected(ReleaseReason.Shutdown);
                if (_state.ExitWithSteamVr) return;
                continue;
            }
            DrainWork();
            _input.Update();
            foreach (var rt in _surfaces.Values) rt.Tick(now, Sources, _vr, _origin);
            Services.Tick(now, _vr, _gfx!);
            Pointers(now);
            _desktop.ApplyReleases(_own.Tick(now));
            if (_dirtySince >= 0 && now - _dirtySince > 1.0) SaveWorkspace();
            // Paces us to the compositor; returns early on timeout so the loop keeps serving commands.
            if (OpenVR.Overlay.WaitFrameSync(20) != EVROverlayError.None) Thread.Sleep(5);
        }
        OnDisconnected(ReleaseReason.Shutdown);
    }

    private void DrainWork()
    {
        while (_work.TryDequeue(out var a)) a();
    }

    private IReadOnlyList<LiveSource> Sources()
    {
        if (_sourceCache is null || Now - _sourceCacheTime > 1.5) { _sourceCache = DesktopSources.Enumerate(); _sourceCacheTime = Now; }
        return _sourceCache;
    }

    private void OnConnected()
    {
        try { _gfx ??= GraphicsDevice.Create(_vr.DxgiAdapterIndex()); }
        catch (Exception e) { Status = "Graphics setup failed: " + e.Message; _vr.Dispose(); return; }
        var manifest = Path.Combine(AppContext.BaseDirectory, "input", "actions.json");
        if (!_input.Init(manifest)) Log.Warn(_input.Error ?? "SteamVR Input unavailable");
        _vr.Event += OnVrEvent;
        CreateCursors();
        LoadWorkspace(_state.ActiveWorkspace);
        Services.OnConnected(Now);
        Status = $"Connected to SteamVR on {_gfx.AdapterName}";
        Log.Info(Status);
    }

    private void OnDisconnected(ReleaseReason reason)
    {
        _desktop.ApplyReleases(_own.ReleaseAll(reason));
        _grabs.Clear();
        if (_dirtySince >= 0) SaveWorkspace();
        foreach (var rt in _surfaces.Values) rt.Dispose();
        _surfaces.Clear();
        foreach (var c in _cursor) c?.Dispose();
        _cursor[0] = _cursor[1] = null;
        _cursorTex?.Dispose(); _cursorTex = null;
        Services.OnDisconnected();
        _vr.Event -= OnVrEvent;
        _vr.Dispose();
        Status = "SteamVR closed";
    }

    private void OnVrEvent(VrEventKind kind, uint device)
    {
        switch (kind)
        {
            case VrEventKind.DashboardOpened:
                _desktop.ApplyReleases(_own.ReleaseAll(ReleaseReason.DashboardOpened));
                _grabs.Clear();
                break;
            case VrEventKind.DeviceRemoved:
                _desktop.ApplyReleases(_own.ReleaseAll(ReleaseReason.ControllerLost));
                break;
        }
    }

    // ---------------------------------------------------------------- pointers, grabbing

    private sealed class GrabState
    {
        public required Guid Surface;
        public GrabManipulation? One;
        public TwoHandManipulation? Two;
    }

    private void Pointers(double now)
    {
        foreach (var rt in _surfaces.Values) rt.Hovered = false;
        var hands = new Dictionary<Hand, HandInput>();
        foreach (var hand in new[] { Hand.Left, Hand.Right })
            hands[hand] = _input.Ready ? _input.Read(hand, _vr.Universe) : default;

        foreach (var (hand, hi) in hands)
        {
            int h = (int)hand;
            if (!hi.Active)
            {
                if (_own.Owner == hand) _desktop.ApplyReleases(_own.ReleaseAll(ReleaseReason.ControllerLost));
                _grabs.Remove(hand);
                _cursor[h]?.Show(false);
                continue;
            }
            if (hi.ToggleWristPressed) ToggleWrist();

            // Continue an active grab first: it keeps working when the ray leaves the panel.
            if (_grabs.TryGetValue(hand, out var g))
            {
                if (!hi.Grab) { _grabs.Remove(hand); MarkDirty(); }
                else { MoveGrab(hand, g, hi, hands); _cursor[h]?.Show(false); continue; }
            }

            var hit = Nearest(hi);
            if (_panelHover[h] is { } ph && ph != hit?.rt.Model.Id)
            {
                if (_surfaces.TryGetValue(ph, out var old)) Services.PanelLeft(old);
                _panelHover[h] = null;
            }
            if (hit is null)
            {
                _panelClick[h] = hi.Click;
                _cursor[h]?.Show(false);
                if (_own.Owner == hand) _desktop.ApplyReleases(_own.Pointer(hand, _own.OwnerSurface ?? Guid.Empty, null, hi.Click, true, now));
                continue;
            }
            var (rt, uv, point) = hit.Value;
            rt.Hovered = true;
            ShowCursor(h, point, rt);

            if (hi.Grab && !rt.Model.Behavior.Locked && Layout.WorldPose(rt.Model, _origin, _vr) is { } world)
            {
                // Second hand on the same surface turns a one-hand grab into scale-and-move.
                var other = hand == Hand.Left ? Hand.Right : Hand.Left;
                if (_grabs.TryGetValue(other, out var og) && og.Surface == rt.Model.Id && hands[other].Active)
                {
                    og.One = null;
                    og.Two = new TwoHandManipulation(hands[Hand.Left].RayOrigin, hands[Hand.Right].RayOrigin, world, rt.Model.WidthMeters);
                    _grabs[hand] = og;
                }
                else _grabs[hand] = new GrabState { Surface = rt.Model.Id, One = new GrabManipulation(hi.Aim!.Value, world) };
                _desktop.ApplyReleases(_own.ReleaseAll(ReleaseReason.SurfaceLeft));
                _input.Pulse(hand);
                continue;
            }

            if (rt.Model.Source.Kind == SourceKind.Panel)
            {
                // Built-in panels: a press (not a hold) on a button runs it.
                bool press = hi.Click && !_panelClick[h];
                _panelClick[h] = hi.Click;
                _panelHover[h] = rt.Model.Id;
                if (Services.PanelPointer(rt, uv.X, uv.Y, press)) _input.Pulse(hand, 0.01f, 0.2f);
                continue;
            }
            _panelClick[h] = hi.Click;
            if (rt.Status != SurfaceStatus.Live || rt.Live is null || rt.Capture is null) continue;
            var bounds = DesktopSources.CurrentBounds(rt.Live);
            if (bounds is null) continue;
            var desk = HitMapping.ToDesktop(uv.X, uv.Y, vFromBottom: true, rt.Crop, rt.Capture.Width, rt.Capture.Height, bounds.Value);
            bool interactive = rt.Model.Behavior.Interactive && !rt.Live.Elevated;
            var actions = new List<InputAction>(_own.Pointer(hand, rt.Model.Id, desk, hi.Click, interactive, now));
            if (interactive && desk is not null)
            {
                if (hi.RightClick) actions.AddRange(_own.Tap(hand, MouseButton.Right, now));
                if (MathF.Abs(hi.Scroll.Y) > 0.15f) actions.AddRange(_own.Scroll(hand, hi.Scroll.Y * 0.25f, 1, false, now, ref _scrollAcc[h]));
            }
            bool hadDown = actions.Any(a => a is ButtonDown);
            if (!_desktop.Apply(actions, DesktopSources.VirtualDesktop(), rt.Live.Kind == SourceKind.Window ? (IntPtr)rt.Live.Handle : IntPtr.Zero, rt.Live.Elevated))
                _desktop.ApplyReleases(_own.ReleaseAll(ReleaseReason.FocusChanged));
            else if (hadDown) _input.Pulse(hand, 0.01f, 0.2f);
        }
    }

    private (SurfaceRuntime rt, Vector2 uv, Vector3 point)? Nearest(HandInput hi)
    {
        (SurfaceRuntime, Vector2, Vector3)? best = null;
        float bestDist = float.MaxValue;
        foreach (var rt in _surfaces.Values)
            if (rt.Overlay.Intersect(hi.RayOrigin, hi.RayDirection, _vr.Universe, out var uv, out var dist, out var point) && dist < bestDist)
            { bestDist = dist; best = (rt, uv, point); }
        return best;
    }

    private void MoveGrab(Hand hand, GrabState g, HandInput hi, Dictionary<Hand, HandInput> hands)
    {
        if (!_surfaces.TryGetValue(g.Surface, out var rt)) { _grabs.Remove(hand); return; }
        Pose world; float width = rt.Model.WidthMeters;
        if (g.Two is not null)
        {
            if (hand == Hand.Left) return;                 // updated once, by the right hand
            if (!hands[Hand.Left].Active || !hands[Hand.Left].Grab) { _grabs.Remove(Hand.Left); g.Two = null; return; }
            (world, width) = g.Two.Update(hands[Hand.Left].RayOrigin, hands[Hand.Right].RayOrigin);
        }
        else if (g.One is not null && hi.Aim is { } aim) world = g.One.Update(aim);
        else return;
        Pose? anchor = rt.Model.Anchor.Kind == AnchorKind.World ? _origin : _vr.Get(rt.Model.Anchor);
        if (anchor is null) return;
        rt.Model.Local = anchor.Value.Inverse() * world;
        rt.Model.WidthMeters = Math.Clamp(width, Surface.MinWidth, Surface.MaxWidth);
    }

    private void CreateCursors()
    {
        if (_gfx is null) return;
        _cursorTex = new PanelCanvas(_gfx, 64, 64);
        var c = _cursorTex.Canvas;
        c.Clear(SKColors.Transparent);
        using (var ring = Theme.Stroke(SKColors.Black.WithAlpha(160), 6)) c.DrawCircle(32, 32, 22, ring);
        using (var dot = Theme.Fill(Theme.Accent)) c.DrawCircle(32, 32, 18, dot);
        using (var inner = Theme.Fill(SKColors.White)) c.DrawCircle(32, 32, 7, inner);
        _cursorTex.Upload();
        for (int i = 0; i < 2; i++)
        {
            _cursor[i] = new OverlaySurface($"kineforge.spatial.cursor{i}", "KineForge pointer");
            _cursor[i]!.SetTexture(_cursorTex.Texture);
            _cursor[i]!.SetWidth(0.018f);
            _cursor[i]!.SetSortOrder(10);
        }
    }

    private void ShowCursor(int h, Vector3 point, SurfaceRuntime rt)
    {
        if (_cursor[h] is not { } c || Layout.WorldPose(rt.Model, _origin, _vr) is not { } world) return;
        // Sit just in front of the panel, facing the same way.
        c.SetAbsolute(new Pose(point - world.Forward * 0.003f, world.Rotation), _vr.Universe);
        c.Show(true);
    }

    // ---------------------------------------------------------------- workspace and commands

    public void MarkDirty() { if (_dirtySince < 0) _dirtySince = Now; }

    public bool LoadWorkspace(string? id)
    {
        Workspace? w = null; string? problem = null;
        if (!string.IsNullOrEmpty(id)) w = _store.Load(id, out problem);
        if (problem is not null) Log.Warn($"Workspace '{id}': {problem}");
        foreach (var rt in _surfaces.Values) rt.Dispose();
        _surfaces.Clear();
        _ws = w ?? new Workspace { Name = "Default" };
        if (_gfx is not null)
            foreach (var s in _ws.Surfaces) AddRuntime(s);
        _state.ActiveWorkspace = string.IsNullOrEmpty(_ws.Id) ? null : _ws.Id;
        SaveState();
        return w is not null;
    }

    private SurfaceRuntime AddRuntime(Surface s)
    {
        var rt = new SurfaceRuntime(_gfx!, s) { PanelProvider = PanelProvider };
        if (rt.Overlay.LastError is { } e) Log.Warn($"Overlay for '{s.Name}': {e}");
        _surfaces[s.Id] = rt;
        return rt;
    }

    public void SaveWorkspace()
    {
        _dirtySince = -1;
        if (_ws.Surfaces.Count == 0 && string.IsNullOrEmpty(_ws.Id)) return;
        try { _store.Save(_ws); _state.ActiveWorkspace = _ws.Id; SaveState(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Log.Warn("Saving workspace failed: " + e.Message); }
    }

    public Surface AddSurface(SourceDescriptor source, string name)
    {
        if (_gfx is null) throw new InvalidOperationException("SteamVR is not connected.");
        var head = _vr.DevicePose(OpenVR.k_unTrackedDeviceIndex_Hmd) ?? new Pose(new Vector3(0, 1.6f, 0), Quaternion.Identity);
        var world = Layout.InFrontOf(head, 1.0f);
        var s = new Surface { Name = name, Source = source, Local = _origin.Inverse() * world };
        _ws.Surfaces.Add(s);
        AddRuntime(s);
        MarkDirty();
        return s;
    }

    public bool RemoveSurface(Guid id)
    {
        if (!_surfaces.Remove(id, out var rt)) return false;
        _desktop.ApplyReleases(_own.ReleaseAll(ReleaseReason.SurfaceLeft));
        rt.Dispose();
        _ws.Surfaces.RemoveAll(s => s.Id == id);
        MarkDirty();
        return true;
    }

    public void Recenter()
    {
        if (_vr.DevicePose(OpenVR.k_unTrackedDeviceIndex_Hmd) is not { } hmd) throw new InvalidOperationException("The headset is not tracked.");
        _origin = Layout.RecenterOrigin(hmd);
        SaveState();
    }

    /// <summary>Emergency: hide everything and release all input (INPUT-07).</summary>
    public void HideAll()
    {
        _desktop.ApplyReleases(_own.ReleaseAll(ReleaseReason.EmergencyHide));
        _grabs.Clear();
        foreach (var rt in _surfaces.Values) rt.Model.Visible = false;
        MarkDirty();
    }

    /// <summary>KB-04: types the keyboard text into the window that has focus, after the user pressed the button.</summary>
    public bool TypeIntoForeground(string text, out string? why)
    {
        why = null;
        var fg = Native.Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) { why = "No window has focus. Click a window on a desktop panel first."; return false; }
        Native.Win32.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) { why = "KineForge has focus. Click the window to type into first."; return false; }
        if (Capture.DesktopSources.IsElevatedProcess(pid)) { why = "The active window runs as administrator; Windows does not allow typing into it."; return false; }
        long before = _desktop.Sent;
        _desktop.TypeText(text);
        if (_desktop.Sent == before && text.Length > 0) { why = "Windows blocked the key events."; return false; }
        return true;
    }

    private void ToggleWrist()
    {
        foreach (var rt in _surfaces.Values)
            if (rt.Model.Source is { Kind: SourceKind.Panel, PanelId: "wrist" }) { rt.Model.Visible = !rt.Model.Visible; MarkDirty(); }
    }

    public IReadOnlyList<LiveSource> ListSources() => Sources();

    // ---------------------------------------------------------------- persistence

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private void LoadState()
    {
        try
        {
            if (File.Exists(_statePath)) _state = JsonSerializer.Deserialize<HostState>(File.ReadAllText(_statePath)) ?? new();
            var p = _state.OriginPosition; var r = _state.OriginRotation;
            if (p.Length == 3 && r.Length == 4) _origin = Pose.Validated(new Vector3(p[0], p[1], p[2]), new Quaternion(r[0], r[1], r[2], r[3]));
        }
        catch (Exception e) when (e is IOException or JsonException or ArgumentException) { _state = new(); _origin = Pose.Identity; }
    }

    private void SaveState()
    {
        _state.OriginPosition = [_origin.Position.X, _origin.Position.Y, _origin.Position.Z];
        _state.OriginRotation = [_origin.Rotation.X, _origin.Rotation.Y, _origin.Rotation.Z, _origin.Rotation.W];
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var tmp = _statePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_state, Json));
            File.Move(tmp, _statePath, true);
        }
        catch (IOException e) { Log.Warn("Saving state failed: " + e.Message); }
    }

    public void Dispose()
    {
        if (_vr.State == VrState.Ready) OnDisconnected(ReleaseReason.Shutdown);
        _gfx?.Dispose();
    }
}
