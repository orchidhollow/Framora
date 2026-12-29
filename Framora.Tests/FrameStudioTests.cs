using System.Text.Json;
using Framora.Models;
using Framora.Services;
using SkiaSharp;
using Xunit;

namespace Framora.Tests;

public class FrameStudioTests
{
    [MediaFact]
    public async Task ExamplePresetsPreserveTranslucentLightAndOpaqueHighlights()
    {
        var extractor = new FrameExtractorService();
        foreach (var (name, preset) in new[] { ("Star-Crest.mp4", "effect"), ("Fox-Arc.mp4", "mixed") })
        {
            var source = await extractor.GetVideoInfoAsync(Path.Combine(AppContext.BaseDirectory, "Samples", name), default);
            var raw = await extractor.PreviewAsync(source, new(0, source.DurationMs, 12), default);
            Assert.Equal(24, raw.Images.Count);
            var key = FrameProcessor.Preset(preset, raw.Images)!;
            foreach (byte[] frame in raw.Images.Where((_, i) => i % 6 == 0))
            {
                using var bitmap = FrameProcessor.Decode(FrameProcessor.RemoveBackground(frame, key, default));
                var pixels = bitmap.Pixels;
                Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);
                Assert.True(pixels.Count(p => p.Alpha is >= 20 and <= 220) > 600);
                Assert.True(pixels.Count(p => p.Alpha >= 250) > (preset == "mixed" ? 5000 : 100));
            }
        }
    }

    internal static byte[] Pose(int left, SKColor foreground, SKColor? background = null)
    {
        using var b = new SKBitmap(96, 64, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        b.Erase(background ?? SKColors.Transparent);
        for (int y = 16; y < 48; y++)
            for (int x = left; x < left + 16; x++) b.SetPixel(x, y, foreground);
        return FrameProcessor.Png(b);
    }

    private static SKColor Pixel(byte[] data, int x = 32, int y = 32)
    {
        using var b = FrameProcessor.Decode(data);
        return b.GetPixel(x, y);
    }

    [Theory]
    [InlineData("green", 37, 227, 83, "blue")]
    [InlineData("blue", 34, 91, 177, "green")]
    public void ColorScreenMatchesTintWithoutKeyingAnUnrelatedBackdrop(string preset, byte r, byte g, byte b, string other)
    {
        var tint = new SKColor(r, g, b);
        var raw = Pose(24, SKColors.OrangeRed, tint);
        var correct = FrameProcessor.Preset(preset, [raw])!;
        var image = FrameProcessor.RemoveBackground(raw, correct, default);
        Assert.Equal(0, Pixel(image, 0, 0).Alpha);
        Assert.Equal(SKColors.OrangeRed, Pixel(image));
        var different = FrameProcessor.Preset(other, [raw])!;
        Assert.Equal(tint, Pixel(FrameProcessor.RemoveBackground(raw, different, default), 0, 0));
    }

    [Theory]
    [InlineData(0, 0, 0, 64, 32, 0)]
    [InlineData(0, 0, 255, 64, 32, 191)]
    [InlineData(0, 255, 0, 64, 223, 0)]
    [InlineData(255, 255, 255, 255, 223, 191)]
    public void RetainsQuarterOpacityWhenCompositedOverDifferentBackgrounds(
        byte r, byte g, byte b, byte cr, byte cg, byte cb)
    {
        var key = new BackgroundKey(r, g, b, 0, 0, Despill: false, Mode: MatteMode.Effect);
        var raw = Pose(24, new SKColor(cr, cg, cb), new SKColor(r, g, b));
        var data = FrameProcessor.RemoveBackground(raw, key, default);
        Assert.Equal(0, Pixel(data, 0, 0).Alpha);
        var color = Pixel(data);
        Assert.InRange(color.Alpha, 63, 65);
        int Over(byte fg, int bg) => (fg * color.Alpha + (255 - color.Alpha) * bg) / 255;
        Assert.InRange(Math.Abs(cr - Over(color.Red, r)), 0, 1);
        Assert.InRange(Math.Abs(cg - Over(color.Green, g)), 0, 1);
        Assert.InRange(Math.Abs(cb - Over(color.Blue, b)), 0, 1);
    }

    [Fact]
    public void OpaqueBodyMixedGlowColorProtectionAndPaintAreIndependent()
    {
        var raw = Pose(24, new SKColor(159, 96, 0), SKColors.Lime);
        var key = new BackgroundKey(0, 255, 0, 8, 12, Despill: false, Mode: MatteMode.Composite);
        Assert.Equal(255, Pixel(FrameProcessor.RemoveBackground(raw, key, default)).Alpha);
        var glow = Pose(24, new SKColor(41, 214, 0), SKColors.Lime);
        Assert.InRange(Pixel(FrameProcessor.RemoveBackground(glow, key, default)).Alpha, 39, 42);
        var protect = key with { Protect = [0x110000, 0x29d600] };
        Assert.Equal(Pixel(glow), Pixel(FrameProcessor.RemoveBackground(glow, protect, default)));
        Assert.Equal(0, Pixel(FrameProcessor.RemoveBackground(glow, protect, default), 0, 0).Alpha);
        var erase = new MaskStroke([new(0.25, 0.5), new(0.5, 0.5)], 0.10, 1, false);
        var restore = new MaskStroke([new(0.33, 0.5)], 0.09, 1, true);
        var layers = new Dictionary<int, FrameLayer> { [0] = new(Strokes: [erase]), [1] = new(Strokes: [erase, restore]) };
        var edits = new FrameEdits([1, 0], key, Layers: layers);
        var display = FrameProcessor.Preview(new(new(0, 1000, 2), [raw, raw]), edits, default);
        Assert.Equal(Pixel(raw), Pixel(display.Images[0]));
        Assert.Equal(0, Pixel(display.Images[1]).Alpha);
        Assert.Equal(255, Pixel(display.Images[1], 32, 20).Alpha);
    }

    [Fact]
    public void LocalEditsFollowOriginalFrameAfterReorderingAndCanvasMapsBackToInput()
    {
        var raw = Pose(24, SKColors.Red, SKColors.Lime);
        var canvas = new CanvasLayout(192, 128, OffsetX: 12, MirrorX: true, PixelArt: true);
        var edits = new FrameEdits([1, 0], new(0, 255, 0), Grade: new(120), Layers: new Dictionary<int, FrameLayer>
            { [1] = new(true, null, new(-120, Opacity: 50)) }, Canvas: canvas);
        var preview = FrameProcessor.Preview(new(new(0, 1000, 2), [raw, raw]), edits, default);
        Assert.Equal(SKColors.Lime, Pixel(preview.Images[1], 140, 64));
        Assert.Equal(0, Pixel(preview.Images[1], 22, 64).Alpha);
        var blue = Pixel(preview.Images[0], 140, 64);
        Assert.Equal(128, blue.Alpha);
        Assert.Equal(255, blue.Blue);
        Assert.Equal(128, Pixel(preview.Images[0], 22, 64).Alpha);
        var p = canvas.ToSource(140d / 192, .5, 96, 64);
        Assert.Equal(1d / 3, p!.Value.X, 5);
        Assert.Null(canvas.ToSource(0, .5, 96, 64));
    }

    [Fact]
    public void FindsCycleWithoutRepeatedEndpointAndAvoidsRemovingHeldFrames()
    {
        var poses = new[] { 8, 24, 40, 56, 8, 24, 40, 56, 8 }.Select(i => Pose(i, SKColors.Gold)).ToArray();
        var cycles = FrameAnalyzer.Analyze(poses, default);
        Assert.Equal(4, cycles.Loops.First().Length);
        Assert.Empty(cycles.Duplicates);
        var frozen = FrameAnalyzer.Analyze([poses[0], poses[0], poses[0], poses[0]], default);
        Assert.Equal([1, 2, 3], frozen.Duplicates);
        Assert.Empty(frozen.Loops);
        var flash = FrameAnalyzer.Analyze([poses[0], poses[0], poses[0], poses[0],
            Pose(8, SKColors.White, SKColors.White), poses[0], poses[0], poses[0], poses[0]], default);
        Assert.Equal([4], flash.Jumps);
        Assert.Equal([0, 4, 5], flash.Selected(9, false, true));
        Assert.Throws<OperationCanceledException>(() => FrameAnalyzer.Analyze(poses, new(true)));
    }

    [Fact]
    public void SharedCropUsesUnionAndKeepsFrameAnchor()
    {
        var inputs = new PreviewFrames(new(0, 1000, 2), [Pose(16, SKColors.Red), Pose(40, SKColors.Red)]);
        var crop = FrameAnalyzer.Bounds(inputs, 96, 64, 2, default);
        Assert.Equal(44, crop.Width);
        Assert.Equal(36, crop.Height);
        var result = FrameProcessor.Preview(inputs, new(Canvas: crop), default);
        Assert.Equal(SKColors.Red, Pixel(result.Images[0], 2, 2));
        Assert.Equal(SKColors.Red, Pixel(result.Images[1], 26, 2));
        Assert.Equal(0, Pixel(result.Images[0], 26, 2).Alpha);
    }

    [MediaFact]
    public async Task ExportUsesIdenticalLocalEffectsAndSheetDimensions()
    {
        using var temp = new ScratchDirectory();
        var svc = new FrameExtractorService();
        var clip = await svc.GetVideoInfoAsync(AnimationTests.Green, default);
        var range = new FrameRange(0, 1000, 4);
        var raw = await svc.PreviewAsync(clip, range, default);
        var edits = new FrameEdits([2, 0], FrameProcessor.Detect(raw.Images), Grade: new(90),
            Layers: new Dictionary<int, FrameLayer> { [2] = new(Grade: new(40)) },
            Canvas: new(128, 128, OffsetY: 4, MirrorX: true, PixelArt: true));
        var expected = FrameProcessor.Preview(raw, edits, default);
        var result = await svc.ExportAsync(clip, range, new("png", true, 2, true, edits), temp.Folder, null, default);
        Assert.Equal(expected.Images[0], File.ReadAllBytes(Path.Combine(result.Folder, "frame_0001.png")));
        using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(result.Folder, "sprite.json")));
        Assert.Equal(256, doc.RootElement.GetProperty("width").GetInt32());
        Assert.Equal(128, doc.RootElement.GetProperty("frames")[1].GetProperty("x").GetInt32());
        Assert.True(File.Exists(Path.Combine(result.Folder, "Animation.unitypackage")));
    }
}
