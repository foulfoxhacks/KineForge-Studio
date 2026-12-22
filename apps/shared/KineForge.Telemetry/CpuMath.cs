// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Telemetry;

/// <summary>CPU percentages from two readings of cumulative times (100 ns units). Null means the
/// interval cannot give a value (first reading, clock went backwards, zero-length interval).</summary>
internal static class CpuMath
{
    /// <summary>System CPU busy percent from GetSystemTimes deltas. Kernel time includes idle time.</summary>
    public static double? SystemPercent(long idleDelta, long kernelDelta, long userDelta)
    {
        if (idleDelta < 0 || kernelDelta < 0 || userDelta < 0) return null;
        long total = kernelDelta + userDelta;
        if (total <= 0) return null;
        double busy = total - Math.Min(idleDelta, total);
        return Math.Clamp(busy * 100.0 / total, 0.0, 100.0);
    }

    /// <summary>Process CPU percent of the whole machine (all logical processors = 100 %),
    /// the same scale as Task Manager's Processes tab.</summary>
    public static double? ProcessPercent(long cpuDelta100ns, long wallDelta100ns, int logicalProcessors)
    {
        if (cpuDelta100ns < 0 || wallDelta100ns <= 0 || logicalProcessors <= 0) return null;
        return Math.Clamp(cpuDelta100ns * 100.0 / ((double)wallDelta100ns * logicalProcessors), 0.0, 100.0);
    }
}
