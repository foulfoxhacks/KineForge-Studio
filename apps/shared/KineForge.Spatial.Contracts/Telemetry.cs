// SPDX-License-Identifier: Apache-2.0
// PERF-01, 03, 05, 06 (system side). Implemented by apps/shared/KineForge.Telemetry.
// Compositor timing and device batteries come from OpenVR and are provided by the Spatial host
// through IVrTelemetry below.
namespace KineForge.Spatial.Contracts;

public sealed record ProcessUsage(int ProcessId, string Name, Measured<double> CpuPercent, Measured<long> WorkingSetBytes, Measured<long> GpuDedicatedBytes);

public sealed record GpuUsage(
    string AdapterName, long AdapterLuid,
    Measured<double> UtilizationPercent,      // 3D engine, from documented counters only
    Measured<long> VramUsedBytes, Measured<long> VramBudgetBytes, Measured<long> VramTotalBytes,
    Measured<double> TemperatureC);           // Unknown unless a documented API reports it

public sealed record SystemSnapshot(
    long Timestamp,
    Measured<double> CpuPercent,
    Measured<long> RamUsedBytes, Measured<long> RamTotalBytes,
    IReadOnlyList<GpuUsage> Gpus,
    IReadOnlyList<ProcessUsage> Processes,    // KineForge processes plus the foreground VR app
    IReadOnlyDictionary<string, Capability> Capabilities);

public interface ISystemTelemetry : ISpatialModule
{
    /// <summary>Latest snapshot; sampling runs only while something is subscribed or polling.</summary>
    SystemSnapshot? Latest { get; }
    event Action<SystemSnapshot>? Sampled;
    /// <summary>1-5 Hz is typical; clamped to 0.2-10 Hz.</summary>
    double SampleRateHz { get; set; }
    /// <summary>Process ids to report in addition to KineForge's own.</summary>
    void Watch(int processId);
}

// ---- Provided by the Spatial host from OpenVR -----------------------------------------------

public enum TrackedRole { Hmd, LeftHand, RightHand, Tracker, BaseStation, Other }

public sealed record VrDevice(
    uint Index, TrackedRole Role, string Model, string? Serial, bool Connected, bool PoseValid,
    Measured<float> Battery,                  // 0..1; Unknown when the device does not report it
    bool? Charging);

public sealed record CompositorTiming(
    long Timestamp, double RefreshHz,
    Measured<double> AppCpuMs, Measured<double> AppGpuMs, Measured<double> CompositorCpuMs, Measured<double> CompositorGpuMs,
    long FramePresents, long DroppedFrames, long ReprojectedFrames);

public interface IVrTelemetry
{
    IReadOnlyList<VrDevice> Devices { get; }
    CompositorTiming? Timing { get; }
    event Action? Changed;
}
