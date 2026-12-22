// SPDX-License-Identifier: Apache-2.0
// SP-01, SP-02, PERF-01/02: the OpenVR runtime adapter. Attaches as an overlay application only when SteamVR
// is already running (never starts it), reads device poses, battery and compositor timing, and shuts down
// cleanly when SteamVR quits.
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using KineForge.Spatial.Contracts;
using KineForge.Spatial.Core;
using Valve.VR;

namespace KineForge.Spatial.Vr;

internal enum VrState { NotRunning, Connecting, Ready, Failed, Quitting }

internal sealed class VrRuntime : IAnchorPoses, IDisposable
{
    private readonly TrackedDevicePose_t[] _poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
    private readonly Dictionary<string, uint> _serialToIndex = new(StringComparer.Ordinal);
    private CVRSystem? _system;

    public VrState State { get; private set; } = VrState.NotRunning;
    public string? Error { get; private set; }
    public ETrackingUniverseOrigin Universe { get; set; } = ETrackingUniverseOrigin.TrackingUniverseStanding;
    public bool DashboardVisible { get; private set; }
    public event Action<VrEventKind, uint>? Event;

    /// <summary>SteamVR server process present. We only attach to a running runtime.</summary>
    public static bool SteamVrRunning() => Process.GetProcessesByName("vrserver").Length > 0;

    public bool TryConnect()
    {
        if (_system is not null) return true;
        if (!SteamVrRunning()) { State = VrState.NotRunning; Error = null; return false; }
        State = VrState.Connecting;
        var err = EVRInitError.None;
        try { _system = OpenVR.Init(ref err, EVRApplicationType.VRApplication_Overlay); }
        catch (DllNotFoundException) { State = VrState.Failed; Error = "openvr_api.dll is missing next to KineForge.Spatial.exe."; return false; }
        if (err != EVRInitError.None || _system is null)
        {
            _system = null;
            State = VrState.Failed;
            Error = $"SteamVR refused the connection: {OpenVR.GetStringForHmdError(err)}";
            return false;
        }
        State = VrState.Ready; Error = null;
        DashboardVisible = OpenVR.Overlay.IsDashboardVisible();
        RefreshSerials();
        return true;
    }

    /// <summary>Adapter SteamVR renders with, for creating our D3D device on the same GPU (CAP-03).</summary>
    public int DxgiAdapterIndex()
    {
        int idx = -1;
        _system?.GetDXGIOutputInfo(ref idx);
        return idx;
    }

    /// <summary>Updates poses and dispatches events. Returns false when SteamVR asked us to quit.</summary>
    public bool Update()
    {
        if (_system is null) return false;
        _system.GetDeviceToAbsoluteTrackingPose(Universe, 0.011f, _poses);
        var ev = new VREvent_t();
        uint size = (uint)Marshal.SizeOf<VREvent_t>();
        while (_system.PollNextEvent(ref ev, size))
        {
            switch ((EVREventType)ev.eventType)
            {
                case EVREventType.VREvent_Quit:
                    State = VrState.Quitting;
                    Event?.Invoke(VrEventKind.Quit, 0);
                    _system.AcknowledgeQuit_Exiting();
                    return false;
                case EVREventType.VREvent_DashboardActivated: DashboardVisible = true; Event?.Invoke(VrEventKind.DashboardOpened, 0); break;
                case EVREventType.VREvent_DashboardDeactivated: DashboardVisible = false; Event?.Invoke(VrEventKind.DashboardClosed, 0); break;
                case EVREventType.VREvent_TrackedDeviceActivated: RefreshSerials(); Event?.Invoke(VrEventKind.DeviceAdded, ev.trackedDeviceIndex); break;
                case EVREventType.VREvent_TrackedDeviceDeactivated: RefreshSerials(); Event?.Invoke(VrEventKind.DeviceRemoved, ev.trackedDeviceIndex); break;
                case EVREventType.VREvent_SceneApplicationChanged: Event?.Invoke(VrEventKind.SceneAppChanged, 0); break;
            }
        }
        return true;
    }

    public Pose? DevicePose(uint index)
    {
        if (index >= _poses.Length) return null;
        ref var p = ref _poses[index];
        if (!p.bPoseIsValid || !p.bDeviceIsConnected) return null;
        var pose = FromMatrix(p.mDeviceToAbsoluteTracking);
        return pose.IsFinite ? pose : null;
    }

    public uint HandIndex(Hand h) => _system?.GetTrackedDeviceIndexForControllerRole(h == Hand.Left ? ETrackedControllerRole.LeftHand : ETrackedControllerRole.RightHand) ?? uint.MaxValue;

    public Pose? Get(Anchor a) => a.Kind switch
    {
        AnchorKind.World => Pose.Identity,
        AnchorKind.Head => DevicePose(OpenVR.k_unTrackedDeviceIndex_Hmd),
        AnchorKind.LeftHand => DevicePose(HandIndex(Hand.Left)),
        AnchorKind.RightHand => DevicePose(HandIndex(Hand.Right)),
        AnchorKind.Tracker => a.TrackerSerial is not null && _serialToIndex.TryGetValue(a.TrackerSerial, out var i) ? DevicePose(i) : null,
        _ => null,
    };

    public uint? TrackerIndex(string serial) => _serialToIndex.TryGetValue(serial, out var i) ? i : null;

    private void RefreshSerials()
    {
        _serialToIndex.Clear();
        if (_system is null) return;
        for (uint i = 0; i < OpenVR.k_unMaxTrackedDeviceCount; i++)
            if (_system.GetTrackedDeviceClass(i) != ETrackedDeviceClass.Invalid && StringProp(i, ETrackedDeviceProperty.Prop_SerialNumber_String) is { Length: > 0 } s)
                _serialToIndex[s] = i;
    }

    public string? StringProp(uint index, ETrackedDeviceProperty prop)
    {
        if (_system is null) return null;
        var err = ETrackedPropertyError.TrackedProp_Success;
        var sb = new StringBuilder(256);
        _system.GetStringTrackedDeviceProperty(index, prop, sb, (uint)sb.Capacity, ref err);
        return err == ETrackedPropertyError.TrackedProp_Success ? sb.ToString() : null;
    }

    /// <summary>Devices with battery state. Battery is Unknown when the driver does not report it (TRK-02);
    /// it is never guessed.</summary>
    public List<VrDevice> Devices()
    {
        var list = new List<VrDevice>();
        if (_system is null) return list;
        long now = MonoTime.Now;
        for (uint i = 0; i < OpenVR.k_unMaxTrackedDeviceCount; i++)
        {
            var cls = _system.GetTrackedDeviceClass(i);
            if (cls is ETrackedDeviceClass.Invalid or ETrackedDeviceClass.TrackingReference or ETrackedDeviceClass.DisplayRedirect) continue;
            var err = ETrackedPropertyError.TrackedProp_Success;
            bool provides = _system.GetBoolTrackedDeviceProperty(i, ETrackedDeviceProperty.Prop_DeviceProvidesBatteryStatus_Bool, ref err) && err == ETrackedPropertyError.TrackedProp_Success;
            Measured<float> battery = Measured<float>.Unknown;
            bool? charging = null;
            if (provides)
            {
                float pct = _system.GetFloatTrackedDeviceProperty(i, ETrackedDeviceProperty.Prop_DeviceBatteryPercentage_Float, ref err);
                if (err == ETrackedPropertyError.TrackedProp_Success && float.IsFinite(pct)) battery = new Measured<float>(Math.Clamp(pct, 0, 1), now);
                bool ch = _system.GetBoolTrackedDeviceProperty(i, ETrackedDeviceProperty.Prop_DeviceIsCharging_Bool, ref err);
                if (err == ETrackedPropertyError.TrackedProp_Success) charging = ch;
            }
            var role = cls switch
            {
                ETrackedDeviceClass.HMD => TrackedRole.Hmd,
                ETrackedDeviceClass.Controller => _system.GetControllerRoleForTrackedDeviceIndex(i) switch
                {
                    ETrackedControllerRole.LeftHand => TrackedRole.LeftHand,
                    ETrackedControllerRole.RightHand => TrackedRole.RightHand,
                    _ => TrackedRole.Other,
                },
                ETrackedDeviceClass.GenericTracker => TrackedRole.Tracker,
                _ => TrackedRole.Other,
            };
            list.Add(new VrDevice(i, role,
                StringProp(i, ETrackedDeviceProperty.Prop_ModelNumber_String) ?? cls.ToString(),
                StringProp(i, ETrackedDeviceProperty.Prop_SerialNumber_String),
                _poses[i].bDeviceIsConnected, _poses[i].bPoseIsValid, battery, charging));
        }
        return list;
    }

    /// <summary>Compositor timing as reported by SteamVR (PERF-02). Values SteamVR does not report stay Unknown;
    /// counters are cumulative for the current scene application. Null when not connected.</summary>
    public CompositorTiming? Timing()
    {
        if (State != VrState.Ready || _system is null) return null;
        long now = MonoTime.Now;
        var t = new Compositor_FrameTiming { m_nSize = (uint)Marshal.SizeOf<Compositor_FrameTiming>() };
        bool haveFrame = OpenVR.Compositor.GetFrameTiming(ref t, 0);
        var c = new Compositor_CumulativeStats();
        OpenVR.Compositor.GetCumulativeStats(ref c, (uint)Marshal.SizeOf<Compositor_CumulativeStats>());
        var err = ETrackedPropertyError.TrackedProp_Success;
        float hz = _system.GetFloatTrackedDeviceProperty(OpenVR.k_unTrackedDeviceIndex_Hmd, ETrackedDeviceProperty.Prop_DisplayFrequency_Float, ref err);
        Measured<double> M(bool ok, double v) => ok && double.IsFinite(v) && v >= 0 ? new Measured<double>(v, now) : Measured<double>.Unknown;
        return new CompositorTiming(now, err == ETrackedPropertyError.TrackedProp_Success && hz > 0 ? hz : 0,
            Measured<double>.Unknown,                                    // per-frame app CPU time is not exposed
            M(haveFrame, t.m_flPreSubmitGpuMs + t.m_flPostSubmitGpuMs),
            M(haveFrame, t.m_flCompositorRenderCpuMs),
            M(haveFrame, t.m_flCompositorRenderGpuMs),
            c.m_nNumFramePresents, c.m_nNumDroppedFrames, c.m_nNumReprojectedFrames);
    }

    public uint SceneProcessId() => State == VrState.Ready ? OpenVR.Applications.GetCurrentSceneProcessId() : 0;

    public static Pose FromMatrix(HmdMatrix34_t m) => Pose.FromMatrix34([m.m0, m.m1, m.m2, m.m3, m.m4, m.m5, m.m6, m.m7, m.m8, m.m9, m.m10, m.m11]);

    public static HmdMatrix34_t ToMatrix(Pose p)
    {
        var a = p.ToMatrix34();
        return new HmdMatrix34_t { m0 = a[0], m1 = a[1], m2 = a[2], m3 = a[3], m4 = a[4], m5 = a[5], m6 = a[6], m7 = a[7], m8 = a[8], m9 = a[9], m10 = a[10], m11 = a[11] };
    }

    public static HmdVector3_t ToVec(Vector3 v) => new() { v0 = v.X, v1 = v.Y, v2 = v.Z };

    public void Dispose()
    {
        if (_system is null) return;
        _system = null;
        State = VrState.NotRunning;
        OpenVR.Shutdown();
    }
}

internal enum VrEventKind { Quit, DashboardOpened, DashboardClosed, DeviceAdded, DeviceRemoved, SceneAppChanged }
