// SPDX-License-Identifier: Apache-2.0
// Folds one sample of the GPU counter sets into per-adapter and per-process values.
// Reused between samples: Begin() clears the tables without freeing them.
//
// 3D utilization of an adapter is computed like Task Manager does: the "Utilization Percentage"
// of every process instance of one engine is summed (each process's share of that engine), and the
// busiest 3D engine of the adapter is the adapter's 3D utilization. Capped at 100.
namespace KineForge.Telemetry;

internal sealed class GpuCounterAggregator
{
    private readonly Dictionary<(long Luid, int Phys, int Eng), double> _engine3D = new();
    private readonly Dictionary<long, long> _adapterDedicated = new();
    private readonly Dictionary<int, long> _processDedicated = new();

    /// <summary>The engine counter array was read and had at least one valid item.</summary>
    public bool EngineValid { get; private set; }
    public bool ProcessMemoryValid { get; private set; }
    public bool AdapterMemoryValid { get; private set; }

    public void Begin()
    {
        _engine3D.Clear();
        _adapterDedicated.Clear();
        _processDedicated.Clear();
        EngineValid = ProcessMemoryValid = AdapterMemoryValid = false;
    }

    /// <summary>One item of \GPU Engine(*)\Utilization Percentage.</summary>
    public void AddEngine(ReadOnlySpan<char> instanceName, double utilizationPercent)
    {
        if (!double.IsFinite(utilizationPercent) || utilizationPercent < 0) return;
        if (!GpuCounterName.TryParse(instanceName, out var inst) || inst.EngineIndex < 0) return;
        EngineValid = true;
        if (!inst.Is3D) return;
        var key = (inst.Luid, inst.PhysicalIndex, inst.EngineIndex);
        _engine3D[key] = _engine3D.GetValueOrDefault(key) + utilizationPercent;
    }

    /// <summary>One item of \GPU Process Memory(*)\Dedicated Usage.</summary>
    public void AddProcessMemory(ReadOnlySpan<char> instanceName, long bytes)
    {
        if (bytes < 0) return;
        if (!GpuCounterName.TryParse(instanceName, out var inst) || inst.ProcessId < 0) return;
        ProcessMemoryValid = true;
        _processDedicated[inst.ProcessId] = _processDedicated.GetValueOrDefault(inst.ProcessId) + bytes;
    }

    /// <summary>One item of \GPU Adapter Memory(*)\Dedicated Usage.</summary>
    public void AddAdapterMemory(ReadOnlySpan<char> instanceName, long bytes)
    {
        if (bytes < 0) return;
        if (!GpuCounterName.TryParse(instanceName, out var inst) || inst.ProcessId >= 0) return;
        AdapterMemoryValid = true;
        _adapterDedicated[inst.Luid] = _adapterDedicated.GetValueOrDefault(inst.Luid) + bytes;
    }

    /// <summary>3D engine utilization in percent, or null when no 3D engine instance of this adapter
    /// was in the sample (the counter set did not report it, which is not the same as idle).</summary>
    public double? Utilization3D(long luid)
    {
        double? best = null;
        foreach (var (key, value) in _engine3D)
            if (key.Luid == luid && (best is null || value > best)) best = value;
        return best is null ? null : Math.Min(best.Value, 100.0);
    }

    /// <summary>Dedicated GPU memory in use on the adapter (all processes), or null when not reported.</summary>
    public long? AdapterDedicatedUsed(long luid) =>
        _adapterDedicated.TryGetValue(luid, out var v) ? v : null;

    /// <summary>Dedicated GPU memory of a process summed over adapters, or null when the counter set has
    /// no instance for it (a process that never touched the GPU has none; it is reported Unknown).</summary>
    public long? ProcessDedicated(int processId) =>
        _processDedicated.TryGetValue(processId, out var v) ? v : null;
}
