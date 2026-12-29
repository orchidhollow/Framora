namespace Framora.Models;

/// <summary>左闭右开区间，单位为毫秒。帧数估算只用于预算和进度。</summary>
public sealed record FrameRange(long StartMs, long EndMs, int Fps)
{
    public long DurationMs => EndMs - StartMs;
    public long EstimatedFrames => (DurationMs * Fps + 999) / 1000;
    public const int PreviewLimit = 240;
    public int PreviewStride => (int)Math.Max(1, (EstimatedFrames + PreviewLimit - 1) / PreviewLimit);

    public void Validate(long videoDurationMs)
    {
        if (StartMs < 0 || StartMs >= EndMs || EndMs > videoDurationMs)
            throw new ArgumentException("选段需要在视频范围内，且结束时间应晚于开始时间。");
        if (Fps is < 1 or > 120)
            throw new ArgumentException("帧率应在 1 到 120 fps 之间。");
    }
}

/// <summary>编辑顺序采用从零开始的原采样编号。空顺序代表保留全部原始帧。</summary>
public sealed record FrameEdits(int[]? Order = null, BackgroundKey? Key = null,
    IReadOnlyDictionary<int, byte[]>? Patches = null, ColorGrade? Grade = null,
    IReadOnlyDictionary<int, FrameLayer>? Layers = null, CanvasLayout? Canvas = null)
{
    public bool HasPixels => Key != null || Patches?.Count > 0 || Grade != null || Layers?.Count > 0 || Canvas != null;
    public bool HasChanges => Order != null || HasPixels;
    public FrameLayer? LayerAt(int sourceIndex) => Layers?.GetValueOrDefault(sourceIndex);
    public BackgroundKey? KeyAt(int sourceIndex) => LayerAt(sourceIndex) is { OverrideKey: true } layer ? layer.Key : Key;
    public int SourceIndex(int position) => Order?[position] ?? position;
    public int Count(int originalCount) => Order?.Length ?? originalCount;
    public void Validate(long originalCount)
    {
        if (Order != null && (Order.Length == 0 || Order.Any(i => i < 0 || i >= originalCount) ||
                             Order.Distinct().Count() != Order.Length))
            throw new ArgumentException("帧列表已失效，请更新选段预览。");
        if (Patches?.Keys.Any(i => i < 0 || i >= originalCount) == true)
            throw new ArgumentException("修正帧超出选段范围。");
        Key?.Validate();
        Grade?.Validate();
        Canvas?.Validate();
        if (Layers == null) return;
        if (Layers.Any(k => k.Key < 0 || k.Key >= originalCount || k.Value == null))
            throw new ArgumentException("局部调整超出选段范围。");
        foreach (var layer in Layers.Values) layer.Validate();
    }
}

public sealed record BackgroundKey(byte R, byte G, byte B, int Tolerance = 42, int Feather = 32, bool EdgeOnly = false, bool Despill = true,
    MatteMode Mode = MatteMode.Solid, int Mix = 100, int Cleanup = 0, int[]? Protect = null, int ProtectRadius = 24)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    public void Validate()
    {
        if (Tolerance is < 0 or > 220 || Feather is < 0 or > 160 || !Enum.IsDefined(Mode) ||
            Mix is < 0 or > 100 || Cleanup is < 0 or > 100 || ProtectRadius is < 1 or > 120 ||
            Protect is { Length: > 16 } || Protect?.Any(c => c is < 0 or > 0xFFFFFF) == true)
            throw new ArgumentException("请检查抠图容差与边缘柔化参数。");
    }
}

[Flags]
public enum AnimationExtras
{
    None = 0, Zip = 1, Gif = 2, Apng = 4, WebM = 8, Mp4 = 16, Mov = 32, Svg = 64
}

public sealed record OutputOptions(string Format, bool IncludeSheet, int Columns, bool UnityPackage = false,
    FrameEdits? Edits = null, int? PlaybackFps = null, AnimationExtras Extras = AnimationExtras.None)
{
    public int AnimationRate(FrameRange range) => PlaybackFps ?? range.Fps;

    public void Validate()
    {
        if (((int)Extras & ~127) != 0) throw new ArgumentException("导出格式无效。");
        if (Format is not ("png" or "jpg"))
            throw new ArgumentException("请选择 PNG 或 JPG 图片序列。");
        if (Format != "png" && (UnityPackage || Edits?.HasPixels == true || (Extras & ~AnimationExtras.Zip) != 0))
            throw new ArgumentException("透明帧、修正帧与 Unity 动画包需要 PNG 格式。");
        if (PlaybackFps is < 1 or > 120)
            throw new ArgumentException("动画播放帧率应在 1 到 120 fps 之间。");
        if (Columns is < 1 or > 32)
            throw new ArgumentException("精灵图列数应在 1 到 32 之间。");
    }

    public (int Width, int Height) Dimensions(VideoInfo video) => Edits?.Canvas is { } layout
        ? (layout.Width, layout.Height) : (video.Width, video.Height);

    public (int Width, int Height, int Rows) SheetSize(VideoInfo video, long frames)
    {
        Validate();
        var rows = (frames + Columns - 1) / Columns;
        var dimensions = Dimensions(video);
        long w = dimensions.Width * (long)Columns, h = dimensions.Height * rows;
        if (frames <= 0 || w > 16384 || h > 16384 || w * h > 64_000_000)
            throw new ArgumentException("精灵图过大，请缩短选段、降低帧率、调整列数或仅导出序列。");
        return ((int)w, (int)h, (int)rows);
    }
}

public sealed record PreviewFrames(FrameRange Range, IReadOnlyList<byte[]> Images);
public sealed record ExportProgress(long Written, long Expected, string Stage);
public sealed record ExportResult(string Folder, int FrameCount, bool HasSheet);
