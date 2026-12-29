using Framora.Models;
using SkiaSharp;

namespace Framora.Services;

/// <summary>预览与原尺寸导出共用的纯色背景处理器。按整段统一底色，避免逐帧跳色。</summary>
internal static class FrameProcessor
{
    internal static SKBitmap Decode(byte[] encoded)
    {
        using var source = new SKMemoryStream(encoded);
        using var codec = SKCodec.Create(source);
        if (codec == null || codec.Info.Width < 1 || codec.Info.Height < 1 ||
            (long)codec.Info.Width * codec.Info.Height > 64_000_000)
            throw new InvalidDataException("请使用能正常读取且不超过 6400 万像素的图片。");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        return SKBitmap.Decode(codec, info) ?? throw new InvalidDataException("无法读取图片。");
    }

    internal static byte[] Png(SKBitmap bitmap)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidDataException("无法编码 PNG 图片。");
        return data.ToArray();
    }

    internal static byte[] FitPng(byte[] source, int width, int height)
    {
        using var original = Decode(source);
        if (original.Width == width && original.Height == height)
            return Png(original);
        using var scaled = original.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        return Png(scaled);
    }

    public static BackgroundKey Detect(IReadOnlyList<byte[]> frames)
    {
        if (frames.Count == 0) throw new ArgumentException("请先生成预览。");
        var colors = new List<SKColor>();
        var bins = new Dictionary<int, int>();
        foreach (int n in new[] { 0, frames.Count / 3, frames.Count * 2 / 3, frames.Count - 1 }.Distinct())
        {
            using var bitmap = Decode(frames[n]);
            void Sample(int x, int y)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.Alpha < 128) return;
                colors.Add(c);
                var bin = ((c.Red >> 4) << 8) + ((c.Green >> 4) << 4) + (c.Blue >> 4);
                bins[bin] = bins.GetValueOrDefault(bin) + 1;
            }
            int left = bitmap.Width / 80, top = bitmap.Height / 80;
            int right = bitmap.Width - 1 - left, bottom = bitmap.Height - 1 - top;
            for (int x = left; x <= right; x += Math.Max(1, bitmap.Width / 100))
            { Sample(x, top); Sample(x, bottom); }
            for (int y = top; y <= bottom; y += Math.Max(1, bitmap.Height / 100))
            { Sample(left, y); Sample(right, y); }
        }
        if (bins.Count == 0) throw new InvalidOperationException("画面边缘已经透明，可直接导出 PNG。");
        int peak = bins.MaxBy(x => x.Value).Key;
        var close = colors.Where(c => Math.Abs(c.Red - ((peak >> 8) * 16 + 8)) <= 22 &&
            Math.Abs(c.Green - (((peak >> 4) & 15) * 16 + 8)) <= 22 &&
            Math.Abs(c.Blue - ((peak & 15) * 16 + 8)) <= 22).ToList();
        return new((byte)Math.Round(close.Average(c => c.Red)), (byte)Math.Round(close.Average(c => c.Green)),
            (byte)Math.Round(close.Average(c => c.Blue)));
    }

    public static byte[] RemoveBackground(byte[] image, BackgroundKey key, CancellationToken ct)
    {
        key.Validate();
        using var frame = Decode(image);
        var pixels = frame.GetPixelSpan();
        int w = frame.Width, h = frame.Height;
        var connected = key.EdgeOnly ? ConnectedMask(pixels, w, h, key, ct) : null;
        for (int y = 0; y < h; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < w; x++)
            {
                int n = y * w + x, i = n * 4;
                if (connected != null && !connected[n]) continue;
                int d = Distance(pixels, i, key);
                if (d <= key.Tolerance)
                {
                    pixels.Slice(i, 4).Clear();
                }
                else if (d < key.Tolerance + key.Feather)
                {
                    int alpha = (d - key.Tolerance) * 255 / key.Feather;
                    pixels[i] = Unmix(pixels[i], key.R, alpha);
                    pixels[i+1] = Unmix(pixels[i+1], key.G, alpha);
                    pixels[i+2] = Unmix(pixels[i+2], key.B, alpha);
                    pixels[i+3] = (byte)((pixels[i+3] * alpha + 127) / 255);
                }
            }
        }
        if (key.Despill && key.Feather > 0) SuppressSpill(pixels, w, h, key, ct);
        frame.NotifyPixelsChanged();
        return Png(frame);
    }

    // 仅处理紧邻透明背景、受绿幕或蓝幕污染的像素，保留主体内部的原色。
    private static void SuppressSpill(Span<byte> pixels, int w, int h, BackgroundKey key, CancellationToken ct)
    {
        int channel = key.G > key.B ? 1 : 2;
        int dominance = channel == 1 ? key.G - Math.Max(key.R, key.B) : key.B - Math.Max(key.R, key.G);
        if (dominance < 65) return;
        for (int y = 1; y < h - 1; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 1; x < w - 1; x++)
            {
                int i = (y * w + x) * 4;
                if (pixels[i + 3] == 0) continue;
                int other = Math.Max(pixels[i], pixels[i + 3 - channel]);
                int excess = pixels[i + channel] - other;
                if (excess < 14) continue;
                int up = i - w * 4, down = i + w * 4;
                if (pixels[i - 1] > 20 && pixels[i + 7] > 20 && pixels[up + 3] > 20 && pixels[down + 3] > 20 &&
                    pixels[up - 1] > 20 && pixels[up + 7] > 20 && pixels[down - 1] > 20 && pixels[down + 7] > 20) continue;
                int alpha = Math.Clamp(255 - excess * 255 / dominance, 1, 255);
                pixels[i + channel] = (byte)other;
                // 已经柔化过的边缘只校正颜色，避免再次衰减原有透明度。
                if (pixels[i + 3] == 255) pixels[i + 3] = (byte)alpha;
            }
        }
    }

    private static byte Unmix(int mixed, int background, int alpha) =>
        (byte)Math.Clamp(background + (mixed - background) * 255 / Math.Max(1, alpha), 0, 255);

    private static int Distance(ReadOnlySpan<byte> pixels, int i, BackgroundKey key) =>
        Math.Max(Math.Abs(pixels[i] - key.R), Math.Max(Math.Abs(pixels[i + 1] - key.G), Math.Abs(pixels[i + 2] - key.B)));

    private static bool[] ConnectedMask(ReadOnlySpan<byte> pixels, int w, int h, BackgroundKey key, CancellationToken ct)
    {
        var mask = new bool[w * h];
        var queue = new Queue<int>();
        void Visit(int n, ReadOnlySpan<byte> data)
        {
            if (mask[n] || (data[n * 4 + 3] > 0 && Distance(data, n * 4, key) > key.Tolerance + key.Feather)) return;
            mask[n] = true;
            queue.Enqueue(n);
        }
        for (int x = 0; x < w; x++) { Visit(x, pixels); Visit((h - 1) * w + x, pixels); }
        for (int y = 0; y < h; y++) { Visit(y * w, pixels); Visit(y * w + w - 1, pixels); }
        while (queue.TryDequeue(out int p))
        {
            if ((p & 4095) == 0) ct.ThrowIfCancellationRequested();
            if (p % w > 0) Visit(p - 1, pixels);
            if (p % w + 1 < w) Visit(p + 1, pixels);
            if (p >= w) Visit(p - w, pixels);
            if (p < w * (h - 1)) Visit(p + w, pixels);
        }
        return mask;
    }

    internal static PreviewFrames Preview(PreviewFrames original, FrameEdits edits, CancellationToken ct)
    {
        edits.Validate(original.Images.Count);
        var images = new List<byte[]>();
        for (int n = 0; n < edits.Count(original.Images.Count); n++)
        {
            ct.ThrowIfCancellationRequested();
            int i = edits.SourceIndex(n);
            byte[] bytes = original.Images[i];
            if (edits.Patches?.TryGetValue(i, out var patch) == true)
            {
                using var bitmap = Decode(bytes);
                bytes = FitPng(patch, bitmap.Width, bitmap.Height);
            }
            images.Add(edits.Key == null ? bytes : RemoveBackground(bytes, edits.Key, ct));
        }
        return new PreviewFrames(original.Range, images);
    }
}
