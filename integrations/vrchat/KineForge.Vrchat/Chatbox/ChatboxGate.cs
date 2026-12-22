// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using KineForge.Spatial.Contracts;

namespace KineForge.Vrchat.Chatbox;

/// <summary>Length and rate rules for /chatbox/input (VRC-02).</summary>
/// <remarks>VRChat documents (docs.vrchat.com/docs/osc-as-input-controller, checked 2026-12):
/// "limited to 144 characters for chatbox text, and a maximum of 9 lines will be displayed,
/// including new lines and word wrap". VRChat does not document a send rate; the minimum
/// interval is KineForge's own conservative choice so that we never spam the chatbox.</remarks>
public sealed class ChatboxGate
{
    public const int DocumentedMaxCharacters = 144;
    public const int DocumentedMaxLines = 9;
    public static readonly TimeSpan DefaultMinInterval = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan TypingMinInterval = TimeSpan.FromMilliseconds(250);

    readonly TimeProvider _time;
    long _lastSend, _lastTyping;
    bool _hasSent, _hasTyped;

    public ChatboxGate(TimeProvider time, ChatboxLimits? limits = null)
    {
        _time = time;
        Limits = limits ?? new ChatboxLimits(DocumentedMaxCharacters, DefaultMinInterval);
    }

    public ChatboxLimits Limits { get; }

    /// <summary>Characters as a person counts them: text elements (grapheme clusters), so an emoji
    /// with modifiers or a CJK character is one, not two UTF-16 units.</summary>
    public static int CountCharacters(string text) => new StringInfo(text).LengthInTextElements;

    public CommandResult? CheckText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return CommandResult.Denied("Chatbox text is empty.");
        if (text.Contains('\0')) return CommandResult.Denied("Chatbox text contains a NUL character.");
        int count = CountCharacters(text);
        if (count > Limits.MaxCharacters)
            return CommandResult.Denied($"Chatbox text is {count} characters; VRChat allows {Limits.MaxCharacters}.");
        int lines = text.Split('\n').Length;
        if (lines > DocumentedMaxLines)
            return CommandResult.Denied($"Chatbox text has {lines} lines; VRChat displays at most {DocumentedMaxLines}.");
        return null;
    }

    /// <summary>Returns Denied while the minimum interval since the last accepted send has not passed.</summary>
    public CommandResult? CheckRate()
    {
        if (!_hasSent) return null;
        var since = _time.GetElapsedTime(_lastSend);
        if (since < Limits.MinInterval)
            return CommandResult.Denied($"Rate limited: wait {(Limits.MinInterval - since).TotalSeconds:0.0} s before sending again.");
        return null;
    }

    public void MarkSent() { _lastSend = _time.GetTimestamp(); _hasSent = true; }

    public CommandResult? CheckTypingRate()
    {
        if (_hasTyped && _time.GetElapsedTime(_lastTyping) < TypingMinInterval)
            return CommandResult.Denied("Rate limited: typing indicator changed too recently.");
        return null;
    }

    public void MarkTyping() { _lastTyping = _time.GetTimestamp(); _hasTyped = true; }
}
