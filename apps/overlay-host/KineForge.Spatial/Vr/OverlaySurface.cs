// SPDX-License-Identifier: Apache-2.0
// SP-03, SP-04, SP-05: one OpenVR overlay. Every call checks its result; failures are reported, not hidden.
using System.Numerics;
using KineForge.Spatial.Core;
using Valve.VR;
using Vortice.Direct3D11;

namespace KineForge.Spatial.Vr;

internal sealed class OverlaySurface : IDisposable
{
    private ulong _handle;
    private bool _shown;
    private float _width = -1, _alpha = -1, _curve = -1, _brightness = -1;

    public string Key { get; }
    public string? LastError { get; private set; }
    public bool IsValid => _handle != 0;

    public OverlaySurface(string key, string name)
    {
        Key = key;
        // Overlay keys are global in SteamVR: if ours already exists (crash restart), reuse it rather than fail.
        var err = OpenVR.Overlay.FindOverlay(key, ref _handle);
        if (err != EVROverlayError.None || _handle == 0)
        {
            _handle = 0;
            err = OpenVR.Overlay.CreateOverlay(key, name, ref _handle);
            if (err != EVROverlayError.None) { LastError = $"CreateOverlay: {OpenVR.Overlay.GetOverlayErrorNameFromEnum(err)}"; _handle = 0; return; }
        }
        Check(OpenVR.Overlay.SetOverlayFlag(_handle, VROverlayFlags.SendVRSmoothScrollEvents, false));
        Check(OpenVR.Overlay.SetOverlayFlag(_handle, VROverlayFlags.SortWithNonSceneOverlays, true));
    }

    public void SetTexture(ID3D11Texture2D tex)
    {
        if (_handle == 0) return;
        var t = new Texture_t { handle = tex.NativePointer, eType = ETextureType.DirectX, eColorSpace = EColorSpace.Auto };
        Check(OpenVR.Overlay.SetOverlayTexture(_handle, ref t));
    }

    public void SetWidth(float meters) { if (_handle != 0 && meters != _width) { _width = meters; Check(OpenVR.Overlay.SetOverlayWidthInMeters(_handle, meters)); } }
    public void SetAlpha(float a) { if (_handle != 0 && a != _alpha) { _alpha = a; Check(OpenVR.Overlay.SetOverlayAlpha(_handle, a)); } }
    public void SetCurvature(float c) { if (_handle != 0 && c != _curve) { _curve = c; Check(OpenVR.Overlay.SetOverlayCurvature(_handle, c)); } }
    public void SetBrightness(float b)
    {
        // Overlay color multiplies the texture: brightness above 1 cannot be expressed this way and is clamped.
        if (_handle == 0 || b == _brightness) return;
        _brightness = b;
        float m = Math.Clamp(b, 0f, 1f);
        Check(OpenVR.Overlay.SetOverlayColor(_handle, m, m, m));
    }
    public void SetSortOrder(uint order) { if (_handle != 0) Check(OpenVR.Overlay.SetOverlaySortOrder(_handle, order)); }

    public void SetAbsolute(Pose world, ETrackingUniverseOrigin universe)
    {
        if (_handle == 0) return;
        var m = VrRuntime.ToMatrix(world);
        Check(OpenVR.Overlay.SetOverlayTransformAbsolute(_handle, universe, ref m));
    }

    /// <summary>Attach to a tracked device; the compositor applies the newest device pose itself (lowest latency).</summary>
    public void SetDeviceRelative(uint device, Pose local)
    {
        if (_handle == 0) return;
        var m = VrRuntime.ToMatrix(local);
        Check(OpenVR.Overlay.SetOverlayTransformTrackedDeviceRelative(_handle, device, ref m));
    }

    public void Show(bool visible)
    {
        if (_handle == 0 || visible == _shown) return;
        _shown = visible;
        Check(visible ? OpenVR.Overlay.ShowOverlay(_handle) : OpenVR.Overlay.HideOverlay(_handle));
    }

    public bool Visible => _shown;

    /// <summary>Ray test in tracking space. UV has v measured from the bottom edge of the texture.</summary>
    public bool Intersect(Vector3 origin, Vector3 direction, ETrackingUniverseOrigin universe, out Vector2 uv, out float distance, out Vector3 point)
    {
        uv = default; distance = 0; point = default;
        if (_handle == 0 || !_shown) return false;
        var p = new VROverlayIntersectionParams_t { vSource = VrRuntime.ToVec(origin), vDirection = VrRuntime.ToVec(direction), eOrigin = universe };
        var r = new VROverlayIntersectionResults_t();
        if (!OpenVR.Overlay.ComputeOverlayIntersection(_handle, ref p, ref r)) return false;
        uv = new Vector2(r.vUVs.v0, r.vUVs.v1);
        distance = r.fDistance;
        point = new Vector3(r.vPoint.v0, r.vPoint.v1, r.vPoint.v2);
        return true;
    }

    private void Check(EVROverlayError e)
    {
        if (e != EVROverlayError.None) LastError = OpenVR.Overlay.GetOverlayErrorNameFromEnum(e);
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        try { OpenVR.Overlay.DestroyOverlay(_handle); } catch (Exception) { }
        _handle = 0;
    }
}
