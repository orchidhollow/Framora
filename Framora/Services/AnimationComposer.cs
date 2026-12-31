using Framora.Models;
using SkiaSharp;

namespace Framora.Services;

internal sealed record AnimationSheet(byte[][] Frames, BackgroundKey? Key, byte[] Contact,
    int Rate = AnimationComposer.Fps, string? ActionId = null);

/// <summary>按行切分动作图，生成适合取帧的无声视频。</summary>
internal static class AnimationComposer
{
    public const int Fps = 9;

    internal static AnimationSheet Prepare(byte[] encoded, CancellationToken ct)
    {
        using var raw = FrameProcessor.Decode(encoded);
        if (raw.Width < 96 || raw.Height < 96) throw new InvalidDataException("动作图尺寸太小，请使用清晰的九宫格图。");
        using var sheet = new SKBitmap(raw.Width, raw.Height);
        using (var canvas = new SKCanvas(sheet))
        {
            canvas.Clear(SKColors.Lime);
            canvas.DrawBitmap(raw, 0, 0);
        }
        var chroma = FrameProcessor.Detect([FrameProcessor.Png(sheet)]);
        var plate = new SKColor(chroma.R, chroma.G, chroma.B);
        int[] horizontal = new int[sheet.Width], vertical = new int[sheet.Height];
        var pixels = sheet.Pixels;
        for (int y = 0; y < sheet.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < sheet.Width; x++)
            {
                var c = pixels[y * sheet.Width + x];
                if (Close(c, plate)) continue;
                horizontal[x]++;
                vertical[y]++;
            }
        }
        var xs = Cuts(horizontal, sheet.Height);
        var ys = Cuts(vertical, sheet.Width);
        int side = Math.Clamp((int)Math.Round(Math.Max(sheet.Width, sheet.Height) / 6d) * 2, 64, 768);
        byte[][] images = new byte[9][];
        using var contact = new SKBitmap(768, 768);
        using var contactCanvas = new SKCanvas(contact);
        contactCanvas.Clear(plate);
        var scale = Math.Min(1f, (side - 2f) / Math.Max(Largest(xs), Largest(ys)));
        for (int n = 0; n < 9; n++)
        {
            ct.ThrowIfCancellationRequested();
            int row = n / 3, col = n % 3;
            var src = new SKRectI(xs[col], ys[row], xs[col + 1], ys[row + 1]);
            int visible = 0;
            for (int y = src.Top; y < src.Bottom; y++)
                for (int x = src.Left; x < src.Right; x++)
                    if (!Close(pixels[y * sheet.Width + x], plate)) visible++;
            if (visible < src.Width * src.Height / 500)
                throw new InvalidDataException($"第 {n+1} 格没有找到主体，请使用背景统一的 3 × 3 动作图。");
            using var cell = new SKBitmap(side, side);
            using (var canvas = new SKCanvas(cell))
            {
                canvas.Clear(plate);
                var width = src.Width * scale;
                var height = src.Height * scale;
                canvas.DrawBitmap(sheet, src, SKRect.Create((side - width) / 2f, (side - height) / 2f, width, height));
            }
            images[n] = FrameProcessor.Png(cell);
            contactCanvas.DrawBitmap(cell, SKRect.Create(col * 256, row * 256, 256, 256));
        }
        return new(images, chroma, FrameProcessor.Png(contact));
    }

    // The model may return a square canvas for a rectangular guide. Split proportionally
    // and pad rather than stretching the character. Keep the original alpha channel.
    internal static AnimationSheet PrepareGuided(byte[] encoded, SpriteAction action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var raw = FrameProcessor.Decode(encoded);
        int cols = action.Columns, rows = action.Rows;
        int w = raw.Width / cols, h = raw.Height / rows;
        if (Math.Min(w, h) < 32 || Math.Max(w, h) > 3 * Math.Min(w, h))
            throw new InvalidDataException($"动作图尺寸不适合 {cols} × {rows} 网格。");
        int side = Math.Min(768, Math.Max(w, h));
        float scale = side / (float)Math.Max(w, h);
        var frames = new byte[action.Count][];
        using var contact = new SKBitmap(256 * cols, 256 * rows);
        using var preview = new SKCanvas(contact);
        preview.Clear(SKColors.Transparent);
        for (int i = 0; i < cols * rows; ++i)
        {
            ct.ThrowIfCancellationRequested();
            int x = i % cols, y = i / cols;
            var src = SKRect.Create((int)Math.Round(x * raw.Width / (double)cols),
                (int)Math.Round(y * raw.Height / (double)rows), w, h);
            using var cell = new SKBitmap(side, side);
            using (var canvas = new SKCanvas(cell))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(raw, src, SKRect.Create((side - w * scale) / 2, (side - h * scale) / 2, w * scale, h * scale));
            }
            var pixels = cell.GetPixelSpan();
            int visible = 0, transparent = 0;
            for (int n = 3; n < pixels.Length; n += 4)
            {
                if (pixels[n] >= 64) visible++;
                if (pixels[n] < 16) transparent++;
            }
            if (i >= action.Count)
            {
                if (visible > side * side / 50) throw new InvalidDataException("动作图末尾的预留格出现了额外姿势，请重新生成。");
                continue;
            }
            if (visible < side * side / 500)
                throw new InvalidDataException($"第 {i+1} 格未找到角色，请确认动作图为 {cols} × {rows}。");
            // 透明填边不计入模型输出的背景，原格至少需要 5% 透明像素。
            float contentArea = w * h * scale * scale;
            if (transparent - (side * side - contentArea) < contentArea * .05f)
                throw new InvalidDataException($"第 {i+1} 格缺少透明背景，请使用支持透明 PNG 的图像模型。");
            frames[i] = FrameProcessor.Png(cell);
            preview.DrawBitmap(cell, SKRect.Create(x * 256, y * 256, 256, 256));
        }
        return new(frames, null, FrameProcessor.Png(contact), action.Rate, action.Id);
    }

    private static bool Close(SKColor a, SKColor b) =>
        Math.Abs(a.Red - b.Red) < 45 && Math.Abs(a.Green - b.Green) < 45 && Math.Abs(a.Blue - b.Blue) < 45;

    private static int Largest(int[] cuts) => Math.Max(cuts[1], Math.Max(cuts[2] - cuts[1], cuts[3] - cuts[2]));

    // 在等分线附近优先找空隙，减少图像模型位置误差造成的切边。
    private static int[] Cuts(int[] density, int span)
    {
        var cuts = new[] { 0, density.Length / 3, 2 * density.Length / 3, density.Length };
        for (int i = 1; i < 3; i++)
        {
            int target = cuts[i], reach = density.Length / 11;
            cuts[i] = Enumerable.Range(target - reach, reach * 2 + 1)
                .MinBy(x => (density[x - 1] + density[x] + density[x + 1]) / (double)span +
                    Math.Abs(x - target) / (double)density.Length * 0.18);
        }
        return cuts;
    }

    internal static async Task<string> ComposeAsync(AnimationSheet sheet, string directory, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        using var temp = new ScratchDirectory(directory);
        for (int i = 0; i < sheet.Frames.Length; i++)
            await File.WriteAllBytesAsync(Path.Combine(temp.Folder, $"pose_{i:00}.png"), sheet.Frames[i], ct).ConfigureAwait(false);
        // PNG 帧封装为无损 MOV，保留底色边缘和像素细节，避免 4:2:0 色度抽样的绿边。
        await LocalProcess.RunAsync(FFmpegService.Find().Encoder, temp.Folder,
            ["-v", "error", "-nostdin", "-n", "-framerate", sheet.Rate.ToString(System.Globalization.CultureInfo.InvariantCulture),
             "-start_number", "0", "-i", "pose_%02d.png", "-an", "-c:v", "png", "-compression_level", "4",
             "-pix_fmt", sheet.Key == null ? "rgba" : "rgb24", "-movflags", "+faststart", "animation.mov"], ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        string prefix = sheet.ActionId == null ? "角色动作" : $"工坊_{sheet.ActionId}";
        string name = $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.mov";
        string target = Path.Combine(directory, name);
        File.Move(Path.Combine(temp.Folder, "animation.mov"), target);
        return target;
    }
}
