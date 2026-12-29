namespace Framora.Models;

/// <summary>只记录本地媒体的引用。文件发生变化时，旧预览不能用于导出。</summary>
public sealed record VideoInfo(string FilePath, long DurationMs, int Width, int Height,
    double OriginalFps, int StreamIndex, long Length, DateTime LastWriteUtc)
{
    public bool HasAlpha { get; init; }
    public bool IsAnimatedImage { get; init; }
    public string? AlphaCodec { get; init; }

    public void EnsureUnchanged()
    {
        var file = new FileInfo(FilePath);
        if (!file.Exists || file.Length != Length || file.LastWriteTimeUtc != LastWriteUtc)
            throw new InvalidOperationException("源视频已移动或修改，请重新导入。");
    }

    public static string Timecode(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(milliseconds);
        var prefix = time.TotalHours >= 1 ? $"{(int)time.TotalHours:00}:" : "";
        return $"{prefix}{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
    }

    public override string ToString() =>
        $"{Width} × {Height}    ·    {OriginalFps:0.##} fps    ·    {Timecode(DurationMs)}";
}
