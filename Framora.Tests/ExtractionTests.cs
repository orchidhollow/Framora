using System.Text.Json;
using Framora.Models;
using Framora.Services;
using Framora.ViewModels;
using SkiaSharp;
using Xunit;

namespace Framora.Tests;

internal sealed class MediaFactAttribute : FactAttribute
{
    public MediaFactAttribute()
    {
        try { FFmpegService.Find(); }
        catch (FileNotFoundException) { Skip = "需要 FFmpeg 和 FFprobe。"; }
    }
}

public class ExtractionTests
{
    private readonly FrameExtractorService _media = new();

    [Fact]
    public async Task StalledProbeTimesOutWithoutConflatingUserCancellation()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temp = new ScratchDirectory();
        string slowProbe = Path.Combine(temp.Folder, "probe");
        await File.WriteAllTextAsync(slowProbe, "#!/bin/sh\nexec sleep 20\n");
        File.SetUnixFileMode(slowProbe, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var extractor = new FrameExtractorService(() => new(slowProbe, slowProbe), TimeSpan.FromMilliseconds(220));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ex = await Assert.ThrowsAsync<IOException>(() => extractor.GetVideoInfoAsync(MainWindowViewModel.SamplePath, limit.Token));
        Assert.Contains("超时", ex.Message);
        using var user = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => extractor.GetVideoInfoAsync(MainWindowViewModel.SamplePath, user.Token));
    }

    [MediaFact]
    public async Task ProbePreviewAndExportAgreeOnCountAndDimensions()
    {
        using var temp = new ScratchDirectory();
        var path = Path.Combine(temp.Folder, "样片 100% (A).mp4");
        File.Copy(MainWindowViewModel.SamplePath, path);
        var video = await _media.GetVideoInfoAsync(path, default);
        Assert.Equal(4000, video.DurationMs);
        Assert.Equal((960, 540), (video.Width, video.Height));
        Assert.Equal(24d, video.OriginalFps);
        using var board = SKBitmap.Decode(await _media.GetStoryboardAsync(video, default));
        Assert.Equal((1152, 486), (board.Width, board.Height));
        var range = new FrameRange(500, 1500, 12);
        var preview = await _media.PreviewAsync(video, range, default);
        Assert.Equal(12, preview.Images.Count);
        var progress = new List<ExportProgress>();
        var result = await _media.ExportAsync(video, range, new("png", true, 5), temp.Folder,
            new InlineProgress(progress.Add), default);
        Assert.Equal(12, result.FrameCount);
        Assert.Equal(12, Directory.GetFiles(result.Folder, "frame_*.png").Length);
        Assert.Contains(progress, p => p.Written == 12);
        using var sheet = SKBitmap.Decode(Path.Combine(result.Folder, "sprite.png"));
        Assert.Equal((4800, 1620), (sheet.Width, sheet.Height));
        Assert.Equal(0, sheet.GetPixel(2010, 1200).Alpha);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(result.Folder, "sprite.json")));
        var frames = doc.RootElement.GetProperty("frames");
        Assert.Equal(12, frames.GetArrayLength());
        for (int i = 0; i < 12; i++)
        {
            var record = frames[i];
            var framePath = Path.Combine(result.Folder, record.GetProperty("file").GetString()!);
            using var frame = SKBitmap.Decode(framePath);
            int x = record.GetProperty("x").GetInt32(), y = record.GetProperty("y").GetInt32();
            Assert.Equal((i % 5 * 960, i / 5 * 540), (x, y));
            Assert.Equal(frame.GetPixel(455, 362), sheet.GetPixel(x + 455, y + 362));
        }
    }

    [MediaFact]
    public async Task RepeatedExportsKeepOldFilesAndJpegUsesNumberedImages()
    {
        using var temp = new ScratchDirectory();
        var oldPath = Path.Combine(temp.Folder, "frame_0001.jpg");
        await File.WriteAllTextAsync(oldPath, "keep");
        var video = await _media.GetVideoInfoAsync(MainWindowViewModel.SamplePath, default);
        var first = await _media.ExportAsync(video, new(0, 2000, 12), new("jpg", false, 6), temp.Folder, null, default);
        var second = await _media.ExportAsync(video, new(0, 1000, 12), new("jpg", false, 6), temp.Folder, null, default);
        Assert.NotEqual(first.Folder, second.Folder);
        Assert.Equal(24, Directory.GetFiles(first.Folder, "*.jpg").Length);
        Assert.Equal(12, Directory.GetFiles(second.Folder, "*.jpg").Length);
        Assert.Equal("keep", await File.ReadAllTextAsync(oldPath));
        Assert.True(File.Exists(Path.Combine(second.Folder, "frame_0012.jpg")));
        Assert.Empty(Directory.GetFiles(second.Folder, "*%*"));
        Assert.Empty(Directory.GetFiles(second.Folder, "*.json"));
        using var frame = SKBitmap.Decode(Path.Combine(second.Folder, "frame_0001.jpg"));
        Assert.Equal((960, 540), (frame.Width, frame.Height));
    }

    [MediaFact]
    public async Task CancelDuringRealEncodingRemovesOnlyThisTasksStagingDirectory()
    {
        using var temp = new ScratchDirectory();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var video = await _media.GetVideoInfoAsync(MainWindowViewModel.SamplePath, default);
        var old = Directory.CreateDirectory(Path.Combine(temp.Folder, "previous")).FullName;
        await File.WriteAllTextAsync(Path.Combine(old, "frame_0001.png"), "keep");
        var job = _media.ExportAsync(video, new(0, 4000, 120), new("png", false, 6), temp.Folder, null, cancel.Token);
        while (!job.IsCompleted && !Directory.EnumerateFiles(temp.Folder, "frame_0003.png", SearchOption.AllDirectories).Any())
            await Task.Delay(5);
        Assert.False(job.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job);
        Assert.Equal([old], Directory.GetDirectories(temp.Folder));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(old, "frame_0001.png")));
    }

    [MediaFact]
    public async Task RejectsModifiedSourceAndCancelledRequestsBeforeCreatingOutput()
    {
        using var temp = new ScratchDirectory();
        var input = Path.Combine(temp.Folder, "clip.mp4");
        File.Copy(MainWindowViewModel.SamplePath, input);
        var video = await _media.GetVideoInfoAsync(input, default);
        string output = Path.Combine(temp.Folder, "output");
        Task<ExportResult> Export(CancellationToken ct) => _media.ExportAsync(video,
            new(100, 200, 1), new("png", false, 6), output, null, ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Export(new CancellationToken(true)));
        await File.AppendAllTextAsync(input, "changed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Export(default));
        Assert.False(Directory.Exists(output));
    }

    [MediaFact]
    public async Task LargeSamplesAreBoundedAndVeryShortClipsStillShowOneFrame()
    {
        var video = await _media.GetVideoInfoAsync(MainWindowViewModel.SamplePath, default);
        var preview = await _media.PreviewAsync(video, new FrameRange(0, 4000, 120), default);
        Assert.Equal(FrameRange.PreviewLimit, preview.Images.Count);
        Assert.Single((await _media.PreviewAsync(video, new FrameRange(0, 60, 1), default)).Images);
    }

    [MediaFact]
    public async Task PortraitRotationAppliesToLongTimelinePreviewAndSpriteCoordinates()
    {
        using var temp = new ScratchDirectory();
        var encoder = FFmpegService.Find().Encoder;
        await LocalProcess.RunAsync(encoder, temp.Folder,
            ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=6:duration=46",
             "-c:v", "mpeg4", "landscape.mp4"], default);
        await LocalProcess.RunAsync(encoder, temp.Folder,
            ["-v", "error", "-display_rotation", "90", "-i", "landscape.mp4", "-c", "copy", "portrait.mp4"], default);
        var video = await _media.GetVideoInfoAsync(Path.Combine(temp.Folder, "portrait.mp4"), default);
        Assert.Equal((90, 160, 46000L), (video.Width, video.Height, video.DurationMs));
        using var board = SKBitmap.Decode(await _media.GetStoryboardAsync(video, default));
        Assert.Equal((1152, 486), (board.Width, board.Height));
        for (var i = 0; i < 12; i++)
        {
            var center = board.GetPixel(i % 4 * 288 + 144, i / 4 * 162 + 81);
            Assert.True(center.Red + center.Green + center.Blue > 50, $"第 {i + 1} 格为空。");
        }
        var range = new FrameRange(45000, 46000, 6);
        var preview = await _media.PreviewAsync(video, range, default);
        Assert.Equal(6, preview.Images.Count);
        using var first = SKBitmap.Decode(preview.Images[0]);
        Assert.Equal((90, 160), (first.Width, first.Height));
        var result = await _media.ExportAsync(video, range, new("png", true, 3), temp.Folder, null, default);
        using var sprite = SKBitmap.Decode(Path.Combine(result.Folder, "sprite.png"));
        Assert.Equal((270, 320), (sprite.Width, sprite.Height));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(result.Folder, "sprite.json")));
        var last = doc.RootElement.GetProperty("frames")[5];
        Assert.Equal((180, 160), (last.GetProperty("x").GetInt32(), last.GetProperty("y").GetInt32()));
    }

    [MediaFact]
    public async Task VariableRateClipChangesColorAtTheSameTimeInPreviewAndExport()
    {
        using var temp = new ScratchDirectory();
        // 红色 6 fps 两秒，蓝色 24 fps 两秒。选取中间两秒应各得到 12 帧。
        await LocalProcess.RunAsync(FFmpegService.Find().Encoder, temp.Folder,
            ["-v", "error", "-f", "lavfi", "-i", "color=red:size=160x90:rate=24:duration=4",
             "-vf", "drawbox=color=blue:t=fill:enable='gte(t,2)',select='gte(t,2)+not(mod(n,4))'",
             "-fps_mode", "vfr", "-c:v", "mpeg4", "vfr.mp4"], default);
        var video = await _media.GetVideoInfoAsync(Path.Combine(temp.Folder, "vfr.mp4"), default);
        Assert.Equal(15d, video.OriginalFps, 2);
        var range = new FrameRange(1000, 3000, 12);
        var preview = await _media.PreviewAsync(video, range, default);
        var result = await _media.ExportAsync(video, range, new("png", false, 6), temp.Folder, null, default);
        Assert.Equal(24, preview.Images.Count);
        Assert.Equal(24, result.FrameCount);
        for (int i = 0; i < 24; i++)
        {
            using var small = SKBitmap.Decode(preview.Images[i]);
            using var full = SKBitmap.Decode(Path.Combine(result.Folder, $"frame_{i + 1:0000}.png"));
            foreach (var image in new[] { small, full })
            {
                var pixel = image.GetPixel(20, 20);
                Assert.True(i < 12 ? pixel.Red > 200 : pixel.Blue > 200, $"第 {i + 1} 帧颜色与时间不符。");
            }
        }
    }

    [MediaFact]
    public async Task AudioOnlyIsRejectedDuringImport()
    {
        using var temp = new ScratchDirectory();
        await LocalProcess.RunAsync(FFmpegService.Find().Encoder, temp.Folder,
            ["-v","error","-f","lavfi","-i","anullsrc=r=44100:cl=mono","-t","1","-c:a","aac","audio.mp4"],default);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _media.GetVideoInfoAsync(Path.Combine(temp.Folder, "audio.mp4"), default));
        Assert.Contains("视频轨道", ex.Message);
    }

    private sealed class InlineProgress(Action<ExportProgress> action) : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value) => action(value);
    }
}
