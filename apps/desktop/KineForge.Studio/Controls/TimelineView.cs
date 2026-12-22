// SPDX-License-Identifier: Apache-2.0
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace KineForge.Studio.Controls;

/// <summary>
/// Overview of an analysed recording: mean confidence, foot contact of both feet, frames with
/// joints in recovery, and markers. Click or drag to seek.
/// </summary>
public sealed class TimelineView : Control
{
    public static readonly StyledProperty<JsonObject?> AnalysisProperty = AvaloniaProperty.Register<TimelineView, JsonObject?>(nameof(Analysis));
    public static readonly StyledProperty<double> FrameProperty = AvaloniaProperty.Register<TimelineView, double>(nameof(Frame), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);
    public JsonObject? Analysis { get => GetValue(AnalysisProperty); set => SetValue(AnalysisProperty, value); }
    public double Frame { get => GetValue(FrameProperty); set => SetValue(FrameProperty, value); }
    static TimelineView()
    {
        AffectsRender<TimelineView>(AnalysisProperty, FrameProperty);
        ClipToBoundsProperty.OverrideDefaultValue<TimelineView>(true);
    }

    private double Count => Math.Max(1, Analysis?["frames"]?.GetValue<double>() ?? 1);
    private static IBrush B(string c, double o = 1) => new SolidColorBrush(Color.Parse(c), o);

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height;
        ctx.FillRectangle(B("#0D1015"), new Rect(Bounds.Size));
        if (Analysis?["timeline"] is not JsonArray t || t.Count == 0)
        {
            Text(ctx, "Open a recording to see its timeline", 10, h / 2 - 8);
            return;
        }
        double n = Count, laneY = h - 34, step = w / t.Count + 1;
        Point? prev = null;
        var line = new Pen(B("#A78BFA"), 1.5);
        foreach (var p in t)
        {
            double x = p!["frame"]!.GetValue<double>() / n * w;
            if (p["recovering"]!.GetValue<int>() > 0) ctx.FillRectangle(B("#E0605A", 0.35), new Rect(x, 0, step, laneY));
            for (int f = 0; f < 2; f++)
                if (p["contact"]![f]!.GetValue<int>() is var c && c > 0) ctx.FillRectangle(B(c == 3 ? "#3FB6A8" : "#E0A040"), new Rect(x, laneY + 4 + f * 14, step, 10));
            var q = new Point(x, 4 + (1 - p["confidence"]!.GetValue<double>()) * (laneY - 8));
            if (prev is { } a) ctx.DrawLine(line, a, q);
            prev = q;
        }
        foreach (var e in Analysis["events"]!.AsArray())
            if (e!["kind"]!.ToString() is not ("recovery" or "pose"))
                ctx.DrawLine(new Pen(B("#FFFFFF", 0.8), 1), new Point(e["frame"]!.GetValue<double>() / n * w, 0), new Point(e["frame"]!.GetValue<double>() / n * w, laneY));
        Text(ctx, "confidence", 4, 2); Text(ctx, "L", 2, laneY + 2); Text(ctx, "R", 2, laneY + 16);
        double cx = Frame / n * w;
        ctx.DrawLine(new Pen(Brushes.White, 1.5), new Point(cx, 0), new Point(cx, h));
    }

    private static void Text(DrawingContext ctx, string s, double x, double y) =>
        ctx.DrawText(new FormattedText(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Inter"), 10, B("#8592A3")), new Point(x, y));

    protected override void OnPointerPressed(PointerPressedEventArgs e) { e.Pointer.Capture(this); Seek(e); }
    protected override void OnPointerMoved(PointerEventArgs e) { if (e.Pointer.Captured == this) Seek(e); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) => e.Pointer.Capture(null);
    private void Seek(PointerEventArgs e) { if (Analysis != null) Frame = Math.Clamp(Math.Round(e.GetPosition(this).X / Bounds.Width * Count), 1, Count); }
}
