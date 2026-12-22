// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace KineForge.Media.MediaSessions;

/// <summary>Re-encodes album art as PNG no larger than <see cref="Limits.MaxImageSide"/> on its longest
/// side and <see cref="Limits.MaxImageBytes"/> in size, using the Windows imaging codecs.</summary>
internal static class ArtworkEncoder
{
    /// <summary>Source images larger than this are not decoded.</summary>
    public const ulong MaxSourceBytes = 32UL * 1024 * 1024;
    private const int MinSide = 32;

    /// <summary>Returns the PNG, or null when the image is missing, undecodable or cannot be made to fit.</summary>
    public static async Task<byte[]?> EncodeAsync(IRandomAccessStream source, CancellationToken ct)
    {
        if (source.Size == 0 || source.Size > MaxSourceBytes) return null;
        var decoder = await BitmapDecoder.CreateAsync(source).AsTask(ct).ConfigureAwait(false);
        uint w = decoder.PixelWidth, h = decoder.PixelHeight;
        if (w == 0 || h == 0) return null;

        double scale = Math.Min(1.0, (double)Limits.MaxImageSide / Math.Max(w, h));
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            uint tw = Math.Max(1u, (uint)Math.Round(w * scale)), th = Math.Max(1u, (uint)Math.Round(h * scale));
            var png = await EncodeScaledAsync(decoder, tw, th, ct).ConfigureAwait(false);
            if (png.Length <= Limits.MaxImageBytes) return png;
            if (Math.Max(tw, th) <= MinSide) return null;
            scale *= 0.7;
        }
    }

    private static async Task<byte[]> EncodeScaledAsync(BitmapDecoder decoder, uint width, uint height, CancellationToken ct)
    {
        var transform = new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(ct).ConfigureAwait(false);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(ct).ConfigureAwait(false);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, width, height, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);
        return await ReadAllAsync(output, ct).ConfigureAwait(false);
    }

    internal static async Task<byte[]> ReadAllAsync(IRandomAccessStream stream, CancellationToken ct)
    {
        var size = checked((uint)stream.Size);
        using var input = stream.GetInputStreamAt(0);
        using var reader = new DataReader(input);
        await reader.LoadAsync(size).AsTask(ct).ConfigureAwait(false);
        var bytes = new byte[size];
        reader.ReadBytes(bytes);
        return bytes;
    }
}
