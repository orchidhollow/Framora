using System.Text;
using Framora.Models;
using Framora.Services;
using SkiaSharp;
using Xunit;

namespace Framora.Tests;

public class SvgTests
{
    [Fact]
    public async Task HandlesStaticShapesWithAlphaAndWritesRealPixelPaths()
    {
        using var temp = new ScratchDirectory();
        var source = Path.Combine(temp.Folder, "火花.svg");
        await File.WriteAllTextAsync(source, """
            <svg width="48" height="24" viewBox="0 0 48 24" xmlns="http://www.w3.org/2000/svg">
              <rect x="10" y="3" width="10" height="16" fill="#FFFF00" fill-opacity="0.5" />
              <path fill="#ff0000" d="M32,0 h8 v12 h-8 Z"/>
            </svg>
            """);
        var pixels = await MediaCatalog.LoadImageAsync(source, 512, default);
        using var first = FrameProcessor.Decode(pixels);
        Assert.Equal(48, first.Width);
        Assert.Equal(24, first.Height);
        Assert.Equal(0, first.GetPixel(0, 0).Alpha);
        Assert.Equal(SKColors.Red, first.GetPixel(36, 5));
        Assert.InRange(first.GetPixel(12, 7).Alpha, 127, 128);
        var output = Path.Combine(temp.Folder, "output.svg");
        SvgFrame.Write(pixels, output, default);
        Assert.Contains("<path ", await File.ReadAllTextAsync(output));
        Assert.DoesNotContain("<image", await File.ReadAllTextAsync(output));
        using var other = FrameProcessor.Decode(SvgFrame.Rasterize(await File.ReadAllBytesAsync(output)));
        Assert.Equal(SKColors.Red, other.GetPixel(36, 5));
        Assert.InRange(Math.Abs(other.GetPixel(12, 7).Alpha - first.GetPixel(12, 7).Alpha), 0, 1);
        Assert.Equal(0, other.GetPixel(2, 2).Alpha);
    }

    [Theory]
    [InlineData("<!DOCTYPE svg><svg/>")]
    [InlineData("<svg><image href='https://example.com/f.png'/></svg>")]
    [InlineData("<svg><g style='fill: url(//example.com)'/></svg>")]
    [InlineData("<svg><script/></svg>")]
    [InlineData("<svg><rect onclick='foo()'/></svg>")]
    [InlineData("<svg><animate/></svg>")]
    public void OnlySelfContainedStaticShapesAreRead(string invalid)
    {
        Assert.Throws<InvalidDataException>(() => SvgFrame.Rasterize(Encoding.UTF8.GetBytes(invalid)));
    }

    [MediaFact]
    public async Task SvgOptionProducesOneFileForEachSelectedPose()
    {
        using var temp = new ScratchDirectory();
        var svc = new FrameExtractorService();
        var video = await svc.GetVideoInfoAsync(AnimationTests.Green, default);
        var output = new OutputOptions("png", false, 1, Edits: new([2, 1], new(37, 227, 83),
            Canvas: new(80, 80, PixelArt: true)), Extras: AnimationExtras.Svg);
        var result = await svc.ExportAsync(video, new(0, 1000, 4), output, temp.Folder, null, default);
        var files = Directory.GetFiles(Path.Combine(result.Folder, "svg"), "*.svg");
        Assert.Equal(2, files.Length);
        var path = await SequenceImporter.ComposeAsync(new(files, 2), temp.Folder, default);
        var info = await svc.GetVideoInfoAsync(path, default);
        Assert.Equal(1000, info.DurationMs);
        Assert.True(info.HasAlpha);
        Assert.Equal(80, info.Width);
    }
}
