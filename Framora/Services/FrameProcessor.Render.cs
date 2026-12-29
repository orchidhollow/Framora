using Framora.Models;
using SkiaSharp;

namespace Framora.Services;

internal static partial class FrameProcessor
{
    // 帧号基于原始采样序列，挑帧、倒序后仍会找到正确的修正、画笔和局部参数。
    public static byte[] Render(byte[] original, int index, FrameEdits edits, bool preview, CancellationToken ct,
        bool compact = false)
    {
        var layer = edits.LayerAt(index);
        var key = edits.KeyAt(index);
        var grade = layer?.Grade ?? edits.Grade;
        var patch = edits.Patches?.GetValueOrDefault(index);
        if (patch == null && key == null && grade == null && edits.Canvas == null && layer?.Strokes == null)
            return original;
        ct.ThrowIfCancellationRequested();
        if (patch != null)
        {
            using var size = Decode(original);
            original = FitPng(patch, size.Width, size.Height);
        }
        using var frame = Decode(original);
        var raw = layer?.Strokes?.Any(s => s.Restore) == true ? frame.GetPixelSpan().ToArray() : null;
        if (key != null) KeyPixels(frame, key, ct);
        if (layer?.Strokes != null)
            foreach (var stroke in layer.Strokes)
                PaintMask(frame, raw, stroke, ct);
        if (grade != null) GradePixels(frame, grade, ct);
        if (edits.Canvas is { } layout)
            return ComposeCanvas(frame, layout, preview, compact, ct);
        return Png(frame);
    }

    private static void PaintMask(SKBitmap bitmap, byte[]? source, MaskStroke stroke, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int width = bitmap.Width, height = bitmap.Height;
        using var mask = new SKBitmap(width, height, SKColorType.Alpha8, SKAlphaType.Premul);
        float diameter = (float)(Math.Min(width, height) * stroke.Diameter);
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1, diameter),
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round,
            Color = SKColors.White.WithAlpha((byte)Math.Round(stroke.Strength * 255)), IsAntialias = true
        };
        SKPoint ToPixel(BrushPoint point) => new((float)(point.X * width), (float)(point.Y * height));
        using (var canvas = new SKCanvas(mask))
        {
            canvas.Clear(SKColors.Transparent);
            using var path = new SKPath();
            var start = ToPixel(stroke.Points[0]);
            if (stroke.Points.Length == 1) canvas.DrawPoint(start, paint);
            else
            {
                path.MoveTo(start);
                for (int i = 1; i < stroke.Points.Length; i++) path.LineTo(ToPixel(stroke.Points[i]));
                canvas.DrawPath(path, paint);
            }
        }
        var pixels = bitmap.GetPixelSpan();
        var weights = mask.GetPixelSpan();
        for (int y = 0; y < height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int w = weights[mask.RowBytes * y + x];
                if (w == 0) continue;
                int i = (y * width + x) * 4;
                if (!stroke.Restore)
                {
                    pixels[i + 3] = (byte)((pixels[i + 3] * (255 - w) + 127) / 255);
                    if (pixels[i + 3] == 0) pixels.Slice(i, 3).Clear();
                    continue;
                }
                int a = pixels[i + 3] * (255 - w);
                int b = source![i + 3] * w;
                if (a + b == 0) continue;
                for (var c = 0; c < 3; c++)
                    pixels[i + c] = (byte)((pixels[i + c] * a + source[i + c] * b + (a + b) / 2) / (a + b));
                pixels[i + 3] = (byte)((a + b + 127) / 255);
            }
        }
        bitmap.NotifyPixelsChanged();
    }

    private static void GradePixels(SKBitmap bitmap, ColorGrade grade, CancellationToken ct)
    {
        grade.Validate();
        var pixels = bitmap.GetPixelSpan();
        byte Tone(byte c) => (byte)Math.Clamp((int)Math.Round((c - 127.5) * grade.Contrast / 100 + 127.5
            + grade.Brightness * 2.55), 0, 255);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if ((i & 65535) == 0) ct.ThrowIfCancellationRequested();
            if (pixels[i + 3] == 0) continue;
            var rgb = new SKColor(pixels[i], pixels[i + 1], pixels[i + 2]);
            if (grade.Hue != 0 || grade.Saturation != 100)
            {
                rgb.ToHsv(out var h, out var s, out var v);
                rgb = SKColor.FromHsv((h + grade.Hue + 360) % 360, Math.Min(100f, s * grade.Saturation / 100), v);
            }
            pixels[i] = Tone(rgb.Red);
            pixels[i + 1] = Tone(rgb.Green);
            pixels[i + 2] = Tone(rgb.Blue);
            pixels[i + 3] = (byte)((pixels[i + 3] * grade.Opacity + 50) / 100);
        }
        bitmap.NotifyPixelsChanged();
    }

    private static byte[] ComposeCanvas(SKBitmap input, CanvasLayout layout, bool preview, bool compact, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        layout.Validate();
        double factor = preview ? Math.Min(1d,
            Math.Min((compact ? 480d : 832d) / layout.Width, (compact ? 270d : 468d) / layout.Height)) : 1;
        int width = Math.Max(1, (int)Math.Round(layout.Width * factor));
        int height = Math.Max(1, (int)Math.Round(layout.Height * factor));
        using var result = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var (left, top, w, h) = layout.Placement(input.Width, input.Height);
        using (var canvas = new SKCanvas(result))
        using (var image = SKImage.FromBitmap(input))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / (float)layout.Width, height / (float)layout.Height);
            canvas.Translate((float)(left + (layout.MirrorX ? w : 0)), (float)(top + (layout.MirrorY ? h : 0)));
            canvas.Scale(layout.MirrorX ? -1 : 1, layout.MirrorY ? -1 : 1);
            canvas.DrawImage(image, SKRect.Create((float)w, (float)h), new SKSamplingOptions(
                layout.PixelArt ? SKFilterMode.Nearest : SKFilterMode.Linear, SKMipmapMode.None));
        }
        return Png(result);
    }

    internal static int Sample(byte[] data, BrushPoint point)
    {
        using var bitmap = Decode(data);
        var c = bitmap.GetPixel(Math.Clamp((int)(point.X * bitmap.Width), 0, bitmap.Width - 1),
            Math.Clamp((int)(point.Y * bitmap.Height), 0, bitmap.Height - 1));
        if (c.Alpha == 0) throw new InvalidOperationException("这个点已经完全透明，请尝试其他颜色。");
        return (c.Red << 16) | (c.Green << 8) | c.Blue;
    }
}
