// SPDX-License-Identifier: Apache-2.0
// OSC 1.0 encoder/decoder (https://opensoundcontrol.stanford.edu/spec-1_0.html).
// Conventions follow the engine's outputs/generic-osc/osc.hpp: big-endian, 4-byte aligned,
// NUL-terminated padded strings, nested bundles accepted on decode with a depth limit.
using System.Buffers.Binary;
using System.Text;

namespace KineForge.Vrchat.Osc;

public static class OscCodec
{
    /// <summary>Largest packet we encode or accept. VRChat traffic is far below this.</summary>
    public const int MaxPacketBytes = 64 * 1024;
    const int MaxBundleDepth = 8;
    static readonly UTF8Encoding Utf8Strict = new(false, true);

    /// <summary>Address pattern rules for messages we send: '/'-separated, printable ASCII,
    /// none of the OSC pattern characters (we never send patterns).</summary>
    public static bool IsValidAddress(string address)
    {
        if (string.IsNullOrEmpty(address) || address[0] != '/' || address.Length > 1024) return false;
        foreach (char c in address)
        {
            if (c < 0x21 || c > 0x7E) return false;
            if (c is '#' or '*' or '?' or ',' or '[' or ']' or '{' or '}') return false;
        }
        if (address.Contains("//", StringComparison.Ordinal) || address.EndsWith('/') && address.Length > 1) return false;
        // No relative segments: OSC does not normalise them, but nothing we send should look like
        // it could reach another branch of the tree (for example /avatar/parameters/../tracking).
        foreach (var segment in address.Split('/'))
            if (segment is "." or "..") return false;
        return true;
    }

    public static byte[] Encode(OscMessage message)
    {
        if (!IsValidAddress(message.Address)) throw new ArgumentException($"Invalid OSC address '{message.Address}'.", nameof(message));
        using var ms = new MemoryStream(64);
        WritePaddedString(ms, Encoding.ASCII.GetBytes(message.Address));
        WritePaddedString(ms, Encoding.ASCII.GetBytes(message.TypeTags));
        Span<byte> b8 = stackalloc byte[8];
        foreach (var a in message.Arguments)
        {
            switch (a.Tag)
            {
                case 'i': BinaryPrimitives.WriteInt32BigEndian(b8, (int)a.Value!); ms.Write(b8[..4]); break;
                case 'f': BinaryPrimitives.WriteSingleBigEndian(b8, (float)a.Value!); ms.Write(b8[..4]); break;
                case 'h': BinaryPrimitives.WriteInt64BigEndian(b8, (long)a.Value!); ms.Write(b8); break;
                case 'd': BinaryPrimitives.WriteDoubleBigEndian(b8, (double)a.Value!); ms.Write(b8); break;
                case 's':
                    var s = (string)a.Value!;
                    if (s.Contains('\0')) throw new ArgumentException("OSC strings cannot contain NUL.", nameof(message));
                    WritePaddedString(ms, Utf8Strict.GetBytes(s));
                    break;
                case 'b':
                    var blob = (byte[])a.Value!;
                    BinaryPrimitives.WriteInt32BigEndian(b8, blob.Length); ms.Write(b8[..4]);
                    ms.Write(blob);
                    ms.Write(new byte[Pad(blob.Length)]);
                    break;
                case 'T': case 'F': case 'N': case 'I': break;
                default: throw new ArgumentException($"Unsupported OSC type tag '{a.Tag}'.", nameof(message));
            }
        }
        if (ms.Length > MaxPacketBytes) throw new ArgumentException("OSC message too large.", nameof(message));
        return ms.ToArray();
    }

    /// <summary>Decodes a packet (message or bundle). Returns false on malformed input; no exceptions.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> packet, List<OscMessage> output)
    {
        if (packet.Length > MaxPacketBytes) return false;
        int before = output.Count;
        if (DecodePacket(packet, output, 0)) return true;
        output.RemoveRange(before, output.Count - before);
        return false;
    }

    public static IReadOnlyList<OscMessage> Decode(ReadOnlySpan<byte> packet)
    {
        var list = new List<OscMessage>();
        if (!TryDecode(packet, list)) throw new FormatException("Malformed OSC packet.");
        return list;
    }

    static bool DecodePacket(ReadOnlySpan<byte> p, List<OscMessage> output, int depth)
    {
        if (p.Length < 4 || p.Length % 4 != 0) return false;
        if (p[0] == (byte)'#')
        {
            if (depth >= MaxBundleDepth || p.Length < 16 || !p[..8].SequenceEqual("#bundle\0"u8)) return false;
            int pos = 16; // "#bundle\0" + 8-byte timetag
            while (pos < p.Length)
            {
                if (pos + 4 > p.Length) return false;
                int size = BinaryPrimitives.ReadInt32BigEndian(p[pos..]);
                pos += 4;
                if (size <= 0 || size % 4 != 0 || pos + size > p.Length) return false;
                if (!DecodePacket(p.Slice(pos, size), output, depth + 1)) return false;
                pos += size;
            }
            return true;
        }
        if (p[0] != (byte)'/') return false;
        int at = 0;
        if (!ReadPaddedString(p, ref at, out var address)) return false;
        var args = new List<OscArgument>();
        if (at == p.Length) { output.Add(new OscMessage(address, args)); return true; } // no type tag string (old senders)
        if (!ReadPaddedString(p, ref at, out var tags) || tags.Length == 0 || tags[0] != ',') return false;
        for (int i = 1; i < tags.Length; i++)
        {
            char t = tags[i];
            switch (t)
            {
                case 'i': if (at + 4 > p.Length) return false; args.Add(OscArgument.Int(BinaryPrimitives.ReadInt32BigEndian(p[at..]))); at += 4; break;
                case 'f': if (at + 4 > p.Length) return false; args.Add(OscArgument.Float(BinaryPrimitives.ReadSingleBigEndian(p[at..]))); at += 4; break;
                case 'h': if (at + 8 > p.Length) return false; args.Add(OscArgument.Int64(BinaryPrimitives.ReadInt64BigEndian(p[at..]))); at += 8; break;
                case 't': if (at + 8 > p.Length) return false; args.Add(new OscArgument('t', BinaryPrimitives.ReadUInt64BigEndian(p[at..]))); at += 8; break;
                case 'd': if (at + 8 > p.Length) return false; args.Add(OscArgument.Double(BinaryPrimitives.ReadDoubleBigEndian(p[at..]))); at += 8; break;
                case 'c': case 'r': case 'm': if (at + 4 > p.Length) return false; args.Add(new OscArgument(t, BinaryPrimitives.ReadInt32BigEndian(p[at..]))); at += 4; break;
                case 's': case 'S':
                    if (!ReadPaddedString(p, ref at, out var s)) return false;
                    args.Add(new OscArgument(t, s));
                    break;
                case 'b':
                    if (at + 4 > p.Length) return false;
                    int n = BinaryPrimitives.ReadInt32BigEndian(p[at..]); at += 4;
                    if (n < 0 || at + n + Pad(n) > p.Length) return false;
                    args.Add(OscArgument.Blob(p.Slice(at, n).ToArray())); at += n + Pad(n);
                    break;
                case 'T': case 'F': case 'N': case 'I': args.Add(new OscArgument(t, null)); break;
                default: return false; // unknown tag: size unknown, cannot continue safely
            }
        }
        if (at != p.Length) return false;
        output.Add(new OscMessage(address, args));
        return true;
    }

    static int Pad(int n) => (4 - (n & 3)) & 3;

    static void WritePaddedString(Stream s, byte[] bytes)
    {
        s.Write(bytes);
        s.Write(new byte[4 - (bytes.Length & 3)]); // 1..4 NULs: always terminated
    }

    static bool ReadPaddedString(ReadOnlySpan<byte> p, ref int at, out string value)
    {
        value = "";
        int end = p[at..].IndexOf((byte)0);
        if (end < 0) return false;
        int total = (end + 4) & ~3;
        if (at + total > p.Length) return false;
        try { value = Utf8Strict.GetString(p.Slice(at, end)); }
        catch (DecoderFallbackException) { return false; }
        at += total;
        return true;
    }
}
