// SPDX-License-Identifier: Apache-2.0
using KineForge.Vrchat.Osc;

namespace KineForge.Vrchat.Tests;

public class OscCodecTests
{
    [Fact]
    public void RoundTripsAllArgumentTypes()
    {
        var msg = new OscMessage("/avatar/parameters/Test",
            OscArgument.Int(-42), OscArgument.Float(0.5f), OscArgument.String("héllo 世界 👋🏽"), OscArgument.Bool(true), OscArgument.Bool(false),
            OscArgument.Nil, OscArgument.Blob([1, 2, 3, 4, 5]), OscArgument.Int64(long.MinValue), OscArgument.Double(Math.PI));
        var bytes = OscCodec.Encode(msg);
        Assert.Equal(0, bytes.Length % 4);
        var back = Assert.Single(OscCodec.Decode(bytes));
        Assert.Equal(msg.Address, back.Address);
        Assert.Equal(msg.TypeTags, back.TypeTags);
        Assert.Equal(-42, back.Arguments[0].Value);
        Assert.Equal(0.5f, back.Arguments[1].Value);
        Assert.Equal("héllo 世界 👋🏽", back.Arguments[2].Value);
        Assert.True(back.Arguments[3].AsBool);
        Assert.False(back.Arguments[4].AsBool);
        Assert.Equal('N', back.Arguments[5].Tag);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, (byte[])back.Arguments[6].Value!);
        Assert.Equal(long.MinValue, back.Arguments[7].Value);
        Assert.Equal(Math.PI, back.Arguments[8].Value);
    }

    [Fact]
    public void EncodesChatboxInputExactly()
    {
        var bytes = OscCodec.Encode(new OscMessage("/chatbox/input", OscArgument.String("hi"), OscArgument.Bool(true), OscArgument.Bool(false)));
        var expected = "/chatbox/input\0\0,sTF\0\0\0\0hi\0\0"u8.ToArray();
        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void EncodesFloatBigEndian()
    {
        var bytes = OscCodec.Encode(new OscMessage("/a", OscArgument.Float(1f)));
        Assert.Equal(new byte[] { (byte)'/', (byte)'a', 0, 0, (byte)',', (byte)'f', 0, 0, 0x3F, 0x80, 0, 0 }, bytes);
    }

    [Fact]
    public void DecodesNestedBundles()
    {
        var inner = OscCodec.Encode(new OscMessage("/avatar/parameters/A", OscArgument.Int(1)));
        static byte[] Bundle(params byte[][] elements)
        {
            using var ms = new MemoryStream();
            ms.Write("#bundle\0"u8); ms.Write(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 });
            foreach (var e in elements) { ms.Write(new byte[] { 0, 0, (byte)(e.Length >> 8), (byte)e.Length }); ms.Write(e); }
            return ms.ToArray();
        }
        var packet = Bundle(inner, Bundle(inner, inner));
        Assert.Equal(3, OscCodec.Decode(packet).Count);
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { (byte)'/', (byte)'a', 0 })]                       // not 4-aligned
    [InlineData(new byte[] { (byte)'/', (byte)'a', (byte)'b', (byte)'c' })]     // no terminator
    [InlineData(new byte[] { (byte)'/', (byte)'a', 0, 0, (byte)',', (byte)'i', 0, 0 })] // missing int
    [InlineData(new byte[] { (byte)'/', (byte)'a', 0, 0, (byte)',', (byte)'s', 0, 0, 0xFF, 0xFE, 0, 0 })] // bad UTF-8
    [InlineData(new byte[] { (byte)'/', (byte)'a', 0, 0, (byte)',', (byte)'x', 0, 0 })] // unknown tag
    public void RejectsMalformedPackets(byte[] packet)
    {
        var list = new List<OscMessage>();
        Assert.False(OscCodec.TryDecode(packet, list));
        Assert.Empty(list);
    }

    [Theory]
    [InlineData("chatbox/input")]
    [InlineData("/has space")]
    [InlineData("/wild*card")]
    [InlineData("/a//b")]
    [InlineData("")]
    public void RejectsInvalidAddressesOnEncode(string address) =>
        Assert.Throws<ArgumentException>(() => OscCodec.Encode(new OscMessage(address)));

    [Fact]
    public void RejectsNulInStrings() =>
        Assert.Throws<ArgumentException>(() => OscCodec.Encode(new OscMessage("/chatbox/input", OscArgument.String("a\0b"))));
}

public class AddressSegmentTests
{
    [Theory]
    [InlineData("/avatar/parameters/../tracking/trackers/1/position")]
    [InlineData("/avatar/parameters/./X")]
    [InlineData("/avatar/parameters/X/")]
    public void RelativeOrTrailingSegmentsAreInvalid(string address) => Assert.False(OscCodec.IsValidAddress(address));
}
