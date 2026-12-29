using Framora.Models;
using Framora.Services;
using Xunit;

namespace Framora.Tests;

public class ClipStoreTests
{
    [Fact]
    public async Task ReopeningAfterArchiveRoundingVerifiesContentAndStillReadsLegacyDrafts()
    {
        using var temp = new ScratchDirectory();
        var project = ProjectWorkspace.Create(temp.Folder, "压缩包迁移");
        var file = Path.Combine(project.DirectoryPath("Media"), "Fox-Green.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.Copy(AnimationTests.Green, file);
        project.Save([file]);
        var info = new FileInfo(file);
        var original = new VideoInfo(file, 2000, 480, 352, 24, 0, info.Length, info.LastWriteTimeUtc);
        var edits = new FrameEdits([3, 2, 1], new(37, 227, 83));
        var store = new ClipStore(project.DirectoryPath("Drafts"), project);
        await store.SaveAsync(new(original, new(0, 2000, 12), edits, 1, true, true, true, 3, "PNG", 9), default);
        string path = Assert.Single(Directory.GetFiles(project.DirectoryPath("Drafts")));
        string current = await File.ReadAllTextAsync(path);
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(current)!.AsObject();
        Assert.True(legacy.Remove("SourceSha256"));
        await File.WriteAllTextAsync(path, legacy.ToJsonString());
        Assert.NotNull(await store.LoadAsync(original, default));
        File.SetLastWriteTimeUtc(file, new DateTime(2024, 12, 29, 0, 0, 0, DateTimeKind.Utc));
        var restored = original with { LastWriteUtc = File.GetLastWriteTimeUtc(file) };
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(restored, default));
        await File.WriteAllTextAsync(path, current);
        var loaded = await store.LoadAsync(restored, default);
        Assert.Equal(restored, loaded!.Source);
        Assert.Equal(edits.Order, loaded.Edits.Order);
        Assert.Equal(9, loaded.PlaybackFps);
        // 即使文件长度、时间戳和媒体参数都没变，替换内容也不能套用旧编辑。
        using (var replacement = File.OpenWrite(file)) replacement.WriteByte(0xff);
        File.SetLastWriteTimeUtc(file, restored.LastWriteUtc);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(restored, default));
    }

    [Fact]
    public async Task SavesOnlyAcceptedStateAndRejectsMismatchedSources()
    {
        using var temp = new ScratchDirectory();
        var source = Path.Combine(temp.Folder, "测试片.mp4");
        await File.WriteAllBytesAsync(source, [1, 2, 3]);
        var file = new FileInfo(source);
        var video = new VideoInfo(source, 2000, 480, 352, 24, 0, file.Length, file.LastWriteTimeUtc);
        var path = Path.Combine(temp.Folder, "drafts");
        var store = new ClipStore(path);
        Assert.Null(await store.LoadAsync(video, default));
        Assert.False(Directory.Exists(path));
        var edits = new FrameEdits([10, 4, 1], new(0, 240, 0),
            new Dictionary<int, byte[]> { [4] = await File.ReadAllBytesAsync(AnimationTests.Fox) });
        var state = new ClipState(video, new(0, 2000, 12), edits, 1, true, true, true, 3, "PNG", 6)
            { History = [new FrameEdits()] };
        await store.SaveAsync(state, default);
        var json = Assert.Single(Directory.GetFiles(path));
        Assert.DoesNotContain("History", await File.ReadAllTextAsync(json));
        var loaded = await new ClipStore(path).LoadAsync(video, default);
        Assert.NotNull(loaded);
        Assert.Equal(state.Range, loaded.Range);
        Assert.Equal(6, loaded.PlaybackFps);
        Assert.Equal(state.Edits.Key, loaded.Edits.Key);
        Assert.Equal(state.Edits.Order, loaded.Edits.Order);
        Assert.Equal(state.Edits.Patches![4], loaded.Edits.Patches![4]);
        Assert.Empty(loaded.History);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.SaveAsync(state with { PlaybackFps = 9 }, new CancellationToken(true)));
        Assert.Equal(6, (await store.LoadAsync(video, default))!.PlaybackFps);
        await store.SaveAsync(state with { PlaybackFps = 8 }, default);
        Assert.Single(Directory.EnumerateFileSystemEntries(path));
        Assert.Equal(8, (await store.LoadAsync(video, default))!.PlaybackFps);
        await File.AppendAllTextAsync(source, "!");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(state, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(video with { Length = 4 }, default));
    }

    [MediaFact]
    public async Task PlaybackRateChangesTimingWithoutChangingSamplingOrSpritePixels()
    {
        using var temp = new ScratchDirectory();
        var service = new FrameExtractorService();
        var clip = await service.GetVideoInfoAsync(AnimationTests.Green, default);
        var range = new FrameRange(0, 2000, 12);
        var order = Enumerable.Range(0, 12).Select(i => i * 2).ToArray();
        var frames = new FrameEdits(order, new(37, 227, 83));
        var output = new OutputOptions("png", true, 4, true, frames, 6);
        var result = await service.ExportAsync(clip, range, output, temp.Folder, null, default);
        Assert.Equal(12, result.FrameCount);
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(result.Folder, "sprite.json")));
        var root = json.RootElement;
        Assert.Equal(6, root.GetProperty("fps").GetInt32());
        Assert.Equal(12, root.GetProperty("sampleFps").GetInt32());
        Assert.Equal(2000, root.GetProperty("durationMs").GetInt32());
        Assert.Equal(order, root.GetProperty("frames").EnumerateArray().Select(x => x.GetProperty("sourceIndex").GetInt32()));
        var originals = await service.PreviewAsync(clip, range, default);
        for (int i = 0; i < order.Length; i++)
        {
            var expected = FrameProcessor.RemoveBackground(originals.Images[order[i]], frames.Key!, default);
            Assert.Equal(expected, await File.ReadAllBytesAsync(Path.Combine(result.Folder, $"frame_{i+1:0000}.png")));
        }
        Assert.Throws<ArgumentException>(() => (output with { PlaybackFps = 0 }).Validate());
        Assert.Throws<ArgumentException>(() => (output with { PlaybackFps = 121 }).Validate());
    }
}
