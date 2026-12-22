// SPDX-License-Identifier: Apache-2.0
// Live state of one surface: its overlay, its capture (or panel), and what it shows when the source is gone.
using KineForge.Spatial.Capture;
using KineForge.Spatial.Core;
using KineForge.Spatial.Gfx;
using KineForge.Spatial.Vr;
using SkiaSharp;
using Valve.VR;

namespace KineForge.Spatial.Host;

internal enum SurfaceStatus { Starting, Live, Waiting, Ambiguous, Unsupported, Failed, Panel }

internal sealed class SurfaceRuntime : IDisposable
{
    private readonly GraphicsDevice _gfx;
    private WgcCapture? _capture;
    private PanelCanvas? _statusCanvas;
    private string? _statusDrawn;
    private double _nextResolve;
    private readonly GazeFader _fader = new();

    public Surface Model { get; }
    public OverlaySurface Overlay { get; }
    public LiveSource? Live { get; private set; }
    public SurfaceStatus Status { get; private set; } = SurfaceStatus.Starting;
    public string StatusText { get; private set; } = "Starting";
    public IReadOnlyList<LiveSource> Candidates { get; private set; } = [];
    public WgcCapture? Capture => _capture;
    public Func<SurfaceRuntime, PanelCanvas?>? PanelProvider { get; set; }
    public bool Hovered { get; set; }

    public SurfaceRuntime(GraphicsDevice gfx, Surface model)
    {
        _gfx = gfx; Model = model;
        Overlay = new OverlaySurface($"kineforge.spatial.{model.Id:N}", $"KineForge: {model.Name}");
    }

    /// <summary>Crop rectangle in frame pixels (whole frame for now).</summary>
    public PixelRect Crop => _capture is { Width: > 0 } c ? new PixelRect(0, 0, c.Width, c.Height) : new PixelRect(0, 0, 1, 1);

    public void Tick(double now, Func<IReadOnlyList<LiveSource>> sources, VrRuntime vr, Pose origin)
    {
        var m = Model;
        if (m.Source.Kind == SourceKind.Panel)
        {
            Status = SurfaceStatus.Panel;
            if (PanelProvider?.Invoke(this) is { } panel) Overlay.SetTexture(panel.Texture);
        }
        else
        {
            EnsureCapture(now, sources);
            if (_capture is not null)
            {
                _capture.Pacer.Activity = !m.Visible ? SourceActivity.Hidden : Hovered ? SourceActivity.Interactive : SourceActivity.Idle;
                if (_capture.Poll(now, m.Capture) && _capture.Texture is { } tex) Overlay.SetTexture(tex);
                if (_capture.Problem is { } p) { Stop(); SetStatus(SurfaceStatus.Waiting, p + " Waiting for it to come back."); _nextResolve = now + 2; }
            }
            if (_capture is null) ShowStatus();
        }

        Overlay.SetWidth(m.WidthMeters);
        Overlay.SetCurvature(m.Appearance.Curvature);
        Overlay.SetBrightness(m.Appearance.Brightness);

        // Placement: device-relative for tracked anchors (the compositor applies the newest pose).
        bool tracked = true;
        switch (m.Anchor.Kind)
        {
            case AnchorKind.World:
                Overlay.SetAbsolute(origin * m.Local, vr.Universe);
                break;
            case AnchorKind.Head:
                Overlay.SetDeviceRelative(OpenVR.k_unTrackedDeviceIndex_Hmd, m.Local);
                break;
            case AnchorKind.LeftHand or AnchorKind.RightHand:
            {
                uint idx = vr.HandIndex(m.Anchor.Kind == AnchorKind.LeftHand ? Hand.Left : Hand.Right);
                tracked = idx < OpenVR.k_unMaxTrackedDeviceCount && vr.DevicePose(idx) is not null;
                if (tracked) Overlay.SetDeviceRelative(idx, m.Local);
                break;
            }
            case AnchorKind.Tracker:
                tracked = vr.Get(m.Anchor) is not null;
                if (tracked && vr.TrackerIndex(m.Anchor.TrackerSerial!) is { } ti) Overlay.SetDeviceRelative(ti, m.Local);
                break;
        }

        float alpha = m.Appearance.Opacity;
        if (m.Behavior.GazeFade && vr.DevicePose(OpenVR.k_unTrackedDeviceIndex_Hmd) is { } head && Layout.WorldPose(m, origin, vr) is { } world)
        {
            var to = System.Numerics.Vector3.Normalize(world.Position - head.Position);
            float angle = MathF.Acos(Math.Clamp(System.Numerics.Vector3.Dot(head.Forward, to), -1, 1)) * 180 / MathF.PI;
            alpha *= Hovered ? 1 : _fader.Update(angle, m.Behavior.GazeFadeAngleDeg, now, 1 / 90.0);
        }
        Overlay.SetAlpha(alpha);
        // An untracked hand or tracker hides its panels instead of leaving them frozen in space (SP-03).
        Overlay.Show(m.Visible && tracked && alpha > 0.01f);
    }

    private void EnsureCapture(double now, Func<IReadOnlyList<LiveSource>> sources)
    {
        if (_capture is not null || now < _nextResolve) return;
        _nextResolve = now + 2;
        if (!WgcCapture.IsSupported) { SetStatus(SurfaceStatus.Unsupported, "Windows Graphics Capture is not available on this PC."); return; }
        var r = SourceResolver.Resolve(Model.Source, sources());
        Candidates = r.Candidates;
        switch (r.Outcome)
        {
            case ResolveOutcome.Missing:
                SetStatus(SurfaceStatus.Waiting, $"Waiting for {Model.Source.Describe()}");
                return;
            case ResolveOutcome.Ambiguous:
                SetStatus(SurfaceStatus.Ambiguous, $"{r.Candidates.Count} windows match. Choose one in KineForge Studio.");
                return;
        }
        try
        {
            _capture = new WgcCapture(_gfx.Device, r.Source!, Model.Capture.ShowCursor);
            Live = r.Source;
            SetStatus(SurfaceStatus.Live, r.Source!.Elevated ? "View only: this window runs as administrator" : "Live");
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentException)
        {
            _capture = null;
            SetStatus(SurfaceStatus.Failed, "Cannot capture: " + e.Message);
            _nextResolve = now + 5;
        }
    }

    /// <summary>The user picked a specific window for an ambiguous surface.</summary>
    public void Choose(LiveSource s)
    {
        Stop();
        Model.Source = SourceResolver.Describe(s);
        _nextResolve = 0;
    }

    public void Restart() { Stop(); _nextResolve = 0; }

    private void SetStatus(SurfaceStatus s, string text) { Status = s; StatusText = text; }

    private void ShowStatus()
    {
        string key = $"{Status}|{StatusText}|{Model.Name}";
        if (_statusDrawn == key) return;
        _statusCanvas ??= new PanelCanvas(_gfx, 640, 360);
        var c = _statusCanvas.Canvas;
        c.Clear(Theme.Background);
        var accent = Status is SurfaceStatus.Failed or SurfaceStatus.Unsupported ? Theme.Error : Theme.Warn;
        using (var bar = Theme.Fill(accent)) c.DrawRect(0, 0, 640, 8, bar);
        Theme.DrawText(c, Model.Name, 32, 80, 34, Theme.Text, bold: true, maxWidth: 576);
        var words = StatusText.Split(' ');
        string line = ""; float y = 150;
        using var p = Theme.TextPaint(Theme.Muted, 26);
        foreach (var w in words)
        {
            var next = line.Length == 0 ? w : line + " " + w;
            if (p.MeasureText(next) > 576 && line.Length > 0) { c.DrawText(line, 32, y, p); y += 36; line = w; }
            else line = next;
        }
        if (line.Length > 0) c.DrawText(line, 32, y, p);
        _statusCanvas.Upload();
        Overlay.SetTexture(_statusCanvas.Texture);
        _statusDrawn = key;
    }

    public void Stop()
    {
        _capture?.Dispose();
        _capture = null;
        Live = null;
        _statusDrawn = null;
    }

    public void Dispose()
    {
        Stop();
        Overlay.Dispose();
        _statusCanvas?.Dispose();
    }
}
