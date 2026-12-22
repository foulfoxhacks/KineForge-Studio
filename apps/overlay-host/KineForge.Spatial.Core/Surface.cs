// SPDX-License-Identifier: Apache-2.0
// SP-01..05: the model of one VR panel. The host maps it onto an OpenVR overlay.
using System.Numerics;
using System.Text.Json.Serialization;

namespace KineForge.Spatial.Core;

public enum AnchorKind { World, Head, LeftHand, RightHand, Tracker }

/// <summary>What a surface is attached to. Tracker anchors name the tracker by serial (local only).</summary>
public sealed record Anchor(AnchorKind Kind, string? TrackerSerial = null)
{
    public static readonly Anchor World = new(AnchorKind.World);
    public override string ToString() => Kind == AnchorKind.Tracker ? $"Tracker {TrackerSerial}" : Kind.ToString();
}

public enum SourceKind { None, Window, Display, Panel }

/// <summary>Stable description of a capture source. HWNDs are never stored: windows are found again by
/// executable and title (see SourceResolver).</summary>
public sealed record SourceDescriptor(
    SourceKind Kind,
    string? ExecutablePath = null,
    string? ProcessName = null,
    string? TitleHint = null,
    string? WindowClass = null,
    string? DisplayDevice = null,        // \\.\DISPLAY1
    string? PanelId = null)              // built-in KineForge panel (wrist, keyboard, ...)
{
    public static readonly SourceDescriptor None = new(SourceKind.None);
    public string Describe() => Kind switch
    {
        SourceKind.Window => $"{ProcessName ?? "window"}: {TitleHint}",
        SourceKind.Display => DisplayDevice ?? "display",
        SourceKind.Panel => PanelId ?? "panel",
        _ => "no source",
    };
}

public sealed class SurfaceAppearance
{
    public float Opacity { get; set; } = 1f;          // 0.05..1 (fully transparent would hide it silently)
    public float Brightness { get; set; } = 1f;       // 0.1..2
    public float Curvature { get; set; }              // 0..1, OpenVR overlay curvature
    public bool KeepAspect { get; set; } = true;

    public void Clamp()
    {
        Opacity = Limits.Clamp(Opacity, 0.05f, 1f);
        Brightness = Limits.Clamp(Brightness, 0.1f, 2f);
        Curvature = Limits.Clamp(Curvature, 0f, 1f);
    }
}

public sealed class SurfaceCapture
{
    public int MaxFps { get; set; } = 30;             // interactive rate
    public int IdleFps { get; set; } = 10;            // when not pointed at
    public float ResolutionScale { get; set; } = 1f;  // 0.25..1
    public bool ShowCursor { get; set; } = true;

    public void Clamp()
    {
        MaxFps = Math.Clamp(MaxFps, 1, 90);
        IdleFps = Math.Clamp(IdleFps, 1, MaxFps);
        ResolutionScale = Limits.Clamp(ResolutionScale, 0.25f, 1f);
    }
}

public sealed class SurfaceBehavior
{
    public bool Pinned { get; set; }                  // stays visible outside edit mode
    public bool Locked { get; set; }                  // cannot be moved
    public bool Interactive { get; set; } = true;     // false = view-only, never sends input
    public bool GazeFade { get; set; }                // fade when not looked at
    public float GazeFadeAngleDeg { get; set; } = 35f;
}

/// <summary>One VR panel. Id is stable across sessions; the OpenVR handle is not stored.</summary>
public sealed class Surface
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = "Panel";
    public SourceDescriptor Source { get; set; } = SourceDescriptor.None;
    public Anchor Anchor { get; set; } = Anchor.World;
    /// <summary>Pose relative to the anchor (World: relative to the layout origin).</summary>
    [JsonIgnore] public Pose Local { get; set; } = new(new Vector3(0, 1.4f, -1.2f), Quaternion.Identity);
    public float[] LocalPosition { get => [Local.Position.X, Local.Position.Y, Local.Position.Z]; set => Local = Pose.Validated(new Vector3(value[0], value[1], value[2]), Local.Rotation); }
    public float[] LocalRotation { get => [Local.Rotation.X, Local.Rotation.Y, Local.Rotation.Z, Local.Rotation.W]; set => Local = Pose.Validated(Local.Position, new Quaternion(value[0], value[1], value[2], value[3])); }
    public float WidthMeters { get; set; } = 1.0f;
    public bool Visible { get; set; } = true;
    public SurfaceAppearance Appearance { get; set; } = new();
    public SurfaceCapture Capture { get; set; } = new();
    public SurfaceBehavior Behavior { get; set; } = new();

    public const float MinWidth = 0.05f, MaxWidth = 10f;

    public void Clamp()
    {
        WidthMeters = Limits.Clamp(WidthMeters, MinWidth, MaxWidth);
        Appearance.Clamp();
        Capture.Clamp();
        if (string.IsNullOrWhiteSpace(Name)) Name = "Panel";
        if (Name.Length > 64) Name = Name[..64];
    }

    /// <summary>A copy with a new Id, offset slightly so both are visible, and unlocked.</summary>
    public Surface Duplicate()
    {
        return new Surface
        {
            Name = Name + " (copy)", Source = Source, Anchor = Anchor, WidthMeters = WidthMeters, Visible = Visible,
            Local = new Pose(Local.Position + new Vector3(0.1f, -0.1f, 0.02f), Local.Rotation),
            Appearance = new SurfaceAppearance { Opacity = Appearance.Opacity, Brightness = Appearance.Brightness, Curvature = Appearance.Curvature, KeepAspect = Appearance.KeepAspect },
            Capture = new SurfaceCapture { MaxFps = Capture.MaxFps, IdleFps = Capture.IdleFps, ResolutionScale = Capture.ResolutionScale, ShowCursor = Capture.ShowCursor },
            Behavior = new SurfaceBehavior { Pinned = Behavior.Pinned, Locked = false, Interactive = Behavior.Interactive, GazeFade = Behavior.GazeFade, GazeFadeAngleDeg = Behavior.GazeFadeAngleDeg },
        };
    }
}

internal static class Limits
{
    public static float Clamp(float v, float min, float max) => float.IsFinite(v) ? Math.Clamp(v, min, max) : min;
}
