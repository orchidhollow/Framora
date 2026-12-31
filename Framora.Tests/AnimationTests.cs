using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Framora.Models;
using Framora.Services;
using SkiaSharp;
using Xunit;

namespace Framora.Tests;

public class AnimationTests
{
    internal static string Green => Path.Combine(AppContext.BaseDirectory, "Samples", "Fox-Green.mp4");
    internal static string Fox => Path.Combine(AppContext.BaseDirectory, "Samples", "Fox.png");

    internal static byte[] NinePoses(int emptyCell = -1)
    {
        using var original = new SKBitmap(384, 384);
        original.Erase(SKColors.Lime);
        for (int n = 0; n < 9; n++)
        {
            if (n == emptyCell) continue;
            int left = n % 3 * 128 + 32, top = n / 3 * 128 + 32;
            for (int x = left; x < left + 64; x++)
                for (int y = top; y < top + 64; y++)
                    original.SetPixel(x, y, new SKColor((byte)(90 + n * 16), 12, 32));
        }
        return FrameProcessor.Png(original);
    }

    [Fact]
    public void SplitChecksEveryCellAndKeepsPngOrder()
    {
        var data = NinePoses();
        var sheet = AnimationComposer.Prepare(data, default);
        Assert.Equal("#00FF00", sheet.Key?.Hex);
        Assert.Equal(9, sheet.Frames.Length);
        for (int i = 0; i < 9; i++)
        {
            using var cell = FrameProcessor.Decode(sheet.Frames[i]);
            Assert.Equal(128, cell.Width);
            Assert.Equal(cell.Width, cell.Height);
            Assert.Equal(90 + i * 16, cell.GetPixel(64, 64).Red);
            Assert.Equal(SKColors.Lime, cell.GetPixel(0, 0));
        }
        Assert.Throws<InvalidDataException>(() => AnimationComposer.Prepare(NinePoses(emptyCell: 4), default));
        Assert.Throws<InvalidDataException>(() => AnimationComposer.Prepare([1, 2], default));
        Assert.Throws<OperationCanceledException>(() => AnimationComposer.Prepare(data, new CancellationToken(true)));
    }

    [MediaFact]
    public async Task LosslessAnimationRoundTripPreservesEveryPoseAtNineFps()
    {
        using var temp = new ScratchDirectory();
        var sheet = AnimationComposer.Prepare(NinePoses(), default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AnimationComposer.ComposeAsync(sheet, temp.Folder, new CancellationToken(true)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Folder));
        var path = await AnimationComposer.ComposeAsync(sheet, temp.Folder, default);
        Assert.EndsWith(".mov", path);
        var service = new FrameExtractorService();
        var clip = await service.GetVideoInfoAsync(path, default);
        Assert.Equal(1000, clip.DurationMs);
        Assert.Equal(9, clip.OriginalFps);
        var preview = await service.PreviewAsync(clip, new(0, clip.DurationMs, 9), default);
        Assert.Equal(9, preview.Images.Count);
        for (int i = 0; i < 9; i++)
        {
            using var original = FrameProcessor.Decode(sheet.Frames[i]);
            using var extracted = FrameProcessor.Decode(preview.Images[i]);
            Assert.True(original.GetPixelSpan().SequenceEqual(extracted.GetPixelSpan()));
        }
    }

    [Fact]
    public void SpillRemovalIsLimitedToTheOutlineAndCanBeDisabled()
    {
        using var sprite = new SKBitmap(22, 22);
        sprite.Erase(SKColors.Lime);
        var contaminated = new SKColor(15, 140, 24);
        for (int x = 3; x < 18; x++)
            for (int y = 3; y < 18; y++) sprite.SetPixel(x, y, contaminated);
        byte[] bytes = FrameProcessor.Png(sprite);
        var key = new BackgroundKey(0, 255, 0);
        using var cleaned = FrameProcessor.Decode(FrameProcessor.RemoveBackground(bytes, key, default));
        Assert.Equal(contaminated, cleaned.GetPixel(12, 12));
        Assert.True(cleaned.GetPixel(3, 7).Green < 30);
        using var unmodified = FrameProcessor.Decode(FrameProcessor.RemoveBackground(bytes, key with { Despill = false }, default));
        Assert.Equal(contaminated, unmodified.GetPixel(3, 7));
    }

    [Fact]
    public void RejectsBadOrderPatchAndIncompatibleOutputBeforeEncoding()
    {
        Assert.Throws<ArgumentException>(() => new FrameEdits([]).Validate(2));
        Assert.Throws<ArgumentException>(() => new FrameEdits([1, 1]).Validate(2));
        Assert.Throws<ArgumentException>(() => new FrameEdits([2]).Validate(2));
        Assert.Throws<ArgumentException>(() => new FrameEdits(Patches: new Dictionary<int, byte[]> { [-1] = [] }).Validate(2));
        Assert.Throws<ArgumentException>(() => new OutputOptions("jpg", false, 3, true).Validate());
        Assert.Throws<ArgumentException>(() => new OutputOptions("jpg", false, 3, false, new(Key: new(0, 255, 0))).Validate());
        Assert.Throws<ArgumentException>(() => new OutputOptions("jpg", false, 3, false,
            new(Patches: new Dictionary<int, byte[]> { [0] = [1] })).Validate());
    }

    [Fact]
    public void KeyingPreservesEnclosedColorAndExistingAlphaWithTransparentEdges()
    {
        using var sprite = new SKBitmap(16, 16, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        sprite.Erase(SKColors.Lime);
        for (int i = 4; i <= 11; i++)
        {
            sprite.SetPixel(i, 4, SKColors.Red);
            sprite.SetPixel(i, 11, SKColors.Red);
            sprite.SetPixel(4, i, SKColors.Red);
            sprite.SetPixel(11, i, SKColors.Red);
        }
        sprite.SetPixel(1, 1, new SKColor(25, 230, 0, 200));
        sprite.SetPixel(7, 8, new SKColor(60, 100, 80, 92));
        var original = FrameProcessor.Png(sprite);
        var key = new BackgroundKey(0, 255, 0, 10, 30, true);
        using var result = FrameProcessor.Decode(FrameProcessor.RemoveBackground(original, key, default));
        Assert.Equal(0, result.GetPixel(0, 0).Alpha);
        Assert.InRange(result.GetPixel(1, 1).Alpha, 98, 101);
        Assert.Equal(255, result.GetPixel(6, 6).Alpha);
        Assert.Equal(92, result.GetPixel(7, 8).Alpha);
        Assert.Equal(SKColors.Red, result.GetPixel(5, 4));
        using var global = FrameProcessor.Decode(FrameProcessor.RemoveBackground(original, key with { EdgeOnly = false }, default));
        Assert.Equal(0, global.GetPixel(6, 6).Alpha);
        Assert.Equal(255, sprite.GetPixel(6, 6).Alpha);
    }

    [MediaFact]
    public async Task UnitySpriteFilteringMatchesTheCanvasSamplingMode()
    {
        using var temp = new ScratchDirectory();
        var service = new FrameExtractorService();
        var video = await service.GetVideoInfoAsync(Green, default);
        foreach (bool pixel in new[] { true, false })
        {
            var edits = new FrameEdits(Canvas: new(128, 128, PixelArt: pixel));
            var result = await service.ExportAsync(video, new(0, 500, 4), new("png", true, 2, true, edits),
                temp.Folder, null, default);
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(result.Folder, "sprite.json")));
            Assert.Equal(pixel, json.RootElement.GetProperty("pixelArt").GetBoolean());
            using var file = File.OpenRead(Path.Combine(result.Folder, UnityPackageWriter.PackageName));
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            int textures = 0;
            while (tar.GetNextEntry() is { } entry)
            {
                if (!entry.Name.EndsWith("/asset.meta", StringComparison.Ordinal)) continue;
                var meta = new StreamReader(entry.DataStream!).ReadToEnd();
                if (!meta.Contains("TextureImporter:")) continue;
                ++textures;
                Assert.Contains(pixel ? "filterMode: 0" : "filterMode: 1", meta);
                Assert.Contains("enableMipMap: 0", meta);
            }
            Assert.Equal(2, textures);
        }
    }

    [MediaFact]
    public async Task FilteredReversedAndRepairedAnimationExportsInPreviewOrder()
    {
        using var temp = new ScratchDirectory();
        var media = new FrameExtractorService();
        var video = await media.GetVideoInfoAsync(Green, default);
        var range = new FrameRange(0, 2000, 12);
        var original = await media.PreviewAsync(video, range, default);
        var key = FrameProcessor.Detect(original.Images);
        Assert.InRange(key.G, 219, 234);
        using var patch = new SKBitmap(480, 352);
        patch.Erase(SKColors.Blue);
        var edits = new FrameEdits([20, 10, 5], key, new Dictionary<int, byte[]> { [10] = FrameProcessor.Png(patch) });
        var preview = FrameProcessor.Preview(original, edits, default);
        Assert.Equal(3, preview.Images.Count);
        var result = await media.ExportAsync(video, range, new("png", true, 2, true, edits), temp.Folder, null, default);
        Assert.Equal(3, result.FrameCount);
        Assert.False(Directory.Exists(Path.Combine(result.Folder, "originals")));
        using var atlas = FrameProcessor.Decode(await File.ReadAllBytesAsync(Path.Combine(result.Folder, "sprite.png")));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(result.Folder, "sprite.json")));
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(edits.SourceIndex(i), doc.RootElement.GetProperty("frames")[i].GetProperty("sourceIndex").GetInt32());
            using var frame = FrameProcessor.Decode(await File.ReadAllBytesAsync(Path.Combine(result.Folder, $"frame_{i+1:0000}.png")));
            using var small = FrameProcessor.Decode(preview.Images[i]);
            Assert.Equal(i == 1 ? 255 : 0, frame.GetPixel(4, 4).Alpha);
            for (int y = 0; y < 352; y += 11)
                for (int x = 0; x < 480; x += 13)
                {
                    Assert.Equal(small.GetPixel(x, y), frame.GetPixel(x, y));
                    Assert.Equal(frame.GetPixel(x, y), atlas.GetPixel(i % 2 * 480 + x, i / 2 * 352 + y));
                }
        }
        Assert.Equal(SKColors.Blue, atlas.GetPixel(486, 5));
        Assert.Equal(0, atlas.GetPixel(486, 359).Alpha);
        using var stream = File.OpenRead(Path.Combine(result.Folder, UnityPackageWriter.PackageName));
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        var paths = new List<string>();
        while (tar.GetNextEntry() is { } entry)
            if (entry.Name.EndsWith("/pathname", StringComparison.Ordinal)) paths.Add(new StreamReader(entry.DataStream!).ReadToEnd());
        Assert.Single(paths, p => p.EndsWith(".anim", StringComparison.Ordinal));
        Assert.Equal(3, paths.Count(p => p.EndsWith(".png", StringComparison.Ordinal)));
        Assert.All(paths, p => Assert.StartsWith("Assets/Framora/", p));
    }
}
