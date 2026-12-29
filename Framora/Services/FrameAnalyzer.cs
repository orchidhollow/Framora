using Framora.Models;
using SkiaSharp;

namespace Framora.Services;

public sealed record LoopCandidate(int Start, int End, double Error)
{
    public int Length => End - Start;
    public string Label => $"第 {Start + 1} – {End} 帧  ·  {Length} 帧";
}

internal sealed record FrameAnalysis(int[] Duplicates, int[] Jumps, LoopCandidate[] Loops)
{
    public int[] Selected(int count, bool loop, bool deduplicate)
    {
        var choice = loop ? Loops.FirstOrDefault() : null;
        return Enumerable.Range(choice?.Start ?? 0, choice?.Length ?? count)
            .Where(i => !deduplicate || i == (choice?.Start ?? 0) || !Duplicates.Contains(i)).ToArray();
    }
}

/// <summary>在预乘透明度的低分辨率帧上比较动作。只给候选，保留原图和原顺序。</summary>
internal static class FrameAnalyzer
{
    private const int Side = 32;
    private static byte[] Feature(byte[] image)
    {
        using var source = FrameProcessor.Decode(image);
        using var sample = source.Resize(new SKImageInfo(Side, Side, SKColorType.Rgba8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return sample.GetPixelSpan().ToArray();
    }

    private static double Difference(byte[] a, byte[] b)
    {
        int squared = 0;
        for (int i = 0; i < a.Length; ++i)
        {
            int delta = a[i] - b[i];
            squared += delta * delta;
        }
        return Math.Sqrt(squared / (double)a.Length);
    }

    private static double Median(double[] values)
    {
        if (values.Length == 0) return 0;
        Array.Sort(values);
        return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
    }

    public static FrameAnalysis Analyze(IReadOnlyList<byte[]> images, CancellationToken ct,
        double duplicateThreshold = 1.3, bool preferShort = true)
    {
        int count = images.Count;
        if (count is < 1 or > FrameRange.PreviewLimit) throw new ArgumentException("请在完整的序列帧预览中查找。");
        if (duplicateThreshold is < 0 or > 20) throw new ArgumentException("重复帧阈值无效。");
        var frames = images.Select(data => { ct.ThrowIfCancellationRequested(); return Feature(data); }).ToArray();
        var differences = new double[count, count];
        var steps = new double[count];
        var repeats = new List<int>();
        for (int i = 1; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            for (int j = 0; j < i; j++)
                differences[i, j] = differences[j, i] = Difference(frames[i], frames[j]);
            steps[i] = differences[i - 1, i];
            if (steps[i] <= duplicateThreshold) repeats.Add(i);
        }
        var variation = steps.Where(v => v > duplicateThreshold).ToArray();
        if (variation.Length == 0) return new(repeats.ToArray(), [], []);
        var typical = Median(variation);
        double baseline = Median(steps.Skip(1).ToArray());
        double deviation = Median(steps.Skip(1).Select(v => Math.Abs(v - baseline)).ToArray());
        double jumpThreshold = Math.Max(Math.Max(5, baseline * 2.4), baseline + deviation * 4.5);
        var jumps = new List<int>();
        for (int i = 1; i < count; ++i)
        {
            if (steps[i] <= jumpThreshold) continue;
            jumps.Add(i);
            if (i + 1 < count && steps[i + 1] > jumpThreshold && differences[i - 1, i + 1] < jumpThreshold)
                i++; // 单帧闪烁只标中间的异常帧。
        }

        var candidates = new List<LoopCandidate>();
        for (int start = 0; start + 3 < count; start++)
        {
            ct.ThrowIfCancellationRequested();
            int moving = 0;
            double peak = 0;
            for (int end = start + 1; end < count; end++)
            {
                if (steps[end] > duplicateThreshold) ++moving;
                peak = Math.Max(peak, differences[start, end]);
                // end 是与首帧匹配的下一周期首帧，成品中不重复它。
                if (end - start < 3 || moving < 3 || peak < Math.Max(2.5, Math.Max(duplicateThreshold * 1.5, typical * .96))) continue;
                var match = differences[start, end];
                if (match > Math.Max(duplicateThreshold, typical * 0.76)) continue;
                if (steps[end] > Math.Max(typical * 2.2, jumpThreshold)) continue;
                double next = end + 1 < count ? differences[start + 1, end + 1] : typical * 0.25;
                double previous = start > 0 ? differences[start - 1, end - 1] : typical * 0.25;
                var error = (match + 0.32 * next + 0.22 * previous) / typical + 0.6 * typical / peak;
                if (error < 1.2) candidates.Add(new(start, end, error));
            }
        }
        // 同一周期的相邻起点会非常多，给不同长度和不同片段留位置。
        List<LoopCandidate> loops = [];
        foreach (var candidate in candidates.OrderBy(c => c.Error +
                     (preferShort ? Math.Log(c.Length) * 0.24 : -Math.Log(c.Length) * 0.12)))
        {
            if (loops.Any(old => Math.Abs(candidate.Length - old.Length) <= 1 &&
                    Math.Abs(candidate.Start - old.Start) < Math.Max(old.Length, 4))) continue;
            loops.Add(candidate);
            if (loops.Count >= 6) break;
        }
        return new(repeats.ToArray(), jumps.ToArray(), loops.ToArray());
    }

    // 用整段非透明像素的并集决定取景窗口，防止逐帧裁切让角色脚底抖动。
    public static CanvasLayout Bounds(PreviewFrames images, int width, int height, int padding, CancellationToken ct)
    {
        int left = width, right = 0, top = height, bottom = 0;
        foreach (var data in images.Images)
        {
            using var frame = FrameProcessor.Decode(data);
            var pixels = frame.GetPixelSpan();
            int minX = frame.Width, minY = frame.Height, maxX = -1, maxY = -1;
            for (int y = 0; y < frame.Height; y++)
            {
                ct.ThrowIfCancellationRequested();
                for (int x = 0; x < frame.Width; ++x)
                {
                    if (pixels[y * frame.RowBytes + x * 4 + 3] <= 4) continue;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
            }
            if (maxX < 0) continue;
            left = Math.Min(left, minX * width / frame.Width);
            top = Math.Min(top, minY * height / frame.Height);
            right = Math.Max(right, (int)Math.Ceiling((maxX + 1d) * width / frame.Width));
            bottom = Math.Max(bottom, (int)Math.Ceiling((maxY + 1d) * height / frame.Height));
        }
        if (left >= right || top >= bottom) throw new ArgumentException("没有找到可见像素，请检查抠图参数。");
        left = Math.Max(0, left - padding); top = Math.Max(0, top - padding);
        right = Math.Min(width, right + padding); bottom = Math.Min(height, bottom + padding);
        int w = right - left, h = bottom - top;
        double scale = 100 / Math.Min(w / (double)width, h / (double)height);
        var layout = new CanvasLayout(w, h, scale, scale, (width - w) / 2d - left, (height - h) / 2d - top);
        layout.Validate();
        return layout;
    }
}
