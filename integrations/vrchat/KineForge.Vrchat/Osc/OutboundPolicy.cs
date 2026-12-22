// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Vrchat.Osc;

/// <summary>Allowlist for everything this module sends. Tracker poses (/tracking/...) belong to the
/// KineForge engine and are never sent from here; nothing else outside the list is sent either.</summary>
public static class OutboundPolicy
{
    public const string ChatboxInput = "/chatbox/input";
    public const string ChatboxTyping = "/chatbox/typing";
    public const string AvatarParametersPrefix = "/avatar/parameters/";

    public static bool IsAllowed(string address, out string? reason)
    {
        reason = null;
        if (!OscCodec.IsValidAddress(address)) { reason = "Invalid OSC address."; return false; }
        if (address.StartsWith("/tracking/", StringComparison.OrdinalIgnoreCase) || address.Equals("/tracking", StringComparison.OrdinalIgnoreCase))
        {
            reason = "/tracking/ is owned by the KineForge engine; the VRChat module never sends it.";
            return false;
        }
        if (address == ChatboxInput || address == ChatboxTyping) return true;
        if (address.StartsWith(AvatarParametersPrefix, StringComparison.Ordinal) && address.Length > AvatarParametersPrefix.Length) return true;
        reason = $"Address '{address}' is not on the VRChat module's send list.";
        return false;
    }
}
