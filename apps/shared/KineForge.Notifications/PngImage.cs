// SPDX-License-Identifier: Apache-2.0
using System.Buffers.Binary;

namespace KineForge.Notifications;

/// <summary>Checks that bytes are a structurally valid PNG within <see cref="Spatial.Contracts.Limits"/>.
/// It walks every chunk, checks each CRC, requires IHDR first, at least one IDAT and IEND last.
/// Pixel data is not inflated here; the renderer decodes it and must still handle decode failure.</summary>
public static class PngImage
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool TryValidate(ReadOnlySpan<byte> data, int maxBytes, int maxSide,
        out int width, out int height, out string? error)
    {
        width = height = 0;
        error = null;
        if (data.Length > maxBytes) { error = $"image is larger than {maxBytes} bytes"; return false; }
        if (data.Length < Signature.Length + 25 + 12 || !data[..8].SequenceEqual(Signature))
        { error = "image is not a PNG"; return false; }

        int pos = 8;
        bool first = true, sawIdat = false, sawEnd = false;
        while (pos < data.Length)
        {
            if (data.Length - pos < 12) { error = "truncated PNG chunk"; return false; }
            uint len = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            if (len > int.MaxValue || len > (uint)(data.Length - pos - 12)) { error = "truncated PNG chunk"; return false; }
            var type = data.Slice(pos + 4, 4);
            var body = data.Slice(pos + 8, (int)len);
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(data[(pos + 8 + (int)len)..]);
            if (Crc32(type, body) != crc) { error = "PNG chunk CRC mismatch"; return false; }
            foreach (var c in type)
                if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))) { error = "invalid PNG chunk type"; return false; }

            if (first)
            {
                if (!type.SequenceEqual("IHDR"u8) || len != 13) { error = "PNG does not start with IHDR"; return false; }
                width = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(body), int.MaxValue);
                height = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(body[4..]), int.MaxValue);
                byte depth = body[8], color = body[9];
                if (body[10] != 0 || body[11] != 0 || body[12] > 1) { error = "unsupported PNG compression, filter or interlace"; return false; }
                if (!ValidDepth(color, depth)) { error = "invalid PNG bit depth / color type"; return false; }
                first = false;
            }
            else if (type.SequenceEqual("IHDR"u8)) { error = "duplicate IHDR"; return false; }
            else if (type.SequenceEqual("IDAT"u8)) sawIdat = true;
            else if (type.SequenceEqual("IEND"u8))
            {
                sawEnd = true;
                pos += 12 + (int)len;
                break;
            }
            pos += 12 + (int)len;
        }
        if (!sawIdat || !sawEnd) { error = "PNG has no image data or no IEND"; return false; }
        if (pos != data.Length) { error = "data after PNG IEND"; return false; }
        if (width <= 0 || height <= 0) { error = "PNG has zero size"; return false; }
        if (width > maxSide || height > maxSide) { error = $"image is larger than {maxSide}x{maxSide}"; return false; }
        return true;
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    /// <summary>CRC-32 as defined by the PNG specification (ISO 3309 / ITU-T V.42).</summary>
    internal static uint Crc32(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        uint c = 0xFFFFFFFFu;
        foreach (var x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (var x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    private static bool ValidDepth(byte color, byte depth) => color switch
    {
        0 => depth is 1 or 2 or 4 or 8 or 16,
        2 or 4 or 6 => depth is 8 or 16,
        3 => depth is 1 or 2 or 4 or 8,
        _ => false,
    };
}
