// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Speech;

/// <summary>Bounded exponential backoff for restarting the worker after a crash.</summary>
public sealed class Backoff
{
    public TimeSpan Initial { get; }
    public TimeSpan Max { get; }
    public int MaxAttempts { get; }
    public int Attempts { get; private set; }

    public Backoff(TimeSpan initial, TimeSpan max, int maxAttempts)
    {
        Initial = initial; Max = max; MaxAttempts = maxAttempts;
    }

    public static Backoff Default() => new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), 5);

    public bool Exhausted => Attempts >= MaxAttempts;

    /// <summary>Delay before the next attempt, or null when the attempts are used up.</summary>
    public TimeSpan? Next()
    {
        if (Exhausted) return null;
        var d = TimeSpan.FromTicks(Math.Min(Max.Ticks, Initial.Ticks << Math.Min(Attempts, 20)));
        Attempts++;
        return d;
    }

    public void Reset() => Attempts = 0;
}
