// SPDX-License-Identifier: Apache-2.0
// HUD-01, CAP-09: CPU-drawn panels (SkiaSharp) uploaded to a GPU texture only when their content changes.
using SkiaSharp;
using Vortice.Direct3D11;

namespace KineForge.Spatial.Gfx;

internal sealed class PanelCanvas : IDisposable
{
    private readonly GraphicsDevice _gfx;
    private readonly SKBitmap _bitmap;
    public ID3D11Texture2D Texture { get; }
    public int Width { get; }
    public int Height { get; }
    public SKCanvas Canvas { get; }

    public PanelCanvas(GraphicsDevice gfx, int width, int height)
    {
        _gfx = gfx; Width = width; Height = height;
        _bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        Canvas = new SKCanvas(_bitmap);
        Texture = gfx.CreateOverlayTexture(width, height);
    }

    /// <summary>Copies the bitmap to the GPU texture.</summary>
    public void Upload()
    {
        Canvas.Flush();
        _gfx.Context.UpdateSubresource(Texture, 0, null, _bitmap.GetPixels(), (uint)_bitmap.RowBytes, 0);
    }

    public void Dispose()
    {
        Canvas.Dispose();
        _bitmap.Dispose();
        Texture.Dispose();
    }
}

/// <summary>Original KineForge Spatial look: dark glass, teal accent, large type for reading in a headset.</summary>
internal static class Theme
{
    public static readonly SKColor Background = new(0x14, 0x18, 0x1F, 0xF0);
    public static readonly SKColor Surface = new(0x1E, 0x24, 0x2E, 0xFF);
    public static readonly SKColor SurfaceHover = new(0x2A, 0x33, 0x40, 0xFF);
    public static readonly SKColor Accent = new(0x2E, 0xC4, 0xB6, 0xFF);
    public static readonly SKColor Warn = new(0xF2, 0xB1, 0x34, 0xFF);
    public static readonly SKColor Error = new(0xE5, 0x5B, 0x5B, 0xFF);
    public static readonly SKColor Text = new(0xEE, 0xF2, 0xF6, 0xFF);
    public static readonly SKColor Muted = new(0x93, 0x9E, 0xAD, 0xFF);

    public static SKTypeface Face { get; } = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal) ?? SKTypeface.Default;
    public static SKTypeface Bold { get; } = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;

    public static SKPaint Fill(SKColor c) => new() { Color = c, IsAntialias = true, Style = SKPaintStyle.Fill };
    public static SKPaint Stroke(SKColor c, float w) => new() { Color = c, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w };
    public static SKPaint TextPaint(SKColor c, float size, bool bold = false) => new() { Color = c, IsAntialias = true, TextSize = size, Typeface = bold ? Bold : Face, SubpixelText = true };

    public static void DrawText(SKCanvas c, string text, float x, float y, float size, SKColor color, bool bold = false, float maxWidth = 0)
    {
        using var p = TextPaint(color, size, bold);
        if (maxWidth > 0 && p.MeasureText(text) > maxWidth)
        {
            while (text.Length > 1 && p.MeasureText(text + "…") > maxWidth) text = text[..^1];
            text += "…";
        }
        c.DrawText(text, x, y, p);
    }
}
