// SPDX-License-Identifier: Apache-2.0
// Types every Spatial module uses. Rules (docs/spatial/README.md):
//  - Unknown is not zero: a value that was not measured is null / Known == false, never 0.
//  - Every value carries the monotonic time it was sampled, so consumers can detect stale data.
//  - Unsupported, unavailable and permission-gated features say so with a reason.
using System.Diagnostics;

namespace KineForge.Spatial.Contracts;

/// <summary>Whether a feature can be used right now, and why not.</summary>
public enum CapabilityState
{
    /// <summary>Works and is enabled.</summary>
    Available,
    /// <summary>Turned off by the user (or off by default for privacy).</summary>
    Disabled,
    /// <summary>Needs a permission or consent that has not been given.</summary>
    PermissionRequired,
    /// <summary>Supported in principle, but missing right now (device unplugged, app not running).</summary>
    Unavailable,
    /// <summary>This system, driver, runtime or provider cannot do it.</summary>
    Unsupported,
    /// <summary>Tried and failed; see the reason.</summary>
    Failed,
}

public sealed record Capability(CapabilityState State, string? Reason = null)
{
    public static readonly Capability Available = new(CapabilityState.Available);
    public bool IsAvailable => State == CapabilityState.Available;
    public static Capability Unsupported(string reason) => new(CapabilityState.Unsupported, reason);
    public static Capability Unavailable(string reason) => new(CapabilityState.Unavailable, reason);
    public static Capability Disabled(string reason) => new(CapabilityState.Disabled, reason);
    public static Capability PermissionRequired(string reason) => new(CapabilityState.PermissionRequired, reason);
    public static Capability Failed(string reason) => new(CapabilityState.Failed, reason);
}

/// <summary>Monotonic time (Stopwatch ticks). Never use wall-clock time to judge staleness.</summary>
public static class MonoTime
{
    public static long Now => Stopwatch.GetTimestamp();
    public static double AgeMs(long timestamp) => timestamp == 0 ? double.PositiveInfinity : Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds;
}

/// <summary>A measured value. Value is null when it is unknown; that is different from zero.</summary>
public readonly record struct Measured<T>(T? Value, long Timestamp) where T : struct
{
    public static Measured<T> Unknown => new(null, 0);
    public static Measured<T> Now(T value) => new(value, MonoTime.Now);
    public bool Known => Value.HasValue;
    public bool IsStale(double maxAgeMs) => !Known || MonoTime.AgeMs(Timestamp) > maxAgeMs;
}

/// <summary>Result of a command. Unsupported (the provider cannot) is distinct from Failed (it tried).</summary>
public enum CommandStatus { Ok, Unsupported, Unavailable, Denied, Failed }

public sealed record CommandResult(CommandStatus Status, string? Message = null)
{
    public static readonly CommandResult Ok = new(CommandStatus.Ok);
    public bool Succeeded => Status == CommandStatus.Ok;
    public static CommandResult Unsupported(string message) => new(CommandStatus.Unsupported, message);
    public static CommandResult Unavailable(string message) => new(CommandStatus.Unavailable, message);
    public static CommandResult Denied(string message) => new(CommandStatus.Denied, message);
    public static CommandResult Failed(string message) => new(CommandStatus.Failed, message);
}

/// <summary>A module the Spatial host starts and stops. Start must not throw for missing hardware:
/// report it through <see cref="Capability"/> instead.</summary>
public interface ISpatialModule : IAsyncDisposable
{
    string Id { get; }
    Capability Capability { get; }
    event Action<Capability>? CapabilityChanged;
    Task StartAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct);
}

/// <summary>Bounds that shared data must respect.</summary>
public static class Limits
{
    /// <summary>Largest image (album art, notification icon) a module may hand to the host.</summary>
    public const int MaxImageBytes = 512 * 1024;
    public const int MaxImageSide = 512;
}
