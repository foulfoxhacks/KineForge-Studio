// SPDX-License-Identifier: Apache-2.0
// KineForge Spatial system telemetry (PERF-01, PERF-03 data side, PERF-05 inputs, PERF-06).
// One background thread samples at SampleRateHz while the module is started; nothing runs otherwise.
// Every value is Measured<T>: Unknown (null) when it was not measured, never 0. See docs/spatial/telemetry.md.
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using KineForge.Spatial.Contracts;
using KineForge.Telemetry.Native;

namespace KineForge.Telemetry;

public sealed class SystemTelemetry : ISystemTelemetry
{
    public const double MinRateHz = 0.2;
    public const double MaxRateHz = 10.0;
    public const double DefaultRateHz = 1.0;

    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ProcessTracker _processes = new();
    private readonly GpuCounterAggregator _gpuAgg = new();
    private readonly List<GpuUsage> _gpuScratch = new();
    private readonly List<ProcessUsage> _procScratch = new();
    private readonly Dictionary<string, Capability> _capScratch = new(StringComparer.Ordinal);

    private Thread? _thread;
    private volatile bool _stopping;
    private double _rateHz = DefaultRateHz;
    private Capability _capability = Capability.Unavailable("Not started");
    private IReadOnlyDictionary<string, Capability> _capabilities = EmptyCaps;
    private volatile SystemSnapshot? _latest;

    // Sources, owned by the sampler while started.
    private PdhWildcardQuery? _pdh;
    private DxgiAdapterSet? _dxgi;
    private long _lastIdle = -1, _lastKernel, _lastUser;

    // Overhead accounting (written by the sampler thread only).
    private long _samples;
    private double _lastSampleMs, _maxSampleMs, _totalSampleMs;
    private long _threadCpuBase100ns, _threadCpu100ns;
    private long _allocBase, _allocBytes;
    private ulong _cyclesBase;
    private long _cycles;

    private static readonly IReadOnlyDictionary<string, Capability> EmptyCaps =
        new ReadOnlyDictionary<string, Capability>(new Dictionary<string, Capability>());

    public string Id => "kineforge.telemetry";

    public Capability Capability
    {
        get { lock (_gate) return _capability; }
    }

    public event Action<Capability>? CapabilityChanged;
    public event Action<SystemSnapshot>? Sampled;

    /// <summary>Latest snapshot, or null before the first sample. Kept after Stop; check its timestamp.</summary>
    public SystemSnapshot? Latest => _latest;

    public double SampleRateHz
    {
        get => Volatile.Read(ref _rateHz);
        set
        {
            Volatile.Write(ref _rateHz, ClampRate(value));
            _wake.Set();
        }
    }

    public static double ClampRate(double hz) =>
        double.IsFinite(hz) ? Math.Clamp(hz, MinRateHz, MaxRateHz) : DefaultRateHz;

    public void Watch(int processId) => _processes.Watch(processId);

    public bool IsRunning
    {
        get { lock (_gate) return _thread is not null; }
    }

    /// <summary>The module's own cost, measured on its sampler thread.</summary>
    public TelemetryDiagnostics Diagnostics
    {
        get
        {
            long n = Interlocked.Read(ref _samples);
            return new TelemetryDiagnostics(
                n,
                Volatile.Read(ref _lastSampleMs),
                Volatile.Read(ref _maxSampleMs),
                n == 0 ? 0 : Volatile.Read(ref _totalSampleMs) / n,
                TimeSpan.FromTicks(Interlocked.Read(ref _threadCpu100ns)),
                Interlocked.Read(ref _cycles),
                Interlocked.Read(ref _allocBytes));
        }
    }

    public async Task StartAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_thread is not null) return;
        }
        // Opening DXGI and PDH takes tens of milliseconds; keep it off the caller's thread.
        await Task.Run(OpenSources, ct).ConfigureAwait(false);
        lock (_gate)
        {
            if (_thread is not null) return;
            _stopping = false;
            _samples = 0;
            _maxSampleMs = _totalSampleMs = 0;
            _threadCpu100ns = _cycles = _allocBytes = 0;
            // Normal priority on purpose: a below-normal sampler was starved for seconds on a saturated
            // PC (measured), and an overloaded PC is exactly when the performance panel is needed.
            // A sample costs about 1 ms of CPU, so it does not compete with the game.
            _thread = new Thread(Run) { IsBackground = true, Name = "KineForge telemetry" };
            _thread.Start();
        }
        SetCapability(Capability.Available);
    }

    public async Task StopAsync(CancellationToken ct)
    {
        Thread? t;
        lock (_gate)
        {
            t = _thread;
            if (t is null) return;
            _stopping = true;
        }
        _wake.Set();
        await Task.Run(() => t.Join(), ct).ConfigureAwait(false);
        lock (_gate)
        {
            _thread = null;
        }
        CloseSources();
        SetCapability(Capability.Unavailable("Stopped"));
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _wake.Dispose();
    }

    private void SetCapability(Capability c)
    {
        bool changed;
        lock (_gate)
        {
            changed = _capability != c;
            _capability = c;
        }
        if (changed) CapabilityChanged?.Invoke(c);
    }

    private void OpenSources()
    {
        _pdh = new PdhWildcardQuery();
        _pdh.Collect(); // prime rate counters so the first sample has utilization
        _dxgi = new DxgiAdapterSet();
        _lastIdle = -1;
        if (Win32.GetSystemTimes(out long i, out long k, out long u))
        {
            _lastIdle = i; _lastKernel = k; _lastUser = u;
        }
    }

    private void CloseSources()
    {
        _pdh?.Dispose(); _pdh = null;
        _dxgi?.Dispose(); _dxgi = null;
        _processes.Dispose();
    }

    private void Run()
    {
        Win32.GetThreadTimes(Win32.GetCurrentThread(), out _, out _, out long k0, out long u0);
        _threadCpuBase100ns = k0 + u0;
        _allocBase = GC.GetAllocatedBytesForCurrentThread();
        Win32.QueryThreadCycleTime(Win32.GetCurrentThread(), out _cyclesBase);

        while (!_stopping)
        {
            long start = Stopwatch.GetTimestamp();
            try
            {
                SampleOnce();
            }
            catch (Exception ex)
            {
                // A bug or an unexpected API failure must not take the host down; report it.
                Trace.TraceError($"KineForge telemetry sample failed: {ex}");
                SetCapability(Capability.Failed($"Sampling failed: {ex.GetType().Name}: {ex.Message}"));
            }
            Account(start);

            // Wait for the next period; a rate change wakes us and the deadline is recomputed.
            while (!_stopping)
            {
                double periodMs = 1000.0 / SampleRateHz;
                double remaining = periodMs - Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (remaining <= 0.5) break;
                _wake.WaitOne(TimeSpan.FromMilliseconds(remaining));
            }
        }
    }

    private void Account(long start)
    {
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Volatile.Write(ref _lastSampleMs, ms);
        if (ms > _maxSampleMs) Volatile.Write(ref _maxSampleMs, ms);
        Volatile.Write(ref _totalSampleMs, _totalSampleMs + ms);
        if (Win32.GetThreadTimes(Win32.GetCurrentThread(), out _, out _, out long k, out long u))
            Interlocked.Exchange(ref _threadCpu100ns, k + u - _threadCpuBase100ns);
        Interlocked.Exchange(ref _allocBytes, GC.GetAllocatedBytesForCurrentThread() - _allocBase);
        if (Win32.QueryThreadCycleTime(Win32.GetCurrentThread(), out ulong cyc))
            Interlocked.Exchange(ref _cycles, (long)(cyc - _cyclesBase));
        Interlocked.Increment(ref _samples);
    }

    private unsafe void SampleOnce()
    {
        var caps = _capScratch;
        caps.Clear();

        // ---- Raw reads, close together in time ----------------------------------------------
        bool sysOk = Win32.GetSystemTimes(out long idle, out long kernel, out long user);
        int sysErr = sysOk ? 0 : Marshal.GetLastPInvokeError();

        Win32.MEMORYSTATUSEX mem = default;
        mem.dwLength = (uint)sizeof(Win32.MEMORYSTATUSEX);
        bool memOk = Win32.GlobalMemoryStatusEx(&mem);
        int memErr = memOk ? 0 : Marshal.GetLastPInvokeError();

        _gpuAgg.Begin();
        uint pdhRc = uint.MaxValue;
        if (_pdh is { IsOpen: true })
        {
            pdhRc = _pdh.Collect();
            if (pdhRc == Pdh.ERROR_SUCCESS) _pdh.ReadInto(_gpuAgg);
        }

        long ts = MonoTime.Now;

        // ---- CPU ---------------------------------------------------------------------------
        Measured<double> cpu = Measured<double>.Unknown;
        if (sysOk)
        {
            if (_lastIdle >= 0 && CpuMath.SystemPercent(idle - _lastIdle, kernel - _lastKernel, user - _lastUser) is { } pct)
                cpu = new(pct, ts);
            _lastIdle = idle; _lastKernel = kernel; _lastUser = user;
            caps[TelemetryCapabilities.Cpu] = Capability.Available;
        }
        else
        {
            caps[TelemetryCapabilities.Cpu] = Capability.Failed($"GetSystemTimes failed (error {sysErr})");
        }

        // ---- Memory ------------------------------------------------------------------------
        Measured<long> ramUsed = Measured<long>.Unknown, ramTotal = Measured<long>.Unknown;
        if (memOk && mem.ullTotalPhys > 0)
        {
            ramTotal = new((long)mem.ullTotalPhys, ts);
            ramUsed = new((long)(mem.ullTotalPhys - Math.Min(mem.ullAvailPhys, mem.ullTotalPhys)), ts);
            caps[TelemetryCapabilities.Memory] = Capability.Available;
        }
        else
        {
            caps[TelemetryCapabilities.Memory] = Capability.Failed($"GlobalMemoryStatusEx failed (error {memErr})");
        }

        // ---- GPU ---------------------------------------------------------------------------
        var gpus = _gpuScratch;
        gpus.Clear();
        SampleGpus(gpus, pdhRc, ts, caps);

        // ---- Processes ---------------------------------------------------------------------
        var procs = _procScratch;
        procs.Clear();
        _processes.Sample(procs, _gpuAgg.ProcessMemoryValid ? _gpuAgg : null, ts);
        if (_processes.DiscoveryError is { } de)
            caps[TelemetryCapabilities.Processes] = Capability.Failed(de);
        else if (_processes.OpenFailures > 0)
            caps[TelemetryCapabilities.Processes] = new Capability(CapabilityState.Available,
                $"{_processes.OpenFailures} process(es) could not be opened (access denied); their values are Unknown");
        else
            caps[TelemetryCapabilities.Processes] = Capability.Available;

        var snapshot = new SystemSnapshot(ts, cpu, ramUsed, ramTotal, gpus.ToArray(), procs.ToArray(), PublishCaps(caps));
        _latest = snapshot;
        if (_capability.State == CapabilityState.Failed) SetCapability(Capability.Available);
        RaiseSampled(snapshot);
    }

    private void SampleGpus(List<GpuUsage> gpus, uint pdhRc, long ts, Dictionary<string, Capability> caps)
    {
        var dxgi = _dxgi;
        if (dxgi is not null && dxgi.IsStale) dxgi.Enumerate();

        if (dxgi is null || dxgi.Error is not null)
            caps[TelemetryCapabilities.GpuAdapters] = Capability.Failed(dxgi?.Error ?? "DXGI not opened");
        else if (dxgi.Adapters.Count == 0)
            caps[TelemetryCapabilities.GpuAdapters] = Capability.Unavailable("No hardware GPU adapter found");
        else
            caps[TelemetryCapabilities.GpuAdapters] = Capability.Available;

        // Counter-based capabilities.
        var pdh = _pdh;
        string? pdhCollectError = pdh is { IsOpen: true } && pdhRc != Pdh.ERROR_SUCCESS
            ? $"PdhCollectQueryData failed (0x{pdhRc:X8})" : null;
        caps[TelemetryCapabilities.GpuUtilization] = CounterCap(pdh, pdh?.EngineError, pdhCollectError, _gpuAgg.EngineValid,
            "No GPU Engine counter instances were reported");
        caps[TelemetryCapabilities.GpuProcessMemory] = CounterCap(pdh, pdh?.ProcessMemoryError, pdhCollectError, _gpuAgg.ProcessMemoryValid,
            "No GPU Process Memory counter instances were reported");
        caps[TelemetryCapabilities.GpuVram] = CounterCap(pdh, pdh?.AdapterMemoryError, pdhCollectError, _gpuAgg.AdapterMemoryValid,
            "No GPU Adapter Memory counter instances were reported");

        bool anyTemp = false;
        System.Text.StringBuilder? tempReasons = null;
        if (dxgi is { Error: null })
        {
            foreach (var a in dxgi.Adapters)
            {
                var util = _gpuAgg.EngineValid && _gpuAgg.Utilization3D(a.Luid) is { } u ? new Measured<double>(u, ts) : Measured<double>.Unknown;
                var used = _gpuAgg.AdapterDedicatedUsed(a.Luid) is { } v ? new Measured<long>(v, ts) : Measured<long>.Unknown;
                var budget = DxgiAdapterSet.TryGetBudget(a, out long b) ? new Measured<long>(b, ts) : Measured<long>.Unknown;
                var total = a.DedicatedVideoMemory > 0 ? new Measured<long>((long)a.DedicatedVideoMemory, ts) : Measured<long>.Unknown;
                var temp = DxgiAdapterSet.TryGetTemperature(a) is { } t ? new Measured<double>(t, ts) : Measured<double>.Unknown;
                if (temp.Known) anyTemp = true;
                else (tempReasons ??= new()).Append(tempReasons.Length > 0 ? "; " : "").Append(a.Name).Append(": ").Append(a.TemperatureError ?? "not reported");
                gpus.Add(new GpuUsage(a.Name, a.Luid, util, used, budget, total, temp));
            }
        }
        // Available when at least one adapter reports it; the reason names adapters that do not.
        string? tempReason = tempReasons?.ToString();
        caps[TelemetryCapabilities.GpuTemperature] = anyTemp
            ? (tempReason is null ? Capability.Available : new Capability(CapabilityState.Available, tempReason))
            : Capability.Unsupported(tempReason ?? "No GPU adapter to query");
    }

    internal static Capability CounterCap(PdhWildcardQuery? pdh, string? addError, string? collectError, bool valid, string noInstances)
    {
        if (pdh is null) return Capability.Failed("Performance counters not opened");
        if (pdh.OpenError is { } oe) return Capability.Failed(oe);
        if (addError is not null) return Capability.Unsupported(addError);
        if (collectError is not null) return Capability.Failed(collectError);
        return valid ? Capability.Available : Capability.Unavailable(noInstances);
    }

    /// <summary>Returns the published capability map, reallocating only when something changed.</summary>
    private IReadOnlyDictionary<string, Capability> PublishCaps(Dictionary<string, Capability> caps)
    {
        var current = _capabilities;
        if (current.Count == caps.Count)
        {
            bool same = true;
            foreach (var (k, v) in caps)
                if (!current.TryGetValue(k, out var c) || c != v) { same = false; break; }
            if (same) return current;
        }
        var copy = new ReadOnlyDictionary<string, Capability>(new Dictionary<string, Capability>(caps, StringComparer.Ordinal));
        _capabilities = copy;
        return copy;
    }

    private void RaiseSampled(SystemSnapshot snapshot)
    {
        var handlers = Sampled;
        if (handlers is null) return;
        foreach (var d in handlers.GetInvocationList())
        {
            try
            {
                ((Action<SystemSnapshot>)d)(snapshot);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"KineForge telemetry subscriber threw: {ex}");
            }
        }
    }
}

/// <summary>The telemetry module's own cost since Start, measured on its sampler thread.
/// SamplerCpuTime comes from GetThreadTimes and advances in clock ticks (~15.6 ms); SamplerCycles
/// (QueryThreadCycleTime) is precise. Sample times are wall time and include preemption.</summary>
public sealed record TelemetryDiagnostics(
    long Samples, double LastSampleMs, double MaxSampleMs, double MeanSampleMs,
    TimeSpan SamplerCpuTime, long SamplerCycles, long SamplerAllocatedBytes);
