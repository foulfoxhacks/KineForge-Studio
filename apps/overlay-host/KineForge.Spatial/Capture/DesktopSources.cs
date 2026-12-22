// SPDX-License-Identifier: Apache-2.0
// CAP-01, CAP-04: windows and displays the user can choose. Own windows are excluded.
using System.Diagnostics;
using KineForge.Spatial.Core;
using KineForge.Spatial.Native;

namespace KineForge.Spatial.Capture;

internal static class DesktopSources
{
    private static readonly int OwnPid = Environment.ProcessId;
    private static readonly int OwnIntegrity = Win32.IntegrityLevel(Win32.GetCurrentProcess()) ?? 0x2000;

    public static List<LiveSource> Enumerate(bool includeMinimized = true)
    {
        var list = new List<LiveSource>();
        list.AddRange(Displays());
        var pathCache = new Dictionary<uint, (string? path, bool elevated)>();
        Win32.EnumWindows((hwnd, _) =>
        {
            if (!IsCandidate(hwnd)) return true;
            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == OwnPid) return true;
            bool minimized = Win32.IsIconic(hwnd);
            if (minimized && !includeMinimized) return true;
            if (!pathCache.TryGetValue(pid, out var info))
            {
                var path = Win32.ProcessPath(pid);
                int? il = Win32.ProcessIntegrityLevel(pid);
                // A process we cannot even query is very likely elevated or protected.
                info = (path, il is null ? path is null : il > OwnIntegrity);
                pathCache[pid] = info;
            }
            var r = Win32.FrameBounds(hwnd) ?? default;
            list.Add(new LiveSource(SourceKind.Window, hwnd, Win32.WindowText(hwnd),
                info.path is null ? null : Path.GetFileNameWithoutExtension(info.path), info.path, Win32.ClassName(hwnd), null,
                new PixelRect(r.Left, r.Top, r.Width, r.Height), minimized, info.elevated));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static List<LiveSource> Displays()
    {
        var list = new List<LiveSource>();
        int n = 0;
        Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref Win32.RECT _, IntPtr _) =>
        {
            var mi = new Win32.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFOEX>() };
            if (Win32.GetMonitorInfoW(h, ref mi))
            {
                n++;
                bool primary = (mi.dwFlags & 1) != 0;
                var r = mi.rcMonitor;
                list.Add(new LiveSource(SourceKind.Display, h, $"Display {n}{(primary ? " (primary)" : "")} {r.Width}×{r.Height}", null, null, null,
                    mi.szDevice, new PixelRect(r.Left, r.Top, r.Width, r.Height), false, false));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Top-level, visible, not cloaked, not a tool window, has a title (like Alt+Tab).</summary>
    /// <summary>True when the process runs above our integrity level (or cannot be queried at all).</summary>
    public static bool IsElevatedProcess(uint pid)
    {
        int? il = Win32.ProcessIntegrityLevel(pid);
        return il is null ? Win32.ProcessPath(pid) is null : il > OwnIntegrity;
    }

    private static bool IsCandidate(IntPtr hwnd)
    {
        if (!Win32.IsWindowVisible(hwnd) || Win32.IsCloaked(hwnd)) return false;
        if (Win32.GetWindow(hwnd, Win32.GW_OWNER) != IntPtr.Zero) return false;
        long ex = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE).ToInt64();
        if ((ex & Win32.WS_EX_TOOLWINDOW) != 0) return false;
        if (Win32.GetWindowTextLengthW(hwnd) == 0) return false;
        var cls = Win32.ClassName(hwnd);
        return cls is not ("Progman" or "WorkerW" or "Shell_TrayWnd");
    }

    public static PixelRect VirtualDesktop() => new(
        Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN), Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN),
        Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN), Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN));

    /// <summary>Current desktop rectangle of a source, or null when it is gone.</summary>
    public static PixelRect? CurrentBounds(LiveSource s)
    {
        if (s.Kind == SourceKind.Window)
        {
            if (!Win32.IsWindow((IntPtr)s.Handle)) return null;
            var r = Win32.FrameBounds((IntPtr)s.Handle);
            return r is { } b ? new PixelRect(b.Left, b.Top, b.Width, b.Height) : null;
        }
        var mi = new Win32.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFOEX>() };
        return Win32.GetMonitorInfoW((IntPtr)s.Handle, ref mi) ? new PixelRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Width, mi.rcMonitor.Height) : null;
    }

    public static bool ProcessRunning(string name) => Process.GetProcessesByName(name).Length > 0;
}
