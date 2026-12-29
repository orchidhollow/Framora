using Framora.Models;

namespace Framora.Services;

public interface IFrameExtractor
{
    Task<VideoInfo> GetVideoInfoAsync(string videoPath, CancellationToken ct);
    Task<byte[]> GetStoryboardAsync(VideoInfo video, CancellationToken ct);
    Task<PreviewFrames> PreviewAsync(VideoInfo video, FrameRange range, CancellationToken ct);
    Task<ExportResult> ExportAsync(VideoInfo video, FrameRange range, OutputOptions options,
        string outputDirectory, IProgress<ExportProgress>? progress, CancellationToken ct);
}
