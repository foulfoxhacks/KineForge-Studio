// SPDX-License-Identifier: Apache-2.0
using System.Text;
using System.Text.RegularExpressions;

namespace KineForge.Speech;

/// <summary>Joins whisper segments into one line of text. Drops whisper's non-speech markers such as
/// "[BLANK_AUDIO]" or "(music)": those are annotations, not words the user said.</summary>
public static partial class TranscriptText
{
    [GeneratedRegex(@"^\s*(\[[^\]]*\]|\([^)]*\)|\*[^*]*\*)\s*$")]
    private static partial Regex MarkerOnly();

    [GeneratedRegex(@"\[(BLANK_AUDIO|MUSIC|NOISE|SILENCE|INAUDIBLE)\]", RegexOptions.IgnoreCase)]
    private static partial Regex InlineMarker();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    public static string Join(IEnumerable<string> segments)
    {
        var sb = new StringBuilder();
        foreach (var raw in segments)
        {
            if (string.IsNullOrWhiteSpace(raw) || MarkerOnly().IsMatch(raw)) continue;
            var s = InlineMarker().Replace(raw, " ").Trim();
            if (s.Length == 0) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(s);
        }
        return Spaces().Replace(sb.ToString(), " ").Trim();
    }
}
