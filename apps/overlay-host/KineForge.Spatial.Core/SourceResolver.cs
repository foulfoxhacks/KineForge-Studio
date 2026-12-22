// SPDX-License-Identifier: Apache-2.0
// SP-06, SP-09, CAP-01: matching a stored source description to what exists now.
namespace KineForge.Spatial.Core;

/// <summary>A window or display that can be captured right now.</summary>
public sealed record LiveSource(
    SourceKind Kind,
    long Handle,                 // HWND or HMONITOR, valid only for this session
    string Title,
    string? ProcessName,
    string? ExecutablePath,
    string? WindowClass,
    string? DisplayDevice,
    PixelRect Bounds,
    bool Minimized,
    bool Elevated);              // runs at a higher integrity level: view only, input is refused

public enum ResolveOutcome { Found, Ambiguous, Missing }

public sealed record ResolveResult(ResolveOutcome Outcome, LiveSource? Source, IReadOnlyList<LiveSource> Candidates);

public static class SourceResolver
{
    /// <summary>Finds the live source for a descriptor. Executable identity is required for windows;
    /// the title only breaks ties. When several windows are equally good the user must choose.</summary>
    public static ResolveResult Resolve(SourceDescriptor d, IEnumerable<LiveSource> live)
    {
        var all = live.ToList();
        switch (d.Kind)
        {
            case SourceKind.Display:
            {
                var m = all.Where(s => s.Kind == SourceKind.Display && string.Equals(s.DisplayDevice, d.DisplayDevice, StringComparison.OrdinalIgnoreCase)).ToList();
                return m.Count == 1 ? new(ResolveOutcome.Found, m[0], m) : new(m.Count == 0 ? ResolveOutcome.Missing : ResolveOutcome.Ambiguous, null, m);
            }
            case SourceKind.Window:
            {
                var sameApp = all.Where(s => s.Kind == SourceKind.Window && SameApp(d, s)).ToList();
                if (sameApp.Count == 0) return new(ResolveOutcome.Missing, null, []);
                var scored = sameApp.Select(s => (s, score: Score(d, s))).OrderByDescending(x => x.score).ToList();
                int best = scored[0].score;
                var top = scored.Where(x => x.score == best).Select(x => x.s).ToList();
                return top.Count == 1 ? new(ResolveOutcome.Found, top[0], sameApp) : new(ResolveOutcome.Ambiguous, null, top);
            }
            default:
                return new(ResolveOutcome.Missing, null, []);
        }
    }

    public static SourceDescriptor Describe(LiveSource s) => s.Kind == SourceKind.Display
        ? new SourceDescriptor(SourceKind.Display, DisplayDevice: s.DisplayDevice)
        : new SourceDescriptor(SourceKind.Window, s.ExecutablePath, s.ProcessName, s.Title, s.WindowClass);

    private static bool SameApp(SourceDescriptor d, LiveSource s)
    {
        if (!string.IsNullOrEmpty(d.ExecutablePath) && !string.IsNullOrEmpty(s.ExecutablePath))
            return string.Equals(d.ExecutablePath, s.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        return !string.IsNullOrEmpty(d.ProcessName) && string.Equals(d.ProcessName, s.ProcessName, StringComparison.OrdinalIgnoreCase);
    }

    private static int Score(SourceDescriptor d, LiveSource s)
    {
        int score = 0;
        if (!string.IsNullOrEmpty(d.WindowClass) && d.WindowClass == s.WindowClass) score += 2;
        if (!string.IsNullOrEmpty(d.TitleHint))
        {
            if (s.Title == d.TitleHint) score += 4;
            else if (s.Title.Contains(d.TitleHint, StringComparison.OrdinalIgnoreCase) || d.TitleHint.Contains(s.Title, StringComparison.OrdinalIgnoreCase)) score += 2;
            else if (CommonSuffix(d.TitleHint, s.Title) >= 6) score += 1;   // "doc - App" vs "other - App"
        }
        if (!s.Minimized) score += 1;
        return score;
    }

    private static int CommonSuffix(string a, string b)
    {
        int n = 0;
        while (n < a.Length && n < b.Length && a[^(n + 1)] == b[^(n + 1)]) n++;
        return n;
    }

    /// <summary>Groups windows that show the same thing (SP-06 duplicate source discovery).</summary>
    public static IEnumerable<IGrouping<string, LiveSource>> Duplicates(IEnumerable<LiveSource> live) =>
        live.Where(s => s.Kind == SourceKind.Window)
            .GroupBy(s => $"{s.ExecutablePath}|{s.Title}", StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);
}
