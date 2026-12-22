// SPDX-License-Identifier: Apache-2.0
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using KineForge.Common.Model;

namespace KineForge.Studio.Controls;

/// <summary>
/// Real-time 3D skeleton renderer (perspective projection, orbit/pan/zoom camera, joint picking,
/// per-source colouring, confidence-scaled joints and motion trails). Renders whatever the
/// engine publishes; it has no data of its own.
/// </summary>
public sealed class SkeletonView : Control
{
    public static readonly StyledProperty<int> SelectedJointProperty =
        AvaloniaProperty.Register<SkeletonView, int>(nameof(SelectedJoint), -1, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);
    public static readonly StyledProperty<bool> ShowTrailsProperty = AvaloniaProperty.Register<SkeletonView, bool>(nameof(ShowTrails), true);
    public static readonly StyledProperty<bool> ShowGridProperty = AvaloniaProperty.Register<SkeletonView, bool>(nameof(ShowGrid), true);

    public int SelectedJoint { get => GetValue(SelectedJointProperty); set => SetValue(SelectedJointProperty, value); }
    public bool ShowTrails { get => GetValue(ShowTrailsProperty); set => SetValue(ShowTrailsProperty, value); }
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }

    public static readonly StyledProperty<bool> ShowRawProperty = AvaloniaProperty.Register<SkeletonView, bool>(nameof(ShowRaw));
    public static readonly StyledProperty<bool> ShowFusedProperty = AvaloniaProperty.Register<SkeletonView, bool>(nameof(ShowFused));
    public static readonly StyledProperty<bool> ShowEstimateProperty = AvaloniaProperty.Register<SkeletonView, bool>(nameof(ShowEstimate));
    public static readonly StyledProperty<bool> ShowPredictedProperty = AvaloniaProperty.Register<SkeletonView, bool>(nameof(ShowPredicted));
    public static readonly StyledProperty<bool> ShowContactsProperty = AvaloniaProperty.Register<SkeletonView, bool>(nameof(ShowContacts));
    public static readonly StyledProperty<bool> ShowHeatmapProperty = AvaloniaProperty.Register<SkeletonView, bool>(nameof(ShowHeatmap));
    public bool ShowRaw { get => GetValue(ShowRawProperty); set => SetValue(ShowRawProperty, value); }
    public bool ShowFused { get => GetValue(ShowFusedProperty); set => SetValue(ShowFusedProperty, value); }
    public bool ShowEstimate { get => GetValue(ShowEstimateProperty); set => SetValue(ShowEstimateProperty, value); }
    public bool ShowPredicted { get => GetValue(ShowPredictedProperty); set => SetValue(ShowPredictedProperty, value); }
    public bool ShowContacts { get => GetValue(ShowContactsProperty); set => SetValue(ShowContactsProperty, value); }
    public bool ShowHeatmap { get => GetValue(ShowHeatmapProperty); set => SetValue(ShowHeatmapProperty, value); }

    private OverlayFrame? _overlay;
    private Vector3[]? _ghost;
    public void SetOverlay(OverlayFrame? o) => _overlay = o;
    /// <summary>A second skeleton drawn behind the live one (Motion Studio comparison).</summary>
    public void SetGhost(Vector3[]? g) { _ghost = g; InvalidateVisual(); }

    private Color ColorOf(in JointSample j) => ShowHeatmap ? Heat(j.Confidence) : SourceColors[Math.Min((int)j.Source, SourceColors.Length - 1)];
    /// <summary>Red (0) over amber to green (1).</summary>
    private static Color Heat(float c)
    {
        c = Math.Clamp(c, 0, 1);
        var (a, b, t) = c < 0.5f ? (Color.Parse("#E0605A"), Color.Parse("#E0A040"), c * 2) : (Color.Parse("#E0A040"), Color.Parse("#6CC07A"), c * 2 - 1);
        byte M(byte x, byte y) => (byte)(x + (y - x) * t);
        return Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }
    private void DrawStage(DrawingContext ctx, Func<int, Vector3?> at, string color, double opacity)
    {
        var brush = new SolidColorBrush(Color.Parse(color), opacity);
        var pen = new Pen(brush, 1.5, new DashStyle(new double[] { 3, 2 }, 0));
        for (int j = 0; j < Skeleton.JointCount; j++)
        {
            if (at(j) is not { } p || !Project(p, out var s, out _)) continue;
            ctx.DrawEllipse(null, new Pen(brush, 1.5), s, 4, 4);
            if (Skeleton.Parent[j] is >= 0 and var k && at(k) is { } q && Project(q, out var e, out _)) ctx.DrawLine(pen, s, e);
        }
    }

    public static readonly Color[] SourceColors =
    {
        Color.Parse("#4A5260"), // None
        Color.Parse("#7C8CF0"), // Estimated
        Color.Parse("#D9DFE7"), // HMD
        Color.Parse("#D9DFE7"), // Controller
        Color.Parse("#3FB6A8"), // Tracker
        Color.Parse("#4FC3E0"), // IMU
        Color.Parse("#E0A040"), // Camera
        Color.Parse("#9AD27A"), // Fused
        Color.Parse("#B07CE0"), // Simulated
        Color.Parse("#E0605A"), // Predicted
        Color.Parse("#E8875A"), // Reconstructed
    };

    private PoseSnapshot? _snap;
    private const int TrailLength = 120;
    private readonly Vector3[,] _trail = new Vector3[Skeleton.JointCount, TrailLength];
    private int _trailHead, _trailCount;
    private static readonly int[] TrailJoints = { Skeleton.Hips, 12, 15 };   // hips + ankles

    private float _yaw = 0.6f, _pitch = 0.25f, _dist = 3.4f;
    private Vector3 _target = new(0, 0.9f, 0);
    private Point _down, _last;
    private bool _dragging, _moved;
    private PointerUpdateKind _button;

    public SkeletonView() { ClipToBounds = true; Focusable = true; }

    public void Update(PoseSnapshot s)
    {
        _snap = s;
        for (int j = 0; j < Skeleton.JointCount; j++) _trail[j, _trailHead] = s.Joints[j].Position;
        _trailHead = (_trailHead + 1) % TrailLength;
        _trailCount = Math.Min(_trailCount + 1, TrailLength);
        InvalidateVisual();
    }

    public void ClearTrails() { _trailCount = 0; InvalidateVisual(); }

    public void ResetCamera()
    {
        _yaw = 0.6f; _pitch = 0.25f; _dist = 3.4f;
        _target = _snap != null && _snap.Joints[Skeleton.Hips].Valid ? _snap.Joints[Skeleton.Hips].Position : new Vector3(0, 0.9f, 0);
        InvalidateVisual();
    }

    private (Vector3 eye, Vector3 right, Vector3 up, Vector3 fwd) Camera()
    {
        var eye = _target + new Vector3(MathF.Sin(_yaw) * MathF.Cos(_pitch), MathF.Sin(_pitch), MathF.Cos(_yaw) * MathF.Cos(_pitch)) * _dist;
        var fwd = Vector3.Normalize(_target - eye);
        var right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
        var up = Vector3.Cross(right, fwd);
        return (eye, right, up, fwd);
    }

    private bool Project(Vector3 p, out Point s, out float depth)
    {
        var (eye, right, up, fwd) = Camera();
        var d = p - eye;
        float z = Vector3.Dot(d, fwd);
        depth = z;
        s = default;
        if (z < 0.05f) return false;
        float f = (float)(Bounds.Height / 2 / Math.Tan(45 * Math.PI / 360));
        s = new Point(Bounds.Width / 2 + Vector3.Dot(d, right) * f / z, Bounds.Height / 2 - Vector3.Dot(d, up) * f / z);
        return true;
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#0D1015")), new Rect(Bounds.Size));
        if (ShowGrid) DrawGrid(ctx);
        var snap = _snap;
        if (snap == null || snap.State == EngineState.Stopped)
        {
            DrawCenteredText(ctx, snap == null ? "Waiting for engine…" : "Engine stopped", Color.Parse("#8592A3"));
            return;
        }

        if (ShowTrails && _trailCount > 2)
        {
            foreach (int j in TrailJoints)
            {
                Point? prev = null;
                for (int k = 0; k < _trailCount; k++)
                {
                    int idx = (_trailHead - _trailCount + k + TrailLength) % TrailLength;
                    if (!Project(_trail[j, idx], out var p, out _)) { prev = null; continue; }
                    if (prev is { } pp)
                        ctx.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#3FB6A8"), 0.08 + 0.4 * k / _trailCount), 1.5), pp, p);
                    prev = p;
                }
            }
        }

        if (_ghost is { } ghost) DrawStage(ctx, j => ghost[j], "#FFFFFF", 0.35);
        if (_overlay is { } ov)
        {
            if (ShowEstimate) DrawStage(ctx, j => ov.Estimate[j], "#7C8CF0", 0.8);
            if (ShowFused) DrawStage(ctx, j => ov.Fused[j], "#9AD27A", 0.9);
            if (ShowPredicted) DrawStage(ctx, j => ov.Predicted[j], "#E0605A", 0.7);
            if (ShowRaw) DrawStage(ctx, j => ov.Raw[j], "#FFE066", 0.9);
            if (ShowContacts)
                for (int i = 0; i < 2; i++)
                {
                    if (ov.Feet[i] is "" or "swing" || !Project(snap.Joints[i == 0 ? 12 : 15].Position with { Y = 0 }, out var c, out _)) continue;
                    var col = Color.Parse(ov.Feet[i] == "flat" ? "#3FB6A8" : "#E0A040");
                    ctx.DrawEllipse(ov.Locked[i] ? new SolidColorBrush(col, 0.35) : null, new Pen(new SolidColorBrush(col), 2), c, 16, 7);
                }
        }

        // Bones (drawn back to front is unnecessary for lines; keep parent->child order).
        for (int j = 0; j < Skeleton.JointCount; j++)
        {
            int parent = Skeleton.Parent[j];
            if (parent < 0) continue;
            var a = snap.Joints[parent];
            var b = snap.Joints[j];
            if (!a.Valid || !b.Valid) continue;
            if (!Project(a.Position, out var pa, out _) || !Project(b.Position, out var pb, out _)) continue;
            var c = ColorOf(b);
            ctx.DrawLine(new Pen(new SolidColorBrush(c, 0.35 + 0.5 * b.Confidence), 3, lineCap: PenLineCap.Round), pa, pb);
        }
        // Joints
        for (int j = 0; j < Skeleton.JointCount; j++)
        {
            var js = snap.Joints[j];
            if (!Project(js.Position, out var p, out float depth)) continue;
            double r = Math.Clamp((3 + 4 * js.Confidence) * 3.0 / Math.Max(depth, 0.5), 2.5, 9);
            var c = ColorOf(js);
            if (js.Valid) ctx.DrawEllipse(new SolidColorBrush(c), null, p, r, r);
            else ctx.DrawEllipse(null, new Pen(new SolidColorBrush(Color.Parse("#4A5260")), 1), p, r, r);
            if (j == SelectedJoint)
            {
                ctx.DrawEllipse(null, new Pen(Brushes.White, 1.5), p, r + 5, r + 5);
                var label = new FormattedText(Skeleton.JointNames[j], System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface("Inter"), 11, Brushes.White);
                ctx.DrawText(label, new Point(p.X + r + 8, p.Y - 7));
            }
        }
        // Head direction
        var head = snap.Joints[Skeleton.Head];
        if (head.Valid && Project(head.Position, out var hp, out _) &&
            Project(head.Position + Vector3.Transform(new Vector3(0, 0, -0.25f), head.Rotation), out var hf, out _))
            ctx.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#D9DFE7"), 0.6), 1.5), hp, hf);

        if (snap.Flags.HasFlag(PoseFlags.Simulated))
            DrawBadge(ctx, "SIMULATED INPUT", Color.Parse("#B07CE0"));
        else if (snap.State == EngineState.Replay)
            DrawBadge(ctx, "REPLAY", Color.Parse("#E0A040"));
        else if (snap.State == EngineState.NoInput)
            DrawBadge(ctx, "NO HMD INPUT", Color.Parse("#E0605A"));
    }

    private void DrawGrid(DrawingContext ctx)
    {
        var minor = new Pen(new SolidColorBrush(Color.Parse("#1C232C")), 1);
        var major = new Pen(new SolidColorBrush(Color.Parse("#283240")), 1);
        for (int i = -6; i <= 6; i++)
        {
            float v = i * 0.5f;
            Line(ctx, new Vector3(v, 0, -3), new Vector3(v, 0, 3), i == 0 ? major : minor);
            Line(ctx, new Vector3(-3, 0, v), new Vector3(3, 0, v), i == 0 ? major : minor);
        }
        Line(ctx, Vector3.Zero, new Vector3(0.3f, 0, 0), new Pen(new SolidColorBrush(Color.Parse("#B05050")), 2));
        Line(ctx, Vector3.Zero, new Vector3(0, 0, -0.3f), new Pen(new SolidColorBrush(Color.Parse("#5070C0")), 2));   // forward (-Z)
    }

    private void Line(DrawingContext ctx, Vector3 a, Vector3 b, IPen pen)
    {
        // Clip against the near plane by subdividing (cheap and adequate for a floor grid).
        const int n = 12;
        Point? prev = null;
        for (int i = 0; i <= n; i++)
        {
            if (Project(Vector3.Lerp(a, b, i / (float)n), out var p, out _))
            {
                if (prev is { } pp) ctx.DrawLine(pen, pp, p);
                prev = p;
            }
            else prev = null;
        }
    }

    private void DrawBadge(DrawingContext ctx, string text, Color c)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Inter", FontStyle.Normal, FontWeight.SemiBold), 11, new SolidColorBrush(c));
        var rect = new Rect(12, 12, ft.Width + 16, ft.Height + 8);
        ctx.DrawRectangle(new SolidColorBrush(c, 0.12), new Pen(new SolidColorBrush(c, 0.6), 1), rect, 3, 3);
        ctx.DrawText(ft, new Point(20, 16));
    }

    private void DrawCenteredText(DrawingContext ctx, string text, Color c)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Inter"), 14, new SolidColorBrush(c));
        ctx.DrawText(ft, new Point((Bounds.Width - ft.Width) / 2, (Bounds.Height - ft.Height) / 2));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        _button = pt.Properties.PointerUpdateKind;
        _down = _last = pt.Position;
        _dragging = true; _moved = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (!_dragging) return;
        var p = e.GetPosition(this);
        var d = p - _last;
        _last = p;
        if (Math.Abs(p.X - _down.X) + Math.Abs(p.Y - _down.Y) > 3) _moved = true;
        bool pan = _button != PointerUpdateKind.LeftButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (pan)
        {
            var (_, right, up, _) = Camera();
            float k = _dist * 0.0016f;
            _target += (-right * (float)d.X + up * (float)d.Y) * k;
        }
        else
        {
            _yaw -= (float)d.X * 0.008f;
            _pitch = Math.Clamp(_pitch + (float)d.Y * 0.008f, -1.4f, 1.45f);
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _dragging = false;
        e.Pointer.Capture(null);
        if (!_moved && _snap != null)
        {
            var p = e.GetPosition(this);
            int best = -1; double bestD = 16;
            for (int j = 0; j < Skeleton.JointCount; j++)
            {
                if (!Project(_snap.Joints[j].Position, out var s, out _)) continue;
                double dd = Math.Sqrt((s.X - p.X) * (s.X - p.X) + (s.Y - p.Y) * (s.Y - p.Y));
                if (dd < bestD) { bestD = dd; best = j; }
            }
            SelectedJoint = best;
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        _dist = Math.Clamp(_dist * (float)Math.Pow(0.9, e.Delta.Y), 0.5f, 15f);
        InvalidateVisual();
        e.Handled = true;
    }
}
