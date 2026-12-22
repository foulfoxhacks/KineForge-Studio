// SPDX-License-Identifier: Apache-2.0
// INPUT-04, 05, 08: which controller owns the desktop pointer, which buttons are held, and releasing
// everything when anything goes wrong. The host turns the returned actions into SendInput calls.
namespace KineForge.Spatial.Core;

public enum Hand { Left, Right }

public enum MouseButton { Left, Right, Middle }

public abstract record InputAction;
public sealed record MoveTo(PixelPoint Point) : InputAction;
public sealed record ButtonDown(MouseButton Button) : InputAction;
public sealed record ButtonUp(MouseButton Button) : InputAction;
public sealed record Wheel(int Delta, bool Horizontal) : InputAction;

/// <summary>Why held input was released.</summary>
public enum ReleaseReason { Shutdown, DashboardOpened, ControllerLost, HeadsetLost, FocusChanged, SessionLocked, Timeout, SurfaceLeft, EmergencyHide }

public sealed class InputOwnership
{
    private readonly HashSet<MouseButton> _held = [];
    private double _lastActivity;

    /// <summary>Controller that currently drives the desktop pointer, or null.</summary>
    public Hand? Owner { get; private set; }
    public Guid? OwnerSurface { get; private set; }
    public IReadOnlyCollection<MouseButton> Held => _held;
    /// <summary>Buttons are released when nothing happened for this long (stuck-input guard).</summary>
    public double HoldTimeoutSeconds { get; set; } = 30;
    public ReleaseReason? LastRelease { get; private set; }

    /// <summary>A controller points at an interactive surface. The first hand to press takes ownership;
    /// the other hand can only hover until the owner releases (no competing pointer writes).</summary>
    public IReadOnlyList<InputAction> Pointer(Hand hand, Guid surface, PixelPoint? desktopPoint, bool triggerDown, bool interactive, double now)
    {
        var actions = new List<InputAction>();
        if (!interactive || desktopPoint is null)
        {
            if (Owner == hand) actions.AddRange(ReleaseAll(ReleaseReason.SurfaceLeft));
            return actions;
        }
        if (Owner is { } o && o != hand) return actions;           // other hand owns the pointer
        if (Owner == hand && OwnerSurface != surface && _held.Count > 0) return actions; // drag stays on its surface

        _lastActivity = now;
        actions.Add(new MoveTo(desktopPoint.Value));
        if (triggerDown && !_held.Contains(MouseButton.Left))
        {
            Owner = hand; OwnerSurface = surface;
            _held.Add(MouseButton.Left);
            actions.Add(new ButtonDown(MouseButton.Left));
        }
        else if (!triggerDown && _held.Remove(MouseButton.Left))
        {
            actions.Add(new ButtonUp(MouseButton.Left));
        }
        if (_held.Count == 0) { Owner = null; OwnerSurface = null; }
        return actions;
    }

    /// <summary>Right/middle click as a tap (down+up) from a separate button.</summary>
    public IReadOnlyList<InputAction> Tap(Hand hand, MouseButton button, double now)
    {
        if (Owner is { } o && o != hand) return [];
        _lastActivity = now;
        return [new ButtonDown(button), new ButtonUp(button)];
    }

    public IReadOnlyList<InputAction> Scroll(Hand hand, float axis, float speed, bool horizontal, double now, ref float accumulator)
    {
        if (Owner is { } o && o != hand) return [];
        _lastActivity = now;
        accumulator += axis * speed;
        int notches = (int)accumulator;
        if (notches == 0) return [];
        accumulator -= notches;
        return [new Wheel(notches * 120, horizontal)];
    }

    /// <summary>Releases every held button. Always safe to call; returns the Up actions to send.</summary>
    public IReadOnlyList<InputAction> ReleaseAll(ReleaseReason reason)
    {
        var ups = _held.Select(b => (InputAction)new ButtonUp(b)).ToList();
        _held.Clear();
        Owner = null; OwnerSurface = null;
        if (ups.Count > 0) LastRelease = reason;
        return ups;
    }

    /// <summary>Call every frame: releases input held longer than the timeout without activity.</summary>
    public IReadOnlyList<InputAction> Tick(double now) =>
        _held.Count > 0 && now - _lastActivity > HoldTimeoutSeconds ? ReleaseAll(ReleaseReason.Timeout) : [];
}
