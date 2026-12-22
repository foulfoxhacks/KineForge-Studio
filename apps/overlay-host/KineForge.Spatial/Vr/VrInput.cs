// SPDX-License-Identifier: Apache-2.0
// INPUT-01, INPUT-02: SteamVR Input actions (rebindable in SteamVR's binding UI). No raw button polling.
using System.Numerics;
using System.Runtime.InteropServices;
using KineForge.Spatial.Core;
using Valve.VR;

namespace KineForge.Spatial.Vr;

internal readonly record struct HandInput(
    bool Active, Vector3 RayOrigin, Vector3 RayDirection, Pose? Aim,
    bool Click, bool RightClick, bool Grab, bool ToggleWristPressed, Vector2 Scroll);

internal sealed class VrInput
{
    private ulong _set, _aim, _click, _rclick, _grab, _scroll, _wrist, _haptic;
    private readonly ulong[] _hand = new ulong[2];
    private readonly VRActiveActionSet_t[] _active = new VRActiveActionSet_t[1];
    private static readonly uint DigitalSize = (uint)Marshal.SizeOf<InputDigitalActionData_t>();
    private static readonly uint AnalogSize = (uint)Marshal.SizeOf<InputAnalogActionData_t>();
    private static readonly uint PoseSize = (uint)Marshal.SizeOf<InputPoseActionData_t>();
    private static readonly uint SetSize = (uint)Marshal.SizeOf<VRActiveActionSet_t>();

    public string? Error { get; private set; }
    public bool Ready { get; private set; }

    public bool Init(string manifestPath)
    {
        var e = OpenVR.Input.SetActionManifestPath(manifestPath);
        if (e != EVRInputError.None) { Error = $"SteamVR Input rejected the action manifest: {e}"; return false; }
        bool ok = H("/actions/spatial", ref _set, true) & H("/actions/spatial/in/Aim", ref _aim) & H("/actions/spatial/in/Click", ref _click)
                & H("/actions/spatial/in/RightClick", ref _rclick) & H("/actions/spatial/in/Grab", ref _grab) & H("/actions/spatial/in/Scroll", ref _scroll)
                & H("/actions/spatial/in/ToggleWrist", ref _wrist) & H("/actions/spatial/out/Haptic", ref _haptic);
        ok &= OpenVR.Input.GetInputSourceHandle("/user/hand/left", ref _hand[0]) == EVRInputError.None;
        ok &= OpenVR.Input.GetInputSourceHandle("/user/hand/right", ref _hand[1]) == EVRInputError.None;
        _active[0] = new VRActiveActionSet_t { ulActionSet = _set };
        Ready = ok;
        if (!ok) Error ??= "Some SteamVR Input actions could not be found.";
        return ok;
    }

    private bool H(string name, ref ulong handle, bool set = false)
    {
        var e = set ? OpenVR.Input.GetActionSetHandle(name, ref handle) : OpenVR.Input.GetActionHandle(name, ref handle);
        if (e != EVRInputError.None) { Error = $"{name}: {e}"; return false; }
        return true;
    }

    /// <summary>Call once per frame before reading hands.</summary>
    public void Update()
    {
        if (!Ready) return;
        OpenVR.Input.UpdateActionState(_active, SetSize);
    }

    public HandInput Read(Hand hand, ETrackingUniverseOrigin universe)
    {
        if (!Ready) return default;
        ulong src = _hand[(int)hand];
        var pose = new InputPoseActionData_t();
        OpenVR.Input.GetPoseActionDataForNextFrame(_aim, universe, ref pose, PoseSize, src);
        Pose? aim = null;
        if (pose.bActive && pose.pose.bPoseIsValid)
        {
            var p = VrRuntime.FromMatrix(pose.pose.mDeviceToAbsoluteTracking);
            if (p.IsFinite) aim = p;
        }
        bool wristPressed = false;
        var w = new InputDigitalActionData_t();
        if (OpenVR.Input.GetDigitalActionData(_wrist, ref w, DigitalSize, src) == EVRInputError.None) wristPressed = w.bActive && w.bState && w.bChanged;
        var sc = new InputAnalogActionData_t();
        OpenVR.Input.GetAnalogActionData(_scroll, ref sc, AnalogSize, src);
        return new HandInput(aim is not null,
            aim?.Position ?? default, aim?.Forward ?? default, aim,
            Digital(_click, src), Digital(_rclick, src), Digital(_grab, src), wristPressed,
            sc.bActive ? new Vector2(sc.x, sc.y) : default);
    }

    private static bool Digital(ulong action, ulong src)
    {
        var d = new InputDigitalActionData_t();
        return OpenVR.Input.GetDigitalActionData(action, ref d, DigitalSize, src) == EVRInputError.None && d.bActive && d.bState;
    }

    public void Pulse(Hand hand, float seconds = 0.02f, float amplitude = 0.3f)
    {
        if (Ready) OpenVR.Input.TriggerHapticVibrationAction(_haptic, 0, seconds, 160, amplitude, _hand[(int)hand]);
    }
}
