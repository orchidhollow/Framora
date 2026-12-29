using System.IO.Compression;
using Framora.Models;
using Framora.Services;
using SkiaSharp;
using Xunit;

namespace Framora.Tests;

public class SequenceImportTests
{
    [MediaFact]
    public async Task PreviewPreservesOddPixelDimensionsOfTransparentArtwork()
    {
        using var temp = new ScratchDirectory();
        var files = new[] { "01.png", "02.png" }.Select(s => Path.Combine(temp.Folder, s)).ToArray();
        using var art = new SKBitmap(33, 15);
        art.Erase(SKColors.Transparent);
        art.SetPixel(32, 14, SKColors.Red);
        foreach (var file in files) await File.WriteAllBytesAsync(file, FrameProcessor.Png(art));
        var service = new FrameExtractorService();
        var clip = await SequenceImporter.ComposeAsync(new(files, 8), Path.Combine(temp.Folder, "Sequences"), default);
        var video = await service.GetVideoInfoAsync(clip, default);
        var preview = await service.PreviewAsync(video, new(0, 250, 8), default);
        using var bitmap = FrameProcessor.Decode(preview.Images[0]);
        Assert.Equal((33, 15), (bitmap.Width, bitmap.Height));
        Assert.Equal(SKColors.Red, bitmap.GetPixel(32, 14));
        Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);
    }

    [Fact]
    public void NumericOrderHandlesLongNumbersAndLeadingZeroes()
    {
        Assert.Equal(["f2.png", "f03.png", "f11.png", "f12345678900000000000000.png"],
            SequenceImporter.Ordered(["f11.png", "f2.png", "f12345678900000000000000.png", "f03.png", "f2.png"]));
    }

    [Fact]
    public void GridMetadataRequiresMatchingImageAndUniformPositions()
    {
        using var temp = new ScratchDirectory();
        string sheet = Path.Combine(temp.Folder, "sprite.png");
        string meta = Path.ChangeExtension(sheet, ".json");
        const string good = """
            {"image":"sprite.png","width":50,"height":60,"columns":2,"rows":1,"fps":7,"frameCount":1,
             "frames":[{"x":0,"y":0,"w":25,"h":60}]}
            """;
        File.WriteAllText(meta, good);
        var layout = SequenceImporter.ReadSpriteLayout(sheet, 50, 60);
        Assert.Equal(7, layout!.Fps);
        Assert.Equal(1, layout.Count);
        Assert.Null(SequenceImporter.ReadSpriteLayout(sheet, 100, 60));
        Assert.Null(SequenceImporter.ReadSpriteLayout(Path.Combine(temp.Folder, "other.png"), 50, 60));
        foreach (var invalid in new[] { "{}", "[1]", "broken", good.Replace("sprite.png", "../other.png"),
                     good.Replace("\"x\":0", "\"x\":1"), good.Replace("\"fps\":7", "\"fps\":0"),
                     good.Replace("\"frameCount\":1", "\"frameCount\":3") })
        {
            File.WriteAllText(meta, invalid);
            Assert.Null(SequenceImporter.ReadSpriteLayout(sheet, 50, 60));
        }
    }

    [MediaFact]
    public async Task ImportNumberedFilesZipOrSheetAndPreserveAlphaAndOrder()
    {
        using var temp = new ScratchDirectory();
        var directory = Path.Combine(temp.Folder, "Sequences");
        var red = FrameStudioTests.Pose(20, SKColors.Red);
        var blue = FrameStudioTests.Pose(20, SKColors.Blue);
        var first = Path.Combine(temp.Folder, "姿势 2.png");
        var second = Path.Combine(temp.Folder, "姿势 10.png");
        var archive = Path.Combine(temp.Folder, "frames.zip");
        await File.WriteAllBytesAsync(first, red);
        await File.WriteAllBytesAsync(second, blue);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(first, "art/frame2.png");
            zip.CreateEntryFromFile(second, "art/frame10.png");
            zip.CreateEntryFromFile(second, "__MACOSX/._frame3.png");
            zip.CreateEntryFromFile(first, "../escape.txt");
        }

        var svc = new FrameExtractorService();
        var path = await SequenceImporter.ComposeAsync(new([second, first], 8), directory, default);
        var video = await svc.GetVideoInfoAsync(path, default);
        var range = new FrameRange(0, 250, 8);
        var exported = await svc.ExportAsync(video, range, new("png", true, 3), temp.Folder, null, default);
        var sprite = Path.Combine(exported.Folder, "sprite.png");
        var layout = Assert.IsType<ImageSequence>(SequenceImporter.ReadSpriteLayout(sprite, 288, 64));
        Assert.Equal((3, 1, 2, 8), (layout.Columns, layout.Rows, layout.Count, layout.Fps));
        foreach (var file in new[] { path, await SequenceImporter.ComposeAsync(new([archive], 8), directory, default),
                     await SequenceImporter.ComposeAsync(layout, directory, default) })
        {
            var clip = await svc.GetVideoInfoAsync(file, default);
            Assert.Equal(8d, clip.OriginalFps);
            Assert.Equal(250, clip.DurationMs);
            Assert.True(clip.HasAlpha);
            var frames = await svc.PreviewAsync(clip, range, default);
            Assert.Equal(2, frames.Images.Count);
            using var a = FrameProcessor.Decode(frames.Images[0]);
            using var b = FrameProcessor.Decode(frames.Images[1]);
            Assert.Equal(SKColors.Red, a.GetPixel(26, 30));
            Assert.Equal(SKColors.Blue, b.GetPixel(26, 30));
            Assert.Equal(0, b.GetPixel(2, 2).Alpha);
        }
        Assert.False(File.Exists(Path.Combine(temp.Folder, "escape.txt")));
        await Assert.ThrowsAsync<ArgumentException>(() => SequenceImporter.ComposeAsync(new([sprite], 12, 1, 1, 3), directory, default));
        await Assert.ThrowsAsync<ArgumentException>(() => SequenceImporter.ComposeAsync(new([sprite], 12, 7), directory, default));
        await Assert.ThrowsAsync<ArgumentException>(() => SequenceImporter.ComposeAsync(new([first, sprite], 12), directory, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SequenceImporter.ComposeAsync(new([archive], 12), directory, new(true)));
        Assert.Empty(Directory.GetDirectories(directory));
        Assert.Equal(3, Directory.GetFiles(directory).Length);
    }

    [MediaFact]
    public async Task SingleFrameCanBeEditedAndExported()
    {
        using var temp = new ScratchDirectory();
        var file = await SequenceImporter.ComposeAsync(new([AnimationTests.Fox], 12), temp.Folder, default);
        var svc = new FrameExtractorService();
        var video = await svc.GetVideoInfoAsync(file, default);
        Assert.InRange(video.DurationMs, 83, 84);
        var preview = await svc.PreviewAsync(video, new(0, video.DurationMs, 12), default);
        Assert.Single(preview.Images);
        Assert.NotEmpty(await svc.GetStoryboardAsync(video, default));
        var output = await svc.ExportAsync(video, preview.Range, new("png", true, 1, true,
            new(Key: FrameProcessor.Detect(preview.Images))), temp.Folder, null, default);
        Assert.Equal(1, output.FrameCount);
        Assert.True(File.Exists(Path.Combine(output.Folder, "sprite.png")));
    }
}
