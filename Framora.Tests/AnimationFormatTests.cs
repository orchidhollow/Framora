using System.IO.Compression;
using Framora.Models;
using Framora.Services;
using Xunit;

namespace Framora.Tests;

public class AnimationFormatTests
{
    [MediaFact]
    public async Task FinalFramesAreUsedForArchivesAndAnimatedFormatsWithAlphaAndPlaybackTiming()
    {
        using var temp = new ScratchDirectory();
        var svc = new FrameExtractorService();
        var source = await svc.GetVideoInfoAsync(AnimationTests.Green, default);
        var raw = await svc.PreviewAsync(source, new(0, 2000, 12), default);
        int[] order = [14, 10, 8, 7, 3, 0];
        var edits = new FrameEdits(order, FrameProcessor.Detect(raw.Images), Grade: new(35, Opacity: 85),
            Canvas: new(176, 128, PixelArt: true));
        var output = new OutputOptions("png", false, 1, false, edits, 6,
            AnimationExtras.Zip | AnimationExtras.Apng | AnimationExtras.Gif | AnimationExtras.Mov | AnimationExtras.Mp4 | AnimationExtras.WebM);
        var result = await svc.ExportAsync(source, raw.Range, output, temp.Folder, null, default);
        Assert.Equal(6, result.FrameCount);
        var first = File.ReadAllBytes(Path.Combine(result.Folder, "frame_0001.png"));
        using (var archive = ZipFile.OpenRead(Path.Combine(result.Folder, "frames.zip")))
        {
            Assert.Equal(6, archive.Entries.Count);
            using var stream = archive.Entries[0].Open();
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes);
            Assert.Equal(first, bytes.ToArray());
        }
        foreach (var extension in new[] { "apng", "gif", "mov", "webm", "mp4" })
        {
            string path = Path.Combine(result.Folder, "animation." + extension);
            var info = await svc.GetVideoInfoAsync(path, default);
            Assert.Equal(176, info.Width);
            Assert.Equal(128, info.Height);
            Assert.InRange(info.DurationMs, 980, 1020);
            Assert.Equal(extension != "mp4", info.HasAlpha);
            Assert.NotEmpty(await svc.GetStoryboardAsync(info, default));
            var preview = await svc.PreviewAsync(info, new(0, Math.Min(1000, info.DurationMs), 6), default);
            Assert.True(preview.Images.Count == 6, $"{extension} returned {preview.Images.Count} frames");
            using var frame = FrameProcessor.Decode(preview.Images[0]);
            Assert.True(frame.GetPixel(0, 0).Alpha == (extension == "mp4" ? 255 : 0), $"{extension} alpha");
            if (extension is "apng" or "mov")
            {
                using var original = FrameProcessor.Decode(first);
                Assert.Equal(original.Pixels, frame.Pixels);
                var clipped = await svc.PreviewAsync(info, new(500, Math.Min(1000, info.DurationMs), 6), default);
                Assert.Equal(3, clipped.Images.Count);
            }
            if (extension == "webm")
            {
                Assert.Equal("vp9", info.AlphaCodec);
                Assert.Contains(frame.Pixels, p => p.Alpha is > 150 and < 250);
            }
            Assert.False((await MediaCatalog.InspectAsync(path, svc, default)).Missing);
        }

        string namedPng = Path.Combine(result.Folder, "animated.png");
        File.Copy(Path.Combine(result.Folder, "animation.apng"), namedPng);
        Assert.False(MediaCatalog.IsImage(namedPng));
        Assert.True((await svc.GetVideoInfoAsync(namedPng, default)).IsAnimatedImage);
        Assert.True(MediaCatalog.IsImage(Path.Combine(result.Folder, "frame_0001.png")));
    }
}
