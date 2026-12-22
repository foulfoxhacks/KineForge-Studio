// SPDX-License-Identifier: Apache-2.0
using System.Numerics;
using KineForge.Spatial.Core;
using Xunit;

namespace KineForge.Spatial.Tests;

file sealed class Anchors(Dictionary<AnchorKind, Pose> poses) : IAnchorPoses
{
    public Pose? Get(Anchor a) => poses.TryGetValue(a.Kind, out var p) ? p : null;
}

public class PoseTests
{
    private static void Near(Vector3 a, Vector3 b, float eps = 1e-4f) => Assert.True(Vector3.Distance(a, b) < eps, $"{a} != {b}");

    [Fact]
    public void Matrix34RoundTripAndOpenVrLayout()
    {
        var p = new Pose(new Vector3(1, 2, 3), Quaternion.CreateFromYawPitchRoll(0.3f, -0.2f, 0.1f));
        var m = p.ToMatrix34();
        Assert.Equal(1, m[3]); Assert.Equal(2, m[7]); Assert.Equal(3, m[11]);   // translation is column 3
        var q = Pose.FromMatrix34(m);
        Near(q.Position, p.Position);
        Near(q.TransformPoint(Vector3.UnitX), p.TransformPoint(Vector3.UnitX));
        // Column-vector rotation: matrix * (1,0,0) equals the rotated X axis.
        var x = Vector3.Transform(Vector3.UnitX, p.Rotation);
        Near(new Vector3(m[0], m[4], m[8]), x);
    }

    [Fact]
    public void InverseComposesToIdentity()
    {
        var p = new Pose(new Vector3(0.5f, 1.6f, -2), Quaternion.CreateFromYawPitchRoll(1.2f, 0.4f, -0.3f));
        var id = p * p.Inverse();
        Near(id.Position, Vector3.Zero);
        Assert.True(MathF.Abs(MathF.Abs(id.Rotation.W) - 1) < 1e-4f);
    }

    [Fact]
    public void YawOnlyRemovesPitchAndRoll()
    {
        var p = new Pose(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(0.7f, 0.5f, 0.3f));
        var y = p.YawOnly();
        Assert.True(MathF.Abs(y.Forward.Y) < 1e-4f);
        Near(Vector3.Normalize(new Vector3(p.Forward.X, 0, p.Forward.Z)), y.Forward, 1e-3f);
    }

    [Fact]
    public void ValidatedRejectsNonFinite()
    {
        Assert.Throws<ArgumentException>(() => Pose.Validated(new Vector3(float.NaN, 0, 0), Quaternion.Identity));
        Assert.Throws<ArgumentException>(() => Pose.Validated(Vector3.Zero, new Quaternion(0, 0, 0, 0)));
        var p = Pose.Validated(Vector3.Zero, new Quaternion(0, 0, 0, 2));
        Assert.True(p.IsFinite);
    }
}

public class LayoutTests
{
    private static void Near(Vector3 a, Vector3 b, float eps = 1e-4f) => Assert.True(Vector3.Distance(a, b) < eps, $"{a} != {b}");

    [Fact]
    public void ChangingAnchorKeepsWorldPose()
    {
        var hand = new Pose(new Vector3(0.3f, 1.1f, -0.4f), Quaternion.CreateFromYawPitchRoll(0.4f, 0.8f, 0.1f));
        var anchors = new Anchors(new() { [AnchorKind.RightHand] = hand, [AnchorKind.Head] = new Pose(new Vector3(0, 1.7f, 0), Quaternion.Identity) });
        var origin = new Pose(new Vector3(1, 0, 1), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f));
        var s = new Surface { Local = new Pose(new Vector3(0, 1.4f, -1), Quaternion.Identity) };
        var before = Layout.WorldPose(s, origin, anchors)!.Value;

        Assert.True(Layout.ChangeAnchor(s, new Anchor(AnchorKind.RightHand), origin, anchors));
        Near(Layout.WorldPose(s, origin, anchors)!.Value.Position, before.Position);
        Near(Layout.WorldPose(s, origin, anchors)!.Value.Forward, before.Forward);

        Assert.True(Layout.ChangeAnchor(s, Anchor.World, origin, anchors));
        Near(s.Local.Position, new Vector3(0, 1.4f, -1));
    }

    [Fact]
    public void ChangingToUntrackedAnchorChangesNothing()
    {
        var anchors = new Anchors(new());
        var s = new Surface();
        var local = s.Local;
        Assert.False(Layout.ChangeAnchor(s, new Anchor(AnchorKind.LeftHand), Pose.Identity, anchors));
        Assert.Equal(AnchorKind.World, s.Anchor.Kind);
        Assert.Equal(local, s.Local);
    }

    [Fact]
    public void UntrackedAnchorHasNoWorldPose()
    {
        var s = new Surface { Anchor = new Anchor(AnchorKind.LeftHand) };
        Assert.Null(Layout.WorldPose(s, Pose.Identity, new Anchors(new())));
    }

    [Fact]
    public void RecenterKeepsHeightsAndUsesHeading()
    {
        var hmd = new Pose(new Vector3(2, 1.2f, -3), Quaternion.CreateFromYawPitchRoll(MathF.PI / 2, -0.6f, 0));
        var origin = Layout.RecenterOrigin(hmd);
        Assert.Equal(0, origin.Position.Y);
        var s = new Surface { Local = new Pose(new Vector3(0, 1.4f, -1), Quaternion.Identity) };
        var w = Layout.WorldPose(s, origin, new Anchors(new()))!.Value;
        Assert.Equal(1.4f, w.Position.Y, 4);
        // In front of the user, at 1 m horizontally.
        var toPanel = w.Position - new Vector3(hmd.Position.X, w.Position.Y, hmd.Position.Z);
        Assert.Equal(1f, toPanel.Length(), 3);
        Assert.True(Vector3.Dot(Vector3.Normalize(toPanel), hmd.YawOnly().Forward) > 0.999f);
    }

    [Fact]
    public void GrabFollowsControllerRigidly()
    {
        var c0 = new Pose(new Vector3(0, 1, 0), Quaternion.Identity);
        var s0 = new Pose(new Vector3(0, 1.2f, -0.5f), Quaternion.Identity);
        var grab = new GrabManipulation(c0, s0);
        var c1 = new Pose(new Vector3(1, 1, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI));
        var s1 = grab.Update(c1);
        Near(s1.Position, new Vector3(1, 1.2f, 0.5f));
    }

    [Fact]
    public void TwoHandsScaleAndMove()
    {
        var m = new TwoHandManipulation(new Vector3(-0.2f, 1, -0.5f), new Vector3(0.2f, 1, -0.5f), new Pose(new Vector3(0, 1.2f, -1), Quaternion.Identity), 1f);
        var (pose, width) = m.Update(new Vector3(-0.4f, 1, -0.5f), new Vector3(0.4f, 1, -0.5f));
        Assert.Equal(2f, width, 3);
        Assert.Equal(1.4f, pose.Position.Y, 3);         // offset from the hands doubles too
        var (_, clamped) = m.Update(new Vector3(-100, 1, 0), new Vector3(100, 1, 0));
        Assert.Equal(Surface.MaxWidth, clamped);
    }

    [Fact]
    public void SnapAlignsToGridAndAngles()
    {
        var p = Snap.Apply(new Pose(new Vector3(0.12f, 1.38f, -1.03f), Quaternion.CreateFromYawPitchRoll(0.27f, 0.05f, 0.1f)), 0.05f, 15);
        Assert.Equal(0.10f, p.Position.X, 4);
        Assert.Equal(1.40f, p.Position.Y, 4);
        var f = p.Forward;
        Assert.True(MathF.Abs(f.Y) < 1e-4f);
        Assert.Equal(15f, MathF.Atan2(-f.X, -f.Z) * 180 / MathF.PI, 2);
    }

    [Fact]
    public void GazeFaderDoesNotFlicker()
    {
        var g = new GazeFader { DwellSeconds = 0.25, FadeSeconds = 0.1 };
        double t = 0;
        int changes = 0; bool lastHidden = false;
        // Angle oscillates right at the threshold: hysteresis must keep it visible.
        for (int i = 0; i < 200; i++, t += 0.011)
        {
            float a = g.Update(35 + (i % 2 == 0 ? 2 : -2), 35, t, 0.011);
            bool hidden = a < 0.5f;
            if (hidden != lastHidden) { changes++; lastHidden = hidden; }
        }
        Assert.Equal(0, changes);
        for (int i = 0; i < 100; i++, t += 0.011) g.Update(80, 35, t, 0.011);
        Assert.Equal(0f, g.Update(80, 35, t, 0.011));
    }
}

public class HitMappingTests
{
    [Fact]
    public void BottomOriginUvMapsToTopLeftDesktopPixel()
    {
        var crop = new PixelRect(0, 0, 1920, 1080);
        var desk = new PixelRect(-1920, 0, 1920, 1080);      // monitor left of the primary
        Assert.Equal(new PixelPoint(-1920, 0), HitMapping.ToDesktop(0, 1, true, crop, 1920, 1080, desk));
        Assert.Equal(new PixelPoint(-1, 1079), HitMapping.ToDesktop(1, 0, true, crop, 1920, 1080, desk));
        Assert.Equal(new PixelPoint(-960, 540), HitMapping.ToDesktop(0.5f, 0.5f, true, crop, 1920, 1080, desk));
    }

    [Fact]
    public void CropAndResizedSourceAreRespected()
    {
        var crop = new PixelRect(100, 50, 800, 600);
        // Window grew to twice the size since the frame was captured.
        var desk = new PixelRect(500, 200, 2000, 1400);
        var p = HitMapping.ToDesktop(0.5f, 0.5f, false, crop, 1000, 700, desk)!.Value;
        Assert.Equal(500 + (int)((100 + 400) * 2.0), p.X);
        Assert.Equal(200 + (int)((50 + 300) * 2.0), p.Y);
    }

    [Theory]
    [InlineData(-0.01f, 0.5f)]
    [InlineData(0.5f, 1.01f)]
    [InlineData(float.NaN, 0.5f)]
    public void OutsideOrInvalidHitsAreIgnored(float u, float v) =>
        Assert.Null(HitMapping.ToDesktop(u, v, true, new PixelRect(0, 0, 10, 10), 10, 10, new PixelRect(0, 0, 10, 10)));

    [Fact]
    public void SendInputAbsoluteCoversVirtualDesktop()
    {
        var vd = new PixelRect(-1920, -200, 3840, 1280);
        Assert.Equal((0, 0), HitMapping.ToSendInputAbsolute(new PixelPoint(-1920, -200), vd));
        Assert.Equal((65535, 65535), HitMapping.ToSendInputAbsolute(new PixelPoint(1919, 1079), vd));
    }

    [Fact]
    public void HeightFollowsAspect() => Assert.Equal(0.5625f, HitMapping.HeightFor(1f, new PixelRect(0, 0, 1920, 1080)), 4);
}

public class InputOwnershipTests
{
    private static readonly PixelPoint P = new(10, 10);

    [Fact]
    public void FirstPressingHandOwnsPointer()
    {
        var o = new InputOwnership();
        var s = Guid.NewGuid();
        var a = o.Pointer(Hand.Right, s, P, true, true, 0);
        Assert.Contains(a, x => x is ButtonDown);
        Assert.Equal(Hand.Right, o.Owner);
        Assert.Empty(o.Pointer(Hand.Left, s, P, true, true, 0.1));        // other hand cannot interfere
        var up = o.Pointer(Hand.Right, s, P, false, true, 0.2);
        Assert.Contains(up, x => x is ButtonUp);
        Assert.Null(o.Owner);
        Assert.Contains(o.Pointer(Hand.Left, s, P, true, true, 0.3), x => x is ButtonDown);
    }

    [Fact]
    public void ViewOnlySurfaceNeverSendsInput()
    {
        var o = new InputOwnership();
        Assert.Empty(o.Pointer(Hand.Right, Guid.NewGuid(), P, true, interactive: false, 0));
    }

    [Theory]
    [InlineData(ReleaseReason.DashboardOpened)]
    [InlineData(ReleaseReason.ControllerLost)]
    [InlineData(ReleaseReason.Shutdown)]
    public void ReleaseAllSendsUpsOnce(ReleaseReason reason)
    {
        var o = new InputOwnership();
        o.Pointer(Hand.Right, Guid.NewGuid(), P, true, true, 0);
        var ups = o.ReleaseAll(reason);
        Assert.Single(ups);
        Assert.Equal(reason, o.LastRelease);
        Assert.Empty(o.ReleaseAll(reason));
        Assert.Empty(o.Held);
    }

    [Fact]
    public void LeavingSurfaceWhileDraggingReleases()
    {
        var o = new InputOwnership();
        var s = Guid.NewGuid();
        o.Pointer(Hand.Right, s, P, true, true, 0);
        var a = o.Pointer(Hand.Right, s, null, true, true, 0.1);
        Assert.Contains(a, x => x is ButtonUp);
    }

    [Fact]
    public void StuckInputTimesOut()
    {
        var o = new InputOwnership { HoldTimeoutSeconds = 5 };
        o.Pointer(Hand.Right, Guid.NewGuid(), P, true, true, 0);
        Assert.Empty(o.Tick(4));
        Assert.Single(o.Tick(6));
        Assert.Equal(ReleaseReason.Timeout, o.LastRelease);
    }

    [Fact]
    public void ScrollAccumulatesToNotches()
    {
        var o = new InputOwnership();
        float acc = 0;
        Assert.Empty(o.Scroll(Hand.Right, 0.3f, 1, false, 0, ref acc));
        Assert.Empty(o.Scroll(Hand.Right, 0.3f, 1, false, 0, ref acc));
        var w = Assert.Single(o.Scroll(Hand.Right, 0.5f, 1, false, 0, ref acc));
        Assert.Equal(120, ((Wheel)w).Delta);
    }
}

public class WorkspaceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kf-ws-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static Workspace Sample() => new()
    {
        Name = "Streaming setup",
        Surfaces =
        [
            new Surface { Name = "OBS", Source = new SourceDescriptor(SourceKind.Window, @"C:\obs\obs64.exe", "obs64", "OBS 31 - Profile: Main"), WidthMeters = 1.2f },
            new Surface { Name = "Wrist", Anchor = new Anchor(AnchorKind.LeftHand), Source = new SourceDescriptor(SourceKind.Panel, PanelId: "wrist") },
        ],
    };

    [Fact]
    public void SaveLoadRoundTrip()
    {
        var store = new WorkspaceStore(_dir);
        var w = Sample();
        w.Surfaces[0].Local = new Pose(new Vector3(0.2f, 1.3f, -0.9f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f));
        store.Save(w);
        var back = store.Load("streaming-setup", out var problem)!;
        Assert.Null(problem);
        Assert.Equal(2, back.Surfaces.Count);
        Assert.Equal(w.Surfaces[0].Id, back.Surfaces[0].Id);
        Assert.Equal(AnchorKind.LeftHand, back.Surfaces[1].Anchor.Kind);
        Assert.True(Vector3.Distance(back.Surfaces[0].Local.Position, new Vector3(0.2f, 1.3f, -0.9f)) < 1e-5f);
        Assert.Equal("obs64", back.Surfaces[0].Source.ProcessName);
    }

    [Fact]
    public void CorruptFileFallsBackToLastKnownGood()
    {
        var store = new WorkspaceStore(_dir);
        var w = Sample();
        store.Save(w);
        w.Name = "Streaming setup";
        store.Save(w);                                       // second save creates the .bak
        File.WriteAllText(Path.Combine(_dir, "streaming-setup.kfworkspace.json"), "{ not json");
        var back = store.Load("streaming-setup", out var problem);
        Assert.NotNull(back);
        Assert.Contains("restored", problem);
    }

    [Theory]
    [InlineData("{\"schemaVersion\":99,\"name\":\"x\",\"surfaces\":[]}", "newer")]
    [InlineData("{\"schemaVersion\":1,\"name\":\"\",\"surfaces\":[]}", "name")]
    [InlineData("{\"schemaVersion\":1,\"name\":\"x\",\"surfaces\":[{\"localPosition\":[0,1,\"NaN\"]}]}", "valid")]
    public void InvalidImportsAreRejected(string json, string expected)
    {
        var e = Assert.Throws<InvalidDataException>(() => WorkspaceStore.Parse(json));
        Assert.Contains(expected, e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValuesAreClampedOnLoad()
    {
        var w = WorkspaceStore.Parse("{\"schemaVersion\":1,\"name\":\"x\",\"surfaces\":[{\"widthMeters\":500,\"appearance\":{\"opacity\":0}}]}");
        Assert.Equal(Surface.MaxWidth, w.Surfaces[0].WidthMeters);
        Assert.Equal(0.05f, w.Surfaces[0].Appearance.Opacity);
    }

    [Fact]
    public void ExportStripsTitlesAndTrackerSerials()
    {
        var w = Sample();
        w.Surfaces[1].Anchor = new Anchor(AnchorKind.Tracker, "LHR-12345678");
        var e = WorkspaceStore.ForExport(w, keepTitles: false);
        Assert.Null(e.Surfaces[0].Source.TitleHint);
        Assert.Equal(AnchorKind.World, e.Surfaces[1].Anchor.Kind);
        Assert.DoesNotContain("LHR-", WorkspaceStore.Serialize(e));
    }
}

public class SourceResolverTests
{
    private static LiveSource Win(string exe, string title, long h = 1, bool min = false) =>
        new(SourceKind.Window, h, title, Path.GetFileNameWithoutExtension(exe), exe, "Cls", null, new PixelRect(0, 0, 100, 100), min, false);

    [Fact]
    public void FindsWindowByExecutableAndTitle()
    {
        var d = new SourceDescriptor(SourceKind.Window, @"C:\a\code.exe", "code", "main.cs - Project");
        var r = SourceResolver.Resolve(d, [Win(@"C:\a\code.exe", "other.cs - Project", 1), Win(@"C:\a\code.exe", "main.cs - Project", 2), Win(@"C:\b\notepad.exe", "main.cs - Project", 3)]);
        Assert.Equal(ResolveOutcome.Found, r.Outcome);
        Assert.Equal(2, r.Source!.Handle);
    }

    [Fact]
    public void SameTitleInDifferentAppIsNotAMatch()
    {
        var d = new SourceDescriptor(SourceKind.Window, @"C:\a\code.exe", "code", "Notes");
        Assert.Equal(ResolveOutcome.Missing, SourceResolver.Resolve(d, [Win(@"C:\b\notepad.exe", "Notes")]).Outcome);
    }

    [Fact]
    public void EqualCandidatesNeedUserChoice()
    {
        var d = new SourceDescriptor(SourceKind.Window, @"C:\a\app.exe", "app", "Untitled");
        var r = SourceResolver.Resolve(d, [Win(@"C:\a\app.exe", "Doc A", 1), Win(@"C:\a\app.exe", "Doc B", 2)]);
        Assert.Equal(ResolveOutcome.Ambiguous, r.Outcome);
        Assert.Equal(2, r.Candidates.Count);
    }

    [Fact]
    public void DisplaysMatchByDeviceName()
    {
        var mon = new LiveSource(SourceKind.Display, 9, "Display 2", null, null, null, @"\\.\DISPLAY2", new PixelRect(-1920, 0, 1920, 1080), false, false);
        var r = SourceResolver.Resolve(new SourceDescriptor(SourceKind.Display, DisplayDevice: @"\\.\display2"), [mon]);
        Assert.Equal(ResolveOutcome.Found, r.Outcome);
    }
}

public class PacingTests
{
    [Fact]
    public void HiddenSourcesAcceptNoFramesAndRatesFollowActivity()
    {
        var policy = new SurfaceCapture { MaxFps = 60, IdleFps = 10 };
        var p = new FramePacer { Activity = SourceActivity.Hidden };
        Assert.False(p.Accept(0, policy));
        p.Activity = SourceActivity.Idle;
        int accepted = 0;
        for (double t = 0; t < 1; t += 1 / 144.0) if (p.Accept(t, policy)) accepted++;
        Assert.InRange(accepted, 9, 11);
        p.Activity = SourceActivity.Interactive;
        accepted = 0;
        for (double t = 1; t < 2; t += 1 / 144.0) if (p.Accept(t, policy)) accepted++;
        Assert.InRange(accepted, 48, 61);
    }

    [Fact]
    public void PercentilesAndBudget()
    {
        var s = new RollingStats(100);
        for (int i = 1; i <= 100; i++) s.Add(i);
        Assert.Equal(50, s.Percentile(50)!.Value, 0);
        Assert.Equal(95, s.Percentile(95)!.Value, 0);
        Assert.Null(new RollingStats().Percentile(50));
        Assert.Equal(1920L * 1080 * 4, TextureBudget.Bytes(1920, 1080));
    }
}
