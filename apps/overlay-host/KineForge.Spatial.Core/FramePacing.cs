// SPDX-License-Identifier: Apache-2.0
// CAP-07, CAP-10: per-source frame rate policy and capture metrics.
namespace KineForge.Spatial.Core;

public enum SourceActivity { Hidden, Idle, Interactive }

/// <summary>Decides whether a newly arrived frame should be used, from the surface's activity.
/// Newest frame wins; nothing is queued.</summary>
public sealed class FramePacer
{
    private double _lastAccepted = double.NegativeInfinity;
    public SourceActivity Activity { get; set; } = SourceActivity.Idle;

    public bool Accept(double now, SurfaceCapture policy)
    {
        if (Activity == SourceActivity.Hidden) return false;
        int fps = Activity == SourceActivity.Interactive ? policy.MaxFps : policy.IdleFps;
        if (now - _lastAccepted < 1.0 / fps - 0.002) return false;   // 2 ms slack for timer jitter
        _lastAccepted = now;
        return true;
    }
}

/// <summary>Rolling statistics without unbounded memory: fixed ring of samples.</summary>
public sealed class RollingStats(int capacity = 240)
{
    private readonly double[] _ring = new double[capacity];
    private int _count, _next;

    public void Add(double v)
    {
        if (!double.IsFinite(v)) return;
        _ring[_next] = v; _next = (_next + 1) % _ring.Length; _count = Math.Min(_count + 1, _ring.Length);
    }

    public int Count => _count;
    public double? Percentile(double p)
    {
        if (_count == 0) return null;
        var a = _ring.Take(_count).ToArray();
        Array.Sort(a);
        // Nearest-rank percentile.
        return a[Math.Clamp((int)Math.Ceiling(p / 100.0 * a.Length) - 1, 0, a.Length - 1)];
    }
    public double? Max => _count == 0 ? null : _ring.Take(_count).Max();
    public void Reset() { _count = 0; _next = 0; }
}

/// <summary>Metrics for one capture source (CAP-10).</summary>
public sealed class CaptureMetrics
{
    public long FramesArrived, FramesAccepted, FramesSubmitted, FramesDropped, Errors;
    public RollingStats FrameAgeMs { get; } = new();
    public RollingStats CopyMs { get; } = new();
    public RollingStats SubmitMs { get; } = new();
    public long TextureBytes { get; set; }
    public string? LastError { get; set; }
}

/// <summary>Estimated GPU memory for a texture (PERF-05 budget).</summary>
public static class TextureBudget
{
    public static long Bytes(int width, int height, int bytesPerPixel = 4, int buffers = 1) => (long)width * height * bytesPerPixel * buffers;
}
