// SPDX-License-Identifier: Apache-2.0
// INPUT-02: from an overlay hit (UV) to the pixel on the captured source and the desktop.
namespace KineForge.Spatial.Core;

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public bool Contains(int x, int y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
}

public readonly record struct PixelPoint(int X, int Y);

public static class HitMapping
{
    /// <summary>
    /// Maps an OpenVR intersection UV to physical desktop pixels.
    /// </summary>
    /// <param name="u">0 = left edge of the overlay texture bounds.</param>
    /// <param name="v">As OpenVR reports it. With <paramref name="vFromBottom"/> (OpenVR's convention
    /// for overlay intersections) 0 is the bottom edge.</param>
    /// <param name="crop">Part of the captured frame shown on the surface, in frame pixels.</param>
    /// <param name="frameWidth">Captured frame size in pixels (before any GPU scaling).</param>
    /// <param name="sourceOnDesktop">Where the captured content is on the virtual desktop, in physical
    /// pixels (window: DWM extended frame bounds; display: monitor rectangle). May have negative origin.</param>
    /// <returns>null when the hit is outside the content.</returns>
    public static PixelPoint? ToDesktop(float u, float v, bool vFromBottom, PixelRect crop, int frameWidth, int frameHeight, PixelRect sourceOnDesktop)
    {
        if (!float.IsFinite(u) || !float.IsFinite(v) || u < 0 || u > 1 || v < 0 || v > 1) return null;
        if (frameWidth <= 0 || frameHeight <= 0 || crop.Width <= 0 || crop.Height <= 0) return null;
        float vy = vFromBottom ? 1f - v : v;
        // Frame pixel under the hit.
        double fx = crop.X + u * crop.Width;
        double fy = crop.Y + vy * crop.Height;
        // Frame pixels to desktop pixels. WGC frames are physical pixels, so the factor is 1 unless the
        // source changed size since the frame was captured.
        double sx = sourceOnDesktop.Width / (double)frameWidth;
        double sy = sourceOnDesktop.Height / (double)frameHeight;
        int x = sourceOnDesktop.X + (int)Math.Floor(fx * sx);
        int y = sourceOnDesktop.Y + (int)Math.Floor(fy * sy);
        x = Math.Clamp(x, sourceOnDesktop.X, sourceOnDesktop.X + sourceOnDesktop.Width - 1);
        y = Math.Clamp(y, sourceOnDesktop.Y, sourceOnDesktop.Y + sourceOnDesktop.Height - 1);
        return new PixelPoint(x, y);
    }

    /// <summary>SendInput absolute coordinates (0..65535 across the virtual desktop).</summary>
    public static (int x, int y) ToSendInputAbsolute(PixelPoint p, PixelRect virtualDesktop)
    {
        // Microsoft's formula: maps pixel centres so the last pixel is reachable.
        int nx = (int)Math.Round((p.X - virtualDesktop.X) * 65535.0 / Math.Max(1, virtualDesktop.Width - 1));
        int ny = (int)Math.Round((p.Y - virtualDesktop.Y) * 65535.0 / Math.Max(1, virtualDesktop.Height - 1));
        return (Math.Clamp(nx, 0, 65535), Math.Clamp(ny, 0, 65535));
    }

    /// <summary>Overlay height in meters for a width, from the shown content's aspect ratio.</summary>
    public static float HeightFor(float widthMeters, PixelRect crop) =>
        crop.Width <= 0 ? widthMeters : widthMeters * crop.Height / crop.Width;
}
