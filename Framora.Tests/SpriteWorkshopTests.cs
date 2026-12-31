using Framora.Services;
using SkiaSharp;
using Xunit;

namespace Framora.Tests;

public class SpriteWorkshopTests
{
    internal static string MakeLibrary(string root)
    {
        var studio = Path.Combine(root, "sprite-action-studio");
        var presets = Directory.CreateDirectory(Path.Combine(studio, "presets")).FullName;
        File.WriteAllText(Path.Combine(presets, "tiny.json"), """
            {"label":"测试素体","grid":{"cell_width":64,"cell_height":64},
             "actions":{"stride":{"label":"侧跑","frames":[4,5,6,7,8,9],"fps":10,"strip":"run/left.png"},
                        "bad":{"strip":"../secret.png"}},
             "aliases":{"run_left":"stride"}}
            """);
        var library = Path.Combine(root, "sprite-action-library");
        var extra = Directory.CreateDirectory(Path.Combine(library, "tiny", "idle")).FullName;
        File.WriteAllText(Path.Combine(library, "catalog.json"), """
            {"tiny":{"actions":{"idle":{"label":"呼吸","frame_count":5,"fps":7,"strip":"stand/idle.png"}}}}
            """);
        var basic = Directory.CreateDirectory(Path.Combine(studio, "resources", "tiny", "strips", "run")).FullName;
        Strip(Path.Combine(basic, "left.png"), 6);
        Strip(Path.Combine(extra, "idle.png"), 5);
        return studio;
    }

    private static void Strip(string path, int count)
    {
        using var image = new SKBitmap(64 * count, 64);
        image.Erase(SKColors.Transparent);
        using var canvas = new SKCanvas(image);
        using var paint = new SKPaint();
        for (int i = 0; i < count; ++i)
        {
            paint.Color = new SKColor((byte)(40 + 20 * i), 80, 100);
            canvas.DrawRect(64 * i + 20, 10, 24, 44, paint);
        }
        File.WriteAllBytes(path, FrameProcessor.Png(image));
    }

    [Fact]
    public void LocalLibrarySearchesAliasesAndSplitsSparseGridInOrder()
    {
        using var temp = new ScratchDirectory();
        var actions = SpriteWorkshop.Load(MakeLibrary(temp.Folder));
        Assert.Equal(2, actions.Count);
        var basic = Assert.Single(actions, a => a.Matches("tiny RUN_LEFT"));
        Assert.Equal(6, basic.Count);
        var extra = Assert.Single(actions, a => a.Matches("呼吸"));
        var guide = SpriteWorkshop.Read(extra);
        Assert.True(extra.Relevance("让角色站立呼吸") > basic.Relevance("让角色站立呼吸"));
        Assert.Equal(7, guide.Rate);
        var sheet = AnimationComposer.PrepareGuided(guide.Contact, extra, default);
        Assert.Equal(5, sheet.Frames.Length);
        Assert.Null(sheet.Key);
        for (int i = 0; i < sheet.Frames.Length; ++i)
        {
            using var pose = FrameProcessor.Decode(sheet.Frames[i]);
            Assert.Equal(40 + i * 20, pose.GetPixel(128, 128).Red);
            Assert.Equal(0, pose.GetPixel(0, 0).Alpha);
        }
        Assert.Throws<InvalidDataException>(() => AnimationComposer.PrepareGuided(guide.Contact, basic, default));
        Assert.Throws<InvalidDataException>(() => AnimationComposer.PrepareGuided(SpriteWorkshop.Read(basic).Contact, extra, default));
        Assert.Throws<InvalidDataException>(() => AnimationComposer.PrepareGuided(AnimationTests.NinePoses(), basic, default));
        Assert.Throws<OperationCanceledException>(() => AnimationComposer.PrepareGuided(guide.Contact, extra, new(true)));
        Strip(extra.Strip, 6);
        Assert.Throws<InvalidDataException>(() => SpriteWorkshop.Read(extra));
    }

    [MediaFact]
    public async Task TransparentWorkshopMoviePreservesCountAndSpeed()
    {
        using var temp = new ScratchDirectory();
        var media = new FrameExtractorService();
        foreach (var action in SpriteWorkshop.Load(MakeLibrary(temp.Folder)))
        {
            var sheet = SpriteWorkshop.Read(action);
            var path = await AnimationComposer.ComposeAsync(sheet, temp.Folder, default);
            var video = await media.GetVideoInfoAsync(path, default);
            Assert.True(video.HasAlpha);
            Assert.Equal(action.Rate, video.OriginalFps);
            var preview = await media.PreviewAsync(video, new(0, video.DurationMs, action.Rate), default);
            Assert.Equal(action.Count, preview.Images.Count);
            using var last = FrameProcessor.Decode(preview.Images[^1]);
            Assert.Equal(0, last.GetPixel(0, 0).Alpha);
            Assert.Equal(40 + (action.Count - 1) * 20, last.GetPixel(32, 32).Red);
        }
    }

    [Fact]
    public void VerifyInstalledStripsWhenRequested()
    {
        if (Environment.GetEnvironmentVariable("FRAMORA_TEST_STUDIO") is not { } root) return;
        var catalog = SpriteWorkshop.Load(root);
        Assert.NotEmpty(catalog);
        Assert.Contains(catalog, a => a.Matches("手枪") && a.Id == "pistol_shoot");
        foreach (var action in catalog)
        {
            var animation = SpriteWorkshop.Read(action);
            Assert.Equal(action.Count, animation.Frames.Length);
        }
        Console.WriteLine($"Read {catalog.Count} actions for {catalog.Select(x => x.Skeleton).Distinct().Count()} skeletons.");
    }
}
