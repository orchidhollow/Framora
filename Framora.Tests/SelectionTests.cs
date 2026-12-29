using Framora.Models;
using Framora.Services;
using Xunit;

namespace Framora.Tests;

public class SelectionTests
{
    [Theory]
    [InlineData(-1, 500, 12)]
    [InlineData(3, 3, 12)]
    [InlineData(3000, 1200, 12)]
    [InlineData(3000, 4001, 12)]
    [InlineData(0, 4000, 0)]
    [InlineData(0, 4000, 121)]
    public void RejectsInvalidRange(long start, long end, int fps) =>
        Assert.Throws<ArgumentException>(() => new FrameRange(start, end, fps).Validate(4000));

    [Fact]
    public void LargePreviewIsBoundedAndTimesDoNotWrapAtOneHour()
    {
        var range = new FrameRange(0, 7200000, 120);
        Assert.InRange(Math.Ceiling((double)range.EstimatedFrames / range.PreviewStride), 1, FrameRange.PreviewLimit);
        Assert.Equal("01:02:03.004", VideoInfo.Timecode(3723004));
        Assert.Equal("00:01.234", VideoInfo.Timecode(1234));
    }

    [Fact]
    public void LayoutIncludesPartialRowAndRejectsOversizeSheets()
    {
        var video = new VideoInfo("", 2000, 320, 180, 24, 0, 0, default);
        var settings = new OutputOptions("png", true, 5);
        Assert.Equal((1600, 540, 3), settings.SheetSize(video, 12));
        Assert.Throws<ArgumentException>(() => settings.SheetSize(video with { Width = 3840 }, 12));
        Assert.Throws<ArgumentException>(() => settings.SheetSize(video, 5000));
        Assert.Throws<ArgumentException>(() => (settings with { Columns = 0 }).Validate());
        Assert.Throws<ArgumentException>(() => (settings with { Format = "mjpeg" }).Validate());
    }

    private const string Response = """
        {"action":"preview","startMs":500,"endMs":1500,"fps":12,"format":"jpg",
         "includeSheet":true,"columns":4,"explanation":"选取中间一秒。"}
        """;

    [Fact]
    public void ParsesOnlyValidatedPreviewDecisions()
    {
        static SelectionProposal Parse(string json, long ms) => SelectionProtocol.ParseProposal(json, ms, "Codex");
        var result = Parse(Response, 2000);
        Assert.Equal(new FrameRange(500, 1500, 12), result.Range);
        Assert.Equal(new OutputOptions("jpg", true, 4), result.Output);
        Assert.Throws<ArgumentException>(() => Parse(Response, 1499));
        Assert.Throws<ArgumentException>(() => Parse(Response.Replace("jpg", "mp4"), 2000));
        Assert.Throws<InvalidDataException>(() => Parse("{}", 2000));
        Assert.Throws<InvalidDataException>(() => Parse(Response.Replace("preview", "export"), 2000));
        Assert.Throws<ArgumentException>(() => Parse(Response.Replace("preview", "clarify"), 2000));
    }

    [Fact]
    public async Task MissingCodexGivesARecoverableError()
    {
        var ai = new CodexService(() => throw new FileNotFoundException("Codex"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => ai.CheckAsync(default));
    }

    [CodexFact]
    public async Task LocalCodexHandlesChineseTimingWithNoMedia()
    {
        var ai = new CodexService();
        Assert.True(await ai.CheckAsync(default));
        var proposal = await ai.SelectAsync(new("截取中间 1 秒，12 fps，生成 4 列精灵图。", 2000, 24,
            new(0, 2000, 24), new("png", false, 6)), default);
        Assert.Equal(new FrameRange(500, 1500, 12), proposal.Range);
        Assert.True(proposal.Output.IncludeSheet);
        Assert.Equal(4, proposal.Output.Columns);
    }
}

internal sealed class CodexFactAttribute : FactAttribute
{
    public CodexFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("FRAMORA_TEST_CODEX") != "1")
            Skip = "实机 Codex 测试会调用模型。仅在 FRAMORA_TEST_CODEX=1 时运行。";
    }
}
