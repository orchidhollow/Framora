namespace Framora.Models;

/// <summary>左闭右开区间，单位为毫秒。帧数估算只用于预算和进度。</summary>
public sealed record FrameRange(long StartMs, long EndMs, int Fps)
{
    public long DurationMs => EndMs - StartMs;
    public long EstimatedFrames => (DurationMs * Fps + 999) / 1000;
    public int PreviewStride => (int)Math.Max(1, (EstimatedFrames + 95) / 96);

    public void Validate(long videoDurationMs)
    {
        if (StartMs < 0 || StartMs >= EndMs || EndMs > videoDurationMs)
            throw new ArgumentException("选段需要在视频范围内，且结束时间应晚于开始时间。");
        if (Fps is < 1 or > 120)
            throw new ArgumentException("帧率应在 1 到 120 fps 之间。");
    }
}

public sealed record OutputOptions(string Format, bool IncludeSheet, int Columns)
{
    public void Validate()
    {
        if (Format is not ("png" or "jpg"))
            throw new ArgumentException("请选择 PNG 或 JPG 图片序列。");
        if (Columns is < 1 or > 32)
            throw new ArgumentException("精灵图列数应在 1 到 32 之间。");
    }

    public (int Width, int Height, int Rows) SheetSize(VideoInfo video, long frames)
    {
        Validate();
        var rows = (frames + Columns - 1) / Columns;
        long w = video.Width * (long)Columns, h = video.Height * rows;
        if (frames <= 0 || w > 16384 || h > 16384 || w * h > 64_000_000)
            throw new ArgumentException("精灵图过大，请缩短选段、降低帧率、调整列数或仅导出序列。");
        return ((int)w, (int)h, (int)rows);
    }
}

public sealed record PreviewFrames(FrameRange Range, IReadOnlyList<byte[]> Images);
public sealed record ExportProgress(long Written, long Expected, string Stage);
public sealed record ExportResult(string Folder, int FrameCount, bool HasSheet);
