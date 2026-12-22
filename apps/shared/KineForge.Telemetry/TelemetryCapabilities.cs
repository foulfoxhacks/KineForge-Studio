// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Telemetry;

/// <summary>Keys of <see cref="Spatial.Contracts.SystemSnapshot.Capabilities"/>, one per metric family.</summary>
public static class TelemetryCapabilities
{
    /// <summary>System CPU percent (GetSystemTimes).</summary>
    public const string Cpu = "cpu";
    /// <summary>Physical memory used / total (GlobalMemoryStatusEx).</summary>
    public const string Memory = "memory";
    /// <summary>Per-process CPU and working set of KineForge and watched processes.</summary>
    public const string Processes = "processes";
    /// <summary>Hardware adapter list (DXGI).</summary>
    public const string GpuAdapters = "gpu.adapters";
    /// <summary>3D engine utilization (GPU Engine performance counters).</summary>
    public const string GpuUtilization = "gpu.utilization";
    /// <summary>VRAM used (GPU Adapter Memory counters), budget (IDXGIAdapter3) and total (DXGI).</summary>
    public const string GpuVram = "gpu.vram";
    /// <summary>Per-process dedicated GPU memory (GPU Process Memory counters).</summary>
    public const string GpuProcessMemory = "gpu.processMemory";
    /// <summary>GPU temperature (WDDM 2.4 D3DKMT adapter perf data).</summary>
    public const string GpuTemperature = "gpu.temperature";

    public static readonly string[] All =
        [Cpu, Memory, Processes, GpuAdapters, GpuUtilization, GpuVram, GpuProcessMemory, GpuTemperature];
}
