// SPDX-License-Identifier: Apache-2.0
// Uses the real Windows imaging codecs.
using KineForge.Media.MediaSessions;
using KineForge.Spatial.Contracts;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Xunit;

namespace KineForge.Media.Tests;

public class ArtworkEncoderTests
{
    private static async Task<InMemoryRandomAccessStream> MakeImage(uint w, uint h, Guid encoderId, bool noise)
    {
        var pixels = new byte[w * h * 4];
        var rng = new Random(1);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (noise) rng.NextBytes(pixels.AsSpan(i, 3));
            else { pixels[i] = (byte)(i / 4 % w); pixels[i + 1] = 80; pixels[i + 2] = 160; }
            pixels[i + 3] = 255;
        }
        var stream = new InMemoryRandomAccessStream();
        var enc = await BitmapEncoder.CreateAsync(encoderId, stream);
        enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, pixels);
        await enc.FlushAsync();
        stream.Seek(0);
        return stream;
    }

    private static (uint W, uint H) PngSize(byte[] png)
    {
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        uint Be(int o) => (uint)(png[o] << 24 | png[o + 1] << 16 | png[o + 2] << 8 | png[o + 3]);
        return (Be(16), Be(20));
    }

    [Fact]
    public async Task Large_jpeg_is_scaled_to_max_side_as_png()
    {
        using var src = await MakeImage(1200, 800, BitmapEncoder.JpegEncoderId, noise: false);
        var png = await ArtworkEncoder.EncodeAsync(src, CancellationToken.None);
        Assert.NotNull(png);
        var (w, h) = PngSize(png);
        Assert.Equal((uint)Limits.MaxImageSide, w);
        Assert.Equal(341u, h);
        Assert.True(png.Length <= Limits.MaxImageBytes);
    }

    [Fact]
    public async Task Small_image_keeps_its_size()
    {
        using var src = await MakeImage(100, 60, BitmapEncoder.PngEncoderId, noise: false);
        var (w, h) = PngSize((await ArtworkEncoder.EncodeAsync(src, CancellationToken.None))!);
        Assert.Equal((100u, 60u), (w, h));
    }

    [Fact]
    public async Task Incompressible_image_is_shrunk_until_it_fits_the_byte_limit()
    {
        // 512x512 random noise as PNG is ~1 MB, above MaxImageBytes.
        using var src = await MakeImage(512, 512, BitmapEncoder.PngEncoderId, noise: true);
        var png = await ArtworkEncoder.EncodeAsync(src, CancellationToken.None);
        Assert.NotNull(png);
        Assert.True(png.Length <= Limits.MaxImageBytes);
        Assert.True(PngSize(png).W < 512);
    }

    [Fact]
    public async Task Undecodable_data_throws_and_empty_returns_null()
    {
        using var empty = new InMemoryRandomAccessStream();
        Assert.Null(await ArtworkEncoder.EncodeAsync(empty, CancellationToken.None));
        using var junk = new InMemoryRandomAccessStream();
        using (var w = new DataWriter(junk.GetOutputStreamAt(0))) { w.WriteBytes([1, 2, 3, 4, 5]); await w.StoreAsync(); await w.FlushAsync(); w.DetachStream(); }
        await Assert.ThrowsAnyAsync<Exception>(() => ArtworkEncoder.EncodeAsync(junk, CancellationToken.None));
    }
}
