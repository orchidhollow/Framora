using System.Text.Json;
using Framora.Models;
using Framora.Services;
using Framora.Services.Api;
using Framora.ViewModels;
using Xunit;

namespace Framora.Tests;

public class BatchTests
{
    private static readonly BatchDefaults Defaults = new("last", 2000, 12, "auto", false, false, true, 6, true, 256, "zip");
    private static readonly BatchRequest Request = new("每个视频取最后两秒",
        [new(1, "jump.mp4", 1800, 12, 600, 300), new(2, "run.mov", 8000, 30, 300, 300)], Defaults);
    private static readonly BatchStep A = Defaults.For(Request.Sources[0]);
    private static readonly BatchStep B = Defaults.For(Request.Sources[1]);
    private static string Response(params BatchStep[] steps) => JsonSerializer.Serialize(
        new { action = "preview", explanation = "参数建议", steps }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    [Fact]
    public void SingleItemAdjustmentRecoversFailedPlansAndValidatesChanges()
    {
        using var item = new LibraryItem(new("sprite.mp4", false, "素材", null));
        using var row = new BatchItem(item);
        var video = new Models.VideoInfo(item.Path, 1800, 600, 300, 12, 0, 0, DateTime.UnixEpoch);
        foreach (string key in BatchProtocol.Keys)
        foreach (string extra in BatchProtocol.Formats)
        {
            var plan = A with { Key = key, Extra = extra, StartMs = 153, EndMs = 1782, PlaybackFps = 5, Hue = -21 };
            row.Failed(video, plan, "图集过大");
            Assert.True(row.CanAdjust && !row.Ready);
            using var edit = new BatchAdjustment(row);
            Assert.Equal(plan, edit.Read());
            edit.Form.Size = 128;
            Assert.Equal(128, edit.Read().Size);
            edit.Start = -1;
            Assert.Throws<ArgumentException>(() => edit.Read());
            edit.Start = 0;
            edit.End = 2.3m;
            Assert.Throws<ArgumentException>(() => edit.Read());
            edit.End = 1;
            edit.Playback = null;
            Assert.Throws<ArgumentException>(() => edit.Read());
            edit.Playback = 24;
            edit.Hue = 70.4m;
            Assert.Throws<ArgumentException>(() => edit.Read());
            Assert.False(edit.CanApply);
            Assert.Throws<ArgumentException>(() => edit.Apply());
            Assert.Equal(plan, row.Plan!.Value.Step);
        }
        row.Reset();
        Assert.False(row.CanAdjust);
    }

    [Fact]
    public void BatchInputIsExplicitAndOutputIsMatchedOnlyById()
    {
        var description = BatchProtocol.Describe(Request);
        Assert.Contains("jump.mp4", description);
        Assert.DoesNotContain("storyboard\"", description);
        Assert.DoesNotContain("filePath", description);
        Assert.DoesNotContain("data:image", description);
        Assert.Throws<ArgumentException>(() => BatchProtocol.Describe(Request with { Sources = [Request.Sources[0] with { Name = "/a/b" }] }));
        var proposal = BatchProtocol.Parse(Response(B, A), Request);
        Assert.Equal(0, proposal.Steps[0].StartMs);
        Assert.Equal(6000, proposal.Steps[1].StartMs);
        Assert.Equal(1800, proposal.Steps[0].EndMs);
        Assert.True(proposal.Steps.All(x => x.Unity));
        Assert.Throws<InvalidDataException>(() => BatchProtocol.Parse(Response(A, A), Request));
        Assert.Throws<InvalidDataException>(() => BatchProtocol.Parse(Response(A), Request));
        Assert.Throws<InvalidDataException>(() => BatchProtocol.Parse(Response(A, B with { Id = 9 }), Request));
        Assert.Throws<InvalidDataException>(() => BatchProtocol.Parse(Response(A, B).Replace("\"use\":", "\"path\":\"/tmp\",\"use\":"), Request));
        Assert.Throws<InvalidDataException>(() => BatchProtocol.Parse(Response(A, B).Replace("\"hue\":0,", ""), Request));
        Assert.Throws<ArgumentException>(() => BatchProtocol.Parse(Response(A with { EndMs = 8000 }, B), Request));
        Assert.Throws<ArgumentException>(() => BatchProtocol.Parse(Response(A, B with { Extra = "shell" }), Request));
        Assert.Throws<ArgumentException>(() => BatchProtocol.Parse(Response(A, B with { Fps = 121 }), Request));
        Assert.Throws<ArgumentException>(() => BatchProtocol.Parse(Response(A, B with { Size = -1 }), Request));
        Assert.Throws<ArgumentException>(() => BatchProtocol.Parse(Response(A, B with { Key = "unknown" }), Request));
        Assert.Throws<ArgumentException>(() => BatchProtocol.Parse(Response(A, B with { Loop = true, StartMs = 0, Fps = 60 }), Request));
        Assert.Throws<ArgumentException>(() => BatchProtocol.Parse(Response(A with { Use = false }, B with { Use = false }), Request));
        Assert.Throws<InvalidDataException>(() => BatchProtocol.Parse(Response(A, B).Replace("preview", "export"), Request));
    }

    [Fact]
    public async Task BatchApiIsOptInAndSendsOnlySelectedStoryboardsToConfiguredDestination()
    {
        using var temp = new ScratchDirectory();
        var vault = new FakeVault();
        var cfg = new ApiConfiguration(Path.Combine(temp.Folder, "cfg.json"), vault);
        var handler = new FakeApi { Content = Response(B, A) };
        using var api = new ApiKeyService(cfg, handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.PlanBatchAsync(Request, default));
        Assert.Equal(0, handler.Calls);
        Assert.Equal(0, vault.Reads);
        cfg.Save(true, ApiSettings.OpenAiBaseUrl, ApiSettings.DefaultModel, "input-only", false);
        var proposal = await api.PlanBatchAsync(Request, default);
        Assert.Equal(A, proposal.Steps[0]);
        Assert.DoesNotContain("image_url", handler.Body);
        Assert.DoesNotContain("input-only", handler.Body);
        Assert.Contains("framora_batch", handler.Body);
        cfg.Save(true, "https://api.example/v1", "custom-model", "another-input", false);
        await api.PlanBatchAsync(Request with { Sources = Request.Sources.Select(x => x with { Storyboard = [(byte)x.Id] }).ToArray() }, default);
        using var body = JsonDocument.Parse(handler.Body);
        var content = body.RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal(3, content.GetArrayLength());
        Assert.DoesNotContain("AQ==", content[0].GetProperty("text").GetString());
        Assert.EndsWith("AQ==", content[1].GetProperty("image_url").GetProperty("url").GetString());
        Assert.EndsWith("Ag==", content[2].GetProperty("image_url").GetProperty("url").GetString());
        Assert.Equal("https://api.example/v1/chat/completions", handler.Address);
        handler.Content = Response(A, B).Replace("\"explanation\":\"", "\"explanation\":\"another-input");
        await Assert.ThrowsAsync<InvalidDataException>(() => api.PlanBatchAsync(Request, default));
        cfg.Save(false, "", "", null, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.PlanBatchAsync(Request, default));
        Assert.Equal(3, handler.Calls);
    }

    [MediaFact]
    public async Task WholeBatchIsStagedUntilLastFileAndStaleOrCancelledInputLeavesNoProducts()
    {
        using var temp = new ScratchDirectory();
        var source = Path.Combine(temp.Folder, "green.mp4");
        File.Copy(AnimationTests.Green, source);
        var svc = new FrameExtractorService();
        var batch = new BatchProcessor(svc);
        var output = Path.Combine(temp.Folder, "exports");
        var video = await svc.GetVideoInfoAsync(source, default);
        var first = await batch.PreviewAsync(video, A with { EndMs = 1000, Loop = true, Deduplicate = true }, 6, default);
        var second = await batch.PreviewAsync(video, B with { StartMs = 1000, EndMs = 2000, Size = 128, Hue = 20 }, 6, default);
        Assert.False(Directory.Exists(output));
        Assert.Equal(6, second.Images.Count);
        Assert.NotNull(first.Output.Edits?.Key);
        using var cts = new CancellationTokenSource();
        var cancel = new ProgressSink(p =>
        {
            if (p.Written == 1) cts.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => batch.ExportAsync([first, second], output, cancel, cts.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        var result = await batch.ExportAsync([first, second], output, null, default);
        Assert.Equal(2, Directory.GetDirectories(result).Length);
        Assert.All(Directory.GetDirectories(result), folder =>
        {
            Assert.True(File.Exists(Path.Combine(folder, "sprite.png")));
            Assert.True(File.Exists(Path.Combine(folder, "frames.zip")));
            Assert.True(File.Exists(Path.Combine(folder, "Animation.unitypackage")));
        });
        await File.AppendAllTextAsync(source, "!");
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExportAsync([first, second], output, null, default));
        Assert.Single(Directory.EnumerateFileSystemEntries(output));
    }

    private sealed class ProgressSink(Action<ExportProgress> report) : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value) => report(value);
    }
}
