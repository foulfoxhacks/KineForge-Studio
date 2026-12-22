// SPDX-License-Identifier: Apache-2.0
// Just enough DNS wire format (RFC 1035) for mDNS / DNS-SD (RFC 6762, RFC 6763):
// questions and PTR, SRV, TXT, A and AAAA records, with name compression on read.
using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace KineForge.Vrchat.Mdns;

public static class DnsType
{
    public const ushort A = 1, Ptr = 12, Txt = 16, Aaaa = 28, Srv = 33, Any = 255;
}

public sealed record DnsQuestion(string Name, ushort Type, bool UnicastResponse);

public sealed record DnsRecord(string Name, ushort Type, uint Ttl, bool CacheFlush, byte[] RData)
{
    public string? PtrTarget { get; init; }
    public (ushort Priority, ushort Weight, ushort Port, string Target)? Srv { get; init; }
    public IPAddress? Address { get; init; }
    public IReadOnlyList<string>? Txt { get; init; }
}

public sealed class DnsMessage
{
    public ushort Id { get; init; }
    public bool IsResponse { get; init; }
    public List<DnsQuestion> Questions { get; } = [];
    /// <summary>Answer, authority and additional records together.</summary>
    public List<DnsRecord> Records { get; } = [];

    const int MaxNameLength = 255;

    public static bool TryParse(ReadOnlySpan<byte> p, out DnsMessage message)
    {
        message = new DnsMessage();
        try { message = Parse(p); return true; }
        catch (Exception e) when (e is FormatException or ArgumentOutOfRangeException or IndexOutOfRangeException) { return false; }
    }

    static DnsMessage Parse(ReadOnlySpan<byte> p)
    {
        if (p.Length < 12 || p.Length > 9000) throw new FormatException("Bad DNS length.");
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(p[2..]);
        var m = new DnsMessage { Id = BinaryPrimitives.ReadUInt16BigEndian(p), IsResponse = (flags & 0x8000) != 0 };
        int qd = BinaryPrimitives.ReadUInt16BigEndian(p[4..]);
        int rr = BinaryPrimitives.ReadUInt16BigEndian(p[6..]) + BinaryPrimitives.ReadUInt16BigEndian(p[8..]) + BinaryPrimitives.ReadUInt16BigEndian(p[10..]);
        int at = 12;
        for (int i = 0; i < qd; i++)
        {
            string name = ReadName(p, ref at);
            Need(p, at, 4);
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(p[at..]);
            ushort cls = BinaryPrimitives.ReadUInt16BigEndian(p[(at + 2)..]);
            at += 4;
            m.Questions.Add(new DnsQuestion(name, type, (cls & 0x8000) != 0));
        }
        for (int i = 0; i < rr; i++)
        {
            string name = ReadName(p, ref at);
            Need(p, at, 10);
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(p[at..]);
            ushort cls = BinaryPrimitives.ReadUInt16BigEndian(p[(at + 2)..]);
            uint ttl = BinaryPrimitives.ReadUInt32BigEndian(p[(at + 4)..]);
            int len = BinaryPrimitives.ReadUInt16BigEndian(p[(at + 8)..]);
            at += 10;
            Need(p, at, len);
            int rdStart = at;
            var rdata = p.Slice(at, len).ToArray();
            at += len;
            if ((cls & 0x7FFF) != 1) continue; // IN only
            var rec = new DnsRecord(name, type, ttl, (cls & 0x8000) != 0, rdata);
            switch (type)
            {
                case DnsType.Ptr: { int a = rdStart; rec = rec with { PtrTarget = ReadName(p, ref a) }; break; }
                case DnsType.Srv:
                    {
                        if (len < 7) throw new FormatException("Short SRV.");
                        int a = rdStart + 6;
                        rec = rec with { Srv = (BinaryPrimitives.ReadUInt16BigEndian(p[rdStart..]), BinaryPrimitives.ReadUInt16BigEndian(p[(rdStart + 2)..]), BinaryPrimitives.ReadUInt16BigEndian(p[(rdStart + 4)..]), ReadName(p, ref a)) };
                        break;
                    }
                case DnsType.A when len == 4: rec = rec with { Address = new IPAddress(rdata) }; break;
                case DnsType.Aaaa when len == 16: rec = rec with { Address = new IPAddress(rdata) }; break;
                case DnsType.Txt:
                    {
                        var list = new List<string>();
                        for (int k = 0; k < rdata.Length;) { int l = rdata[k++]; if (k + l > rdata.Length) break; list.Add(Encoding.UTF8.GetString(rdata, k, l)); k += l; }
                        rec = rec with { Txt = list };
                        break;
                    }
            }
            m.Records.Add(rec);
        }
        return m;
    }

    static void Need(ReadOnlySpan<byte> p, int at, int n) { if (at < 0 || n < 0 || at + n > p.Length) throw new FormatException("Truncated DNS message."); }

    static string ReadName(ReadOnlySpan<byte> p, ref int at)
    {
        var sb = new StringBuilder();
        int pos = at, jumps = 0;
        bool jumped = false;
        while (true)
        {
            Need(p, pos, 1);
            int len = p[pos];
            if ((len & 0xC0) == 0xC0)
            {
                Need(p, pos, 2);
                if (++jumps > 32) throw new FormatException("DNS name pointer loop.");
                int target = ((len & 0x3F) << 8) | p[pos + 1];
                if (!jumped) at = pos + 2;
                jumped = true;
                pos = target;
                continue;
            }
            if ((len & 0xC0) != 0) throw new FormatException("Unsupported DNS label type.");
            pos++;
            if (len == 0) break;
            Need(p, pos, len);
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.UTF8.GetString(p.Slice(pos, len)));
            if (sb.Length > MaxNameLength) throw new FormatException("DNS name too long.");
            pos += len;
        }
        if (!jumped) at = pos;
        return sb.ToString();
    }

    // ---- writing (no compression; mDNS messages here are small) ----

    public static byte[] BuildQuery(ushort id, IEnumerable<DnsQuestion> questions)
    {
        var w = new Writer();
        var qs = questions.ToList();
        w.U16(id); w.U16(0); w.U16((ushort)qs.Count); w.U16(0); w.U16(0); w.U16(0);
        foreach (var q in qs) { w.Name(q.Name); w.U16(q.Type); w.U16((ushort)(1 | (q.UnicastResponse ? 0x8000 : 0))); }
        return w.ToArray();
    }

    /// <summary>An authoritative response. Questions are echoed only for legacy unicast replies.</summary>
    public static byte[] BuildResponse(ushort id, IReadOnlyList<DnsQuestion> echo, IReadOnlyList<DnsRecord> answers)
    {
        var w = new Writer();
        w.U16(id); w.U16(0x8400); w.U16((ushort)echo.Count); w.U16((ushort)answers.Count); w.U16(0); w.U16(0);
        foreach (var q in echo) { w.Name(q.Name); w.U16(q.Type); w.U16(1); }
        foreach (var r in answers)
        {
            w.Name(r.Name); w.U16(r.Type); w.U16((ushort)(1 | (r.CacheFlush ? 0x8000 : 0))); w.U32(r.Ttl);
            var rd = new Writer();
            switch (r.Type)
            {
                case DnsType.Ptr: rd.Name(r.PtrTarget!); break;
                case DnsType.Srv: { var s = r.Srv!.Value; rd.U16(s.Priority); rd.U16(s.Weight); rd.U16(s.Port); rd.Name(s.Target); break; }
                case DnsType.A: case DnsType.Aaaa: rd.Bytes(r.Address!.GetAddressBytes()); break;
                case DnsType.Txt:
                    foreach (var t in r.Txt ?? []) { var b = Encoding.UTF8.GetBytes(t); if (b.Length > 255) throw new ArgumentException("TXT string too long."); rd.U8((byte)b.Length); rd.Bytes(b); }
                    if (r.Txt is null || r.Txt.Count == 0) rd.U8(0);
                    break;
                default: rd.Bytes(r.RData); break;
            }
            var bytes = rd.ToArray();
            w.U16((ushort)bytes.Length); w.Bytes(bytes);
        }
        return w.ToArray();
    }

    sealed class Writer
    {
        readonly MemoryStream _s = new();
        public void U8(byte v) => _s.WriteByte(v);
        public void U16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); _s.Write(b); }
        public void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); _s.Write(b); }
        public void Bytes(byte[] b) => _s.Write(b);
        public void Name(string name)
        {
            foreach (var label in name.TrimEnd('.').Split('.'))
            {
                var b = Encoding.UTF8.GetBytes(label);
                if (b.Length is 0 or > 63) throw new ArgumentException($"Bad DNS label in '{name}'.");
                U8((byte)b.Length); Bytes(b);
            }
            U8(0);
        }
        public byte[] ToArray() => _s.ToArray();
    }
}
