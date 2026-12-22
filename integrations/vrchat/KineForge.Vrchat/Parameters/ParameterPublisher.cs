// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;
using KineForge.Vrchat.Osc;

namespace KineForge.Vrchat.Parameters;

public enum MappingState
{
    /// <summary>Validated against the avatar's OSCQuery parameters and will be sent on change.</summary>
    Ready,
    /// <summary>Avatar parameters are not known (no OSCQuery); sent unvalidated, VRChat ignores unknown names.</summary>
    Unvalidated,
    Disabled,
    /// <summary>The current avatar has no parameter with this name: skipped.</summary>
    NotOnAvatar,
    /// <summary>The avatar's parameter has a different type: skipped.</summary>
    TypeMismatch,
    /// <summary>The name cannot be sent as an OSC address: skipped.</summary>
    InvalidName,
    /// <summary>Another enabled mapping already drives this parameter: skipped.</summary>
    Duplicate,
}

public sealed record MappingStatus(AvatarParameterMapping Mapping, MappingState State, string? Reason)
{
    public bool WillSend => State is MappingState.Ready or MappingState.Unvalidated;
}

/// <summary>Typed avatar parameter output (VRC-03): sends a mapped value only when it changed,
/// at most once per <see cref="MinInterval"/> per parameter (the latest value is kept and sent
/// when the interval has passed), never for an unknown (null) value.</summary>
public sealed class ParameterPublisher
{
    public static readonly TimeSpan DefaultMinInterval = TimeSpan.FromMilliseconds(100);

    sealed class Slot
    {
        public required AvatarParameterMapping Mapping;
        public OscArgument? LastSent;
        public long LastSentAt;
        public OscArgument? Pending;
    }

    readonly object _gate = new();
    readonly TimeProvider _time;
    IReadOnlyList<AvatarParameterMapping> _mappings = [];
    IReadOnlyDictionary<string, AvatarParameterType>? _avatar; // null = unknown
    readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal); // by parameter
    IReadOnlyList<MappingStatus> _statuses = [];

    public ParameterPublisher(TimeProvider time) => _time = time;

    public TimeSpan MinInterval { get; init; } = DefaultMinInterval;

    public IReadOnlyList<AvatarParameterMapping> Mappings
    {
        get { lock (_gate) return _mappings; }
        set { lock (_gate) { _mappings = (value ?? []).ToArray(); Rebuild(); } }
    }

    public IReadOnlyList<MappingStatus> Statuses { get { lock (_gate) return _statuses; } }

    /// <summary>Sets the avatar's parameters from OSCQuery, or null when they are not known.
    /// A new avatar resets change tracking so the next value is sent again.</summary>
    public void SetAvatarParameters(IReadOnlyDictionary<string, AvatarParameterType>? parameters, bool avatarChanged)
    {
        lock (_gate)
        {
            _avatar = parameters;
            if (avatarChanged) _slots.Clear();
            Rebuild();
        }
    }

    public static bool IsValidParameterName(string name) =>
        !string.IsNullOrEmpty(name) && OscCodec.IsValidAddress(OutboundPolicy.AvatarParametersPrefix + name);

    void Rebuild()
    {
        var statuses = new List<MappingStatus>(_mappings.Count);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in _mappings)
        {
            MappingStatus s;
            if (!m.Enabled) s = new(m, MappingState.Disabled, "Mapping is turned off.");
            else if (!IsValidParameterName(m.Parameter)) s = new(m, MappingState.InvalidName, $"'{m.Parameter}' is not a valid OSC parameter name (no spaces or OSC pattern characters).");
            else if (!used.Add(m.Parameter)) s = new(m, MappingState.Duplicate, $"Another mapping already sends '{m.Parameter}'.");
            else if (_avatar is null) s = new(m, MappingState.Unvalidated, "Avatar parameters are not known (VRChat OSCQuery not reachable); sent without validation.");
            else if (!_avatar.TryGetValue(m.Parameter, out var actual)) s = new(m, MappingState.NotOnAvatar, $"The current avatar has no parameter '{m.Parameter}'.");
            else if (actual != m.Type) s = new(m, MappingState.TypeMismatch, $"'{m.Parameter}' is {actual} on the avatar, mapping is {m.Type}.");
            else s = new(m, MappingState.Ready, null);
            statuses.Add(s);
            if (s.WillSend)
            {
                live.Add(m.Parameter);
                if (_slots.TryGetValue(m.Parameter, out var slot) && slot.Mapping == m) continue;
                _slots[m.Parameter] = new Slot { Mapping = m };
            }
        }
        foreach (var key in _slots.Keys.Where(k => !live.Contains(k)).ToList()) _slots.Remove(key);
        _statuses = statuses;
    }

    /// <summary>VRChat ranges: Bool true when value >= 0.5; Int rounded and clamped to 0..255;
    /// Float clamped to -1..1. Returns null for unknown or non-finite values.</summary>
    public static OscArgument? Convert(AvatarParameterType type, float? value)
    {
        if (value is not { } v || !float.IsFinite(v)) return null;
        return type switch
        {
            AvatarParameterType.Bool => OscArgument.Bool(v >= 0.5f),
            AvatarParameterType.Int => OscArgument.Int((int)Math.Clamp(MathF.Round(v), 0, 255)),
            AvatarParameterType.Float => OscArgument.Float(Math.Clamp(v, -1f, 1f)),
            _ => null,
        };
    }

    /// <summary>Records a new value for a source and returns the messages to send now.</summary>
    public List<OscMessage> Publish(string source, float? value)
    {
        var output = new List<OscMessage>();
        lock (_gate)
        {
            long now = _time.GetTimestamp();
            foreach (var slot in _slots.Values)
            {
                if (!string.Equals(slot.Mapping.Source, source, StringComparison.Ordinal)) continue;
                var arg = Convert(slot.Mapping.Type, value);
                if (arg is null) { slot.Pending = null; continue; } // unknown: never sent, drop stale pending
                if (slot.LastSent == arg) { slot.Pending = null; continue; }
                if (slot.LastSent is not null && _time.GetElapsedTime(slot.LastSentAt, now) < MinInterval) { slot.Pending = arg; continue; }
                Emit(slot, arg.Value, now, output);
            }
        }
        return output;
    }

    /// <summary>Sends values held back by the rate bound once their interval has passed.</summary>
    public List<OscMessage> Flush()
    {
        var output = new List<OscMessage>();
        lock (_gate)
        {
            long now = _time.GetTimestamp();
            foreach (var slot in _slots.Values)
            {
                if (slot.Pending is not { } arg) continue;
                if (_time.GetElapsedTime(slot.LastSentAt, now) < MinInterval) continue;
                Emit(slot, arg, now, output);
            }
        }
        return output;
    }

    /// <summary>Forgets what was sent (for example after the target changed) so values are sent again.</summary>
    public void ResetSent()
    {
        lock (_gate) foreach (var s in _slots.Values) { s.LastSent = null; s.Pending = null; }
    }

    static void Emit(Slot slot, OscArgument arg, long now, List<OscMessage> output)
    {
        slot.LastSent = arg;
        slot.LastSentAt = now;
        slot.Pending = null;
        output.Add(new OscMessage(OutboundPolicy.AvatarParametersPrefix + slot.Mapping.Parameter, arg));
    }
}
