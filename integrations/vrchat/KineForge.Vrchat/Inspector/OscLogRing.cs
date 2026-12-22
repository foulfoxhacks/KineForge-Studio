// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;

namespace KineForge.Vrchat.Inspector;

/// <summary>Bounded in-memory log for the OSC inspector (VRC-06). Off by default; turning it off
/// clears it. Nothing is written to disk. Chatbox text is never recorded, only its length.</summary>
public sealed class OscLogRing
{
    readonly object _gate = new();
    readonly OscLogEntry[] _items;
    int _start, _count;
    bool _enabled;

    public OscLogRing(int capacity = 500)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _items = new OscLogEntry[capacity];
    }

    public int Capacity => _items.Length;

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
        set { lock (_gate) { _enabled = value; if (!value) Clear(); } }
    }

    public void Add(OscLogEntry entry)
    {
        lock (_gate)
        {
            if (!_enabled) return;
            if (_count < _items.Length) { _items[(_start + _count) % _items.Length] = entry; _count++; }
            else { _items[_start] = entry; _start = (_start + 1) % _items.Length; }
        }
    }

    public IReadOnlyList<OscLogEntry> Snapshot()
    {
        lock (_gate)
        {
            var result = new OscLogEntry[_count];
            for (int i = 0; i < _count; i++) result[i] = _items[(_start + i) % _items.Length];
            return result;
        }
    }

    void Clear() { Array.Clear(_items); _start = 0; _count = 0; }

    /// <summary>Argument summary for the log. Strings sent to or received from the chatbox are
    /// redacted to their length so chat text does not linger in memory.</summary>
    public static string Describe(Osc.OscMessage m)
    {
        if (m.Address.StartsWith("/chatbox/", StringComparison.Ordinal))
            return string.Join(", ", m.Arguments.Select(a => a.Tag is 's' or 'S'
                ? $"<text, {System.Globalization.StringInfo.ParseCombiningCharacters((string)a.Value!).Length} chars>"
                : a.ToString()));
        return m.FormatArguments();
    }
}
