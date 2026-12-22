// SPDX-License-Identifier: Apache-2.0
// Parses the instance names of the Windows GPU performance counter sets (WDDM 2.x):
//   GPU Engine          pid_1234_luid_0x00000000_0x0000D1B5_phys_0_eng_0_engtype_3D
//   GPU Process Memory  pid_1234_luid_0x00000000_0x0000D1B5_phys_0
//   GPU Adapter Memory  luid_0x00000000_0x0000D1B5_phys_0
// The LUID is printed high part first. Parsing works on spans so the hot path does not allocate.
using System.Globalization;

namespace KineForge.Telemetry;

internal readonly record struct GpuInstance(int ProcessId, long Luid, int PhysicalIndex, int EngineIndex, bool Is3D)
{
    /// <summary>-1 when the instance name has no pid / engine part.</summary>
    public const int None = -1;
}

internal static class GpuCounterName
{
    /// <summary>Parses any of the three instance name forms. Returns false for anything else.</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out GpuInstance instance)
    {
        instance = default;
        int pid = GpuInstance.None, eng = GpuInstance.None;
        bool is3D = false;

        if (s.StartsWith("pid_", StringComparison.Ordinal))
        {
            s = s[4..];
            if (!TakeInt(ref s, out pid) || !TakeLiteral(ref s, "_")) return false;
        }

        if (!TakeLiteral(ref s, "luid_0x") || !TakeHex32(ref s, out uint high)
            || !TakeLiteral(ref s, "_0x") || !TakeHex32(ref s, out uint low)
            || !TakeLiteral(ref s, "_phys_") || !TakeInt(ref s, out int phys))
            return false;

        if (!s.IsEmpty)
        {
            if (!TakeLiteral(ref s, "_eng_") || !TakeInt(ref s, out eng) || !TakeLiteral(ref s, "_engtype_"))
                return false;
            // The engine type is the rest of the name; only "3D" is the 3D engine.
            is3D = s.SequenceEqual("3D");
        }

        instance = new GpuInstance(pid, ((long)(int)high << 32) | low, phys, eng, is3D);
        return true;
    }

    private static bool TakeLiteral(ref ReadOnlySpan<char> s, ReadOnlySpan<char> literal)
    {
        if (!s.StartsWith(literal, StringComparison.Ordinal)) return false;
        s = s[literal.Length..];
        return true;
    }

    private static bool TakeInt(ref ReadOnlySpan<char> s, out int value)
    {
        int n = 0;
        while (n < s.Length && char.IsAsciiDigit(s[n])) n++;
        if (n == 0 || !int.TryParse(s[..n], NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            value = 0;
            return false;
        }
        s = s[n..];
        return true;
    }

    private static bool TakeHex32(ref ReadOnlySpan<char> s, out uint value)
    {
        int n = 0;
        while (n < s.Length && n < 8 && char.IsAsciiHexDigit(s[n])) n++;
        if (n == 0 || !uint.TryParse(s[..n], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value))
        {
            value = 0;
            return false;
        }
        s = s[n..];
        return true;
    }
}
