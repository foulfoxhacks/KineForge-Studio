// SPDX-License-Identifier: Apache-2.0
// INPUT-03, 06, 08: turns InputOwnership actions into SendInput calls. Only documented input; windows of a
// higher integrity level are refused explicitly (Windows would drop the input silently otherwise).
using System.Runtime.InteropServices;
using KineForge.Spatial.Core;
using KineForge.Spatial.Native;

namespace KineForge.Spatial.Input;

internal sealed class DesktopInput
{
    private static readonly int Size = Marshal.SizeOf<Win32.INPUT>();
    public string? LastError { get; private set; }
    public long Sent { get; private set; }

    /// <summary>Sends the actions to the window under the pointer. Returns false (sending nothing more)
    /// when the target is not <paramref name="expectedRoot"/> or is elevated.</summary>
    public bool Apply(IReadOnlyList<InputAction> actions, PixelRect virtualDesktop, IntPtr expectedRoot, bool targetElevated)
    {
        if (actions.Count == 0) return true;
        foreach (var a in actions)
        {
            switch (a)
            {
                case MoveTo m:
                {
                    if (targetElevated && actions.Any(x => x is ButtonDown or Wheel))
                    { LastError = "The window runs as administrator; KineForge cannot send input to it."; return false; }
                    var (x, y) = HitMapping.ToSendInputAbsolute(m.Point, virtualDesktop);
                    Send(Mouse(x, y, 0, Win32.MOUSEEVENTF_MOVE | Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK));
                    // Focus check (INPUT-04): the window under the point must be the surface's window.
                    if (expectedRoot != IntPtr.Zero)
                    {
                        var under = Win32.GetAncestor(Win32.WindowFromPoint(new Win32.POINT { X = m.Point.X, Y = m.Point.Y }), Win32.GA_ROOT);
                        if (under != expectedRoot && actions.Any(x2 => x2 is ButtonDown or Wheel))
                        { LastError = "Another window covers this point on the desktop; click not sent."; return false; }
                    }
                    break;
                }
                case ButtonDown d: Send(Mouse(0, 0, 0, d.Button switch { MouseButton.Right => Win32.MOUSEEVENTF_RIGHTDOWN, MouseButton.Middle => Win32.MOUSEEVENTF_MIDDLEDOWN, _ => Win32.MOUSEEVENTF_LEFTDOWN })); break;
                case ButtonUp u: Send(Mouse(0, 0, 0, u.Button switch { MouseButton.Right => Win32.MOUSEEVENTF_RIGHTUP, MouseButton.Middle => Win32.MOUSEEVENTF_MIDDLEUP, _ => Win32.MOUSEEVENTF_LEFTUP })); break;
                case Wheel w: Send(Mouse(0, 0, w.Delta, w.Horizontal ? Win32.MOUSEEVENTF_HWHEEL : Win32.MOUSEEVENTF_WHEEL)); break;
            }
        }
        LastError = null;
        return true;
    }

    /// <summary>Releases buttons no matter what (shutdown, focus loss). Never refused.</summary>
    public void ApplyReleases(IReadOnlyList<InputAction> ups)
    {
        foreach (var a in ups)
            if (a is ButtonUp u)
                Send(Mouse(0, 0, 0, u.Button switch { MouseButton.Right => Win32.MOUSEEVENTF_RIGHTUP, MouseButton.Middle => Win32.MOUSEEVENTF_MIDDLEUP, _ => Win32.MOUSEEVENTF_LEFTUP }));
    }

    /// <summary>Types text as Unicode key events (KB-02: surrogate pairs are sent as two units, which is
    /// what Windows expects). Used only after the user chose the destination.</summary>
    public void TypeText(string text)
    {
        var inputs = new List<Win32.INPUT>(text.Length * 2);
        foreach (char c in text)
        {
            if (c == '\n') { inputs.Add(Key(0x0D, 0, 0)); inputs.Add(Key(0x0D, 0, Win32.KEYEVENTF_KEYUP)); continue; }
            inputs.Add(Key(0, c, Win32.KEYEVENTF_UNICODE));
            inputs.Add(Key(0, c, Win32.KEYEVENTF_UNICODE | Win32.KEYEVENTF_KEYUP));
        }
        if (inputs.Count == 0) return;
        uint n = Win32.SendInput((uint)inputs.Count, inputs.ToArray(), Size);
        Sent += n;
        LastError = n == inputs.Count ? null : "SendInput was blocked (UIPI or secure desktop).";
    }

    public void KeyPress(ushort vk, bool down) => Send(Key(vk, 0, down ? 0u : Win32.KEYEVENTF_KEYUP));

    private void Send(Win32.INPUT input)
    {
        if (Win32.SendInput(1, [input], Size) != 1) LastError = "SendInput was blocked (UIPI or secure desktop).";
        else Sent++;
    }

    private static Win32.INPUT Mouse(int x, int y, int data, uint flags) =>
        new() { type = Win32.INPUT_MOUSE, u = new Win32.INPUTUNION { mi = new Win32.MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags } } };

    private static Win32.INPUT Key(ushort vk, ushort scan, uint flags) =>
        new() { type = Win32.INPUT_KEYBOARD, u = new Win32.INPUTUNION { ki = new Win32.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } } };
}
