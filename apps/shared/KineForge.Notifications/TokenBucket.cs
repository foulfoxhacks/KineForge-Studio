// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Notifications;

/// <summary>Token bucket on a monotonic clock. Not thread safe; callers lock.</summary>
internal sealed class TokenBucket
{
    private readonly TimeProvider _time;
    private readonly double _capacity;
    private readonly double _perSecond;
    private double _tokens;
    private long _last;

    public TokenBucket(TimeProvider time, double capacity, double perSecond)
    {
        _time = time;
        _capacity = Math.Max(1, capacity);
        _perSecond = Math.Max(0, perSecond);
        _tokens = _capacity;
        _last = time.GetTimestamp();
    }

    public bool TryTake()
    {
        var now = _time.GetTimestamp();
        var elapsed = _time.GetElapsedTime(_last, now).TotalSeconds;
        _last = now;
        if (elapsed > 0) _tokens = Math.Min(_capacity, _tokens + elapsed * _perSecond);
        if (_tokens < 1) return false;
        _tokens -= 1;
        return true;
    }
}
