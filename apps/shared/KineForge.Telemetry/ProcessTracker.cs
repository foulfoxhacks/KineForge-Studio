// SPDX-License-Identifier: Apache-2.0
// Tracks the KineForge processes (found by executable name) and the pids the host asked to watch.
// Discovery (every 2 s, and at once after Watch) lists pids with EnumProcesses (~0.2 ms) and resolves the
// image name only of pids it has not seen before (QueryFullProcessImageName); the name cache is dropped
// for pids that disappear and rebuilt every 60 s. A Toolhelp snapshot was measured at 17-23 ms CPU per
// call on the target PC with ~425 processes, so it is not used.
// Per-sample reads use handles kept open (GetProcessTimes, GetProcessMemoryInfo): two syscalls per
// tracked process. A kept handle also pins the process object, so a reused pid is never mistaken for it.
using System.Diagnostics;
using KineForge.Telemetry.Native;

namespace KineForge.Telemetry;

internal sealed unsafe class ProcessTracker : IDisposable
{
    public static readonly string[] KineForgeNames =
        ["KineForge", "KineForge.Engine", "KineForge.Vision", "KineForge.Presence", "KineForge.Spatial"];

    internal sealed class Entry
    {
        public required int Pid { get; init; }
        public required string Name { get; init; }
        public bool Watched;
        public bool KineForge;
        public nint Handle;            // 0 when OpenProcess was denied
        public uint OpenError;
        public long LastCpu100ns = -1;
        public long LastWallTicks;
        public bool Seen;              // seen in the latest discovery pass
    }

    private readonly Dictionary<int, Entry> _entries = new();
    private readonly HashSet<int> _watched = new();
    private readonly object _watchLock = new();
    private bool _watchDirty;
    private long _lastDiscoveryTicks;
    private readonly int _processorCount = Environment.ProcessorCount;
    private static readonly long DiscoveryIntervalTicks = Stopwatch.Frequency * 2;
    private static readonly long NameCacheLifetimeTicks = Stopwatch.Frequency * 60;
    private uint[] _pids = new uint[1024];
    private readonly Dictionary<int, string?> _nameCache = new();
    private readonly HashSet<int> _present = new();
    private long _lastNameCacheReset;

    public string? DiscoveryError { get; private set; }
    public int OpenFailures { get; private set; }

    public void Watch(int pid)
    {
        if (pid <= 0) return;
        lock (_watchLock)
        {
            if (_watched.Add(pid)) _watchDirty = true;
        }
    }

    /// <summary>Refreshes the process list when due, then samples each tracked process.</summary>
    public void Sample(List<Spatial.Contracts.ProcessUsage> output, GpuCounterAggregator? gpu, long timestamp)
    {
        long now = Stopwatch.GetTimestamp();
        bool dirty;
        lock (_watchLock) { dirty = _watchDirty; _watchDirty = false; }
        if (dirty || _lastDiscoveryTicks == 0 || now - _lastDiscoveryTicks >= DiscoveryIntervalTicks)
        {
            Discover();
            _lastDiscoveryTicks = now;
        }

        OpenFailures = 0;
        List<int>? exited = null;
        foreach (var e in _entries.Values)
        {
            Spatial.Contracts.Measured<double> cpu = default;
            Spatial.Contracts.Measured<long> ws = default;
            if (e.Handle != 0)
            {
                if (Win32.GetExitCodeProcess(e.Handle, out uint code) && code != Win32.STILL_ACTIVE)
                {
                    (exited ??= new()).Add(e.Pid);
                    continue;
                }
                long wall = Stopwatch.GetTimestamp();
                if (Win32.GetProcessTimes(e.Handle, out _, out _, out long k, out long u))
                {
                    long cpuNow = k + u;
                    if (e.LastCpu100ns >= 0)
                    {
                        long wall100ns = (long)((wall - e.LastWallTicks) * (10_000_000.0 / Stopwatch.Frequency));
                        var pct = CpuMath.ProcessPercent(cpuNow - e.LastCpu100ns, wall100ns, _processorCount);
                        if (pct is { } p) cpu = new(p, timestamp);
                    }
                    e.LastCpu100ns = cpuNow;
                    e.LastWallTicks = wall;
                }
                Win32.PROCESS_MEMORY_COUNTERS pmc;
                pmc.cb = (uint)sizeof(Win32.PROCESS_MEMORY_COUNTERS);
                if (Win32.K32GetProcessMemoryInfo(e.Handle, &pmc, pmc.cb))
                    ws = new((long)pmc.WorkingSetSize, timestamp);
            }
            else
            {
                OpenFailures++;
            }

            Spatial.Contracts.Measured<long> gpuMem = default;
            if (gpu is { ProcessMemoryValid: true } && gpu.ProcessDedicated(e.Pid) is { } g) gpuMem = new(g, timestamp);

            output.Add(new Spatial.Contracts.ProcessUsage(e.Pid, e.Name, cpu, ws, gpuMem));
        }

        if (exited is not null)
            foreach (int pid in exited) Remove(pid, unwatch: true);

        // Stable order: KineForge processes by name, then watched ones by pid.
        output.Sort(static (a, b) =>
        {
            int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : a.ProcessId.CompareTo(b.ProcessId);
        });
    }

    private void Discover()
    {
        int[] watched;
        lock (_watchLock) watched = _watched.Count == 0 ? [] : [.. _watched];

        long now = Stopwatch.GetTimestamp();
        if (now - _lastNameCacheReset >= NameCacheLifetimeTicks)
        {
            _nameCache.Clear();
            _lastNameCacheReset = now;
        }

        int count = EnumPids();
        if (count < 0) return; // DiscoveryError set; keep what we have
        DiscoveryError = null;

        foreach (var e in _entries.Values) e.Seen = false;
        _present.Clear();
        for (int i = 0; i < count; i++)
        {
            int pid = (int)_pids[i];
            if (pid == 0) continue;
            _present.Add(pid);
            if (!_nameCache.TryGetValue(pid, out string? name))
            {
                name = ResolveImageName(pid);
                _nameCache[pid] = name;
            }
            bool kf = name is not null && IsKineForge(name);
            bool w = Array.IndexOf(watched, pid) >= 0;
            if (!kf && !w) continue;

            if (_entries.TryGetValue(pid, out var existing))
            {
                existing.Seen = true;
                existing.Watched = w;
                existing.KineForge = kf;
                continue;
            }
            var entry = new Entry { Pid = pid, Name = name ?? "", Watched = w, KineForge = kf, Seen = true };
            Open(entry);
            _entries[pid] = entry;
        }

        // Forget names of pids that are gone, so a reused pid is resolved again.
        List<int>? stale = null;
        foreach (int pid in _nameCache.Keys)
            if (!_present.Contains(pid)) (stale ??= new()).Add(pid);
        if (stale is not null)
            foreach (int pid in stale) _nameCache.Remove(pid);

        List<int>? gone = null;
        foreach (var e in _entries.Values)
            if (!e.Seen) (gone ??= new()).Add(e.Pid);
        if (gone is not null)
            foreach (int pid in gone) Remove(pid, unwatch: true);

        // Watched pids that are not running are dropped: a later process may reuse the number.
        lock (_watchLock)
            _watched.RemoveWhere(pid => !_entries.ContainsKey(pid));
    }

    /// <summary>Fills _pids; returns the count, or -1 on failure.</summary>
    private int EnumPids()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            uint cb = (uint)(_pids.Length * sizeof(uint));
            uint got;
            bool ok;
            fixed (uint* p = _pids) ok = Win32.K32EnumProcesses(p, cb, out got);
            if (!ok)
            {
                DiscoveryError = $"EnumProcesses failed (error {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()})";
                return -1;
            }
            if (got < cb) return (int)(got / sizeof(uint));
            _pids = new uint[_pids.Length * 2]; // buffer was full: there may be more
        }
        DiscoveryError = "EnumProcesses: too many processes";
        return -1;
    }

    /// <summary>The executable name without ".exe", or null when the process cannot be opened.</summary>
    internal static string? ResolveImageName(int pid)
    {
        nint h = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return null;
        try
        {
            char* buf = stackalloc char[1024];
            uint size = 1024;
            if (!Win32.QueryFullProcessImageNameW(h, 0, buf, ref size)) return null;
            var path = new ReadOnlySpan<char>(buf, (int)size);
            int slash = path.LastIndexOfAny('\\', '/');
            return StripExe(path[(slash + 1)..]).ToString();
        }
        finally
        {
            Win32.CloseHandle(h);
        }
    }

    private static void Open(Entry e)
    {
        e.Handle = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION | Win32.PROCESS_VM_READ, false, (uint)e.Pid);
        if (e.Handle == 0)
            e.Handle = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)e.Pid);
        if (e.Handle == 0)
        {
            e.OpenError = (uint)System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            return;
        }
        // Prime the CPU baseline so the first sample after discovery already has a value.
        if (Win32.GetProcessTimes(e.Handle, out _, out _, out long k, out long u))
        {
            e.LastCpu100ns = k + u;
            e.LastWallTicks = Stopwatch.GetTimestamp();
        }
    }

    private void Remove(int pid, bool unwatch)
    {
        if (_entries.Remove(pid, out var e) && e.Handle != 0) Win32.CloseHandle(e.Handle);
        if (unwatch) lock (_watchLock) _watched.Remove(pid);
    }

    internal static bool IsKineForge(ReadOnlySpan<char> exe)
    {
        var name = StripExe(exe);
        foreach (var n in KineForgeNames)
            if (name.Equals(n, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static ReadOnlySpan<char> StripExe(ReadOnlySpan<char> exe) =>
        exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;

    /// <summary>Closes all process handles. Watched pids are kept for the next start.</summary>
    public void Dispose()
    {
        foreach (var e in _entries.Values)
            if (e.Handle != 0) Win32.CloseHandle(e.Handle);
        _entries.Clear();
        _nameCache.Clear();
        _lastDiscoveryTicks = 0;
    }
}
