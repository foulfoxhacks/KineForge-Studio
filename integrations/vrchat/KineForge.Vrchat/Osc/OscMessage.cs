// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Text;

namespace KineForge.Vrchat.Osc;

/// <summary>One OSC 1.0 argument. Tag is the OSC type tag; Value is null for T, F and N.</summary>
public readonly record struct OscArgument(char Tag, object? Value)
{
    public static OscArgument Int(int v) => new('i', v);
    public static OscArgument Float(float v) => new('f', v);
    public static OscArgument String(string v) => new('s', v ?? throw new ArgumentNullException(nameof(v)));
    public static OscArgument Bool(bool v) => new(v ? 'T' : 'F', null);
    public static OscArgument Nil => new('N', null);
    public static OscArgument Blob(byte[] v) => new('b', v ?? throw new ArgumentNullException(nameof(v)));
    public static OscArgument Int64(long v) => new('h', v);
    public static OscArgument Double(double v) => new('d', v);

    public bool IsBool => Tag is 'T' or 'F';
    public bool AsBool => Tag == 'T';

    public override string ToString() => Tag switch
    {
        'T' => "true",
        'F' => "false",
        'N' => "nil",
        'I' => "impulse",
        's' or 'S' => "\"" + (string)Value! + "\"",
        'b' => $"blob[{((byte[])Value!).Length}]",
        'f' => ((float)Value!).ToString("R", CultureInfo.InvariantCulture),
        'd' => ((double)Value!).ToString("R", CultureInfo.InvariantCulture),
        _ => Convert.ToString(Value, CultureInfo.InvariantCulture) ?? "",
    };
}

public sealed record OscMessage(string Address, IReadOnlyList<OscArgument> Arguments)
{
    public OscMessage(string address, params OscArgument[] args) : this(address, (IReadOnlyList<OscArgument>)args) { }

    public string TypeTags
    {
        get
        {
            var sb = new StringBuilder(Arguments.Count + 1).Append(',');
            foreach (var a in Arguments) sb.Append(a.Tag);
            return sb.ToString();
        }
    }

    public string FormatArguments() => string.Join(", ", Arguments.Select(a => a.ToString()));
}
