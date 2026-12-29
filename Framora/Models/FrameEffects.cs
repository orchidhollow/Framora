namespace Framora.Models;

public enum MatteMode { Solid, Effect, Composite }

/// <summary>色相按角度旋转。饱和度、对比度、透明度为百分比，明度为增量。</summary>
public sealed record ColorGrade(int Hue = 0, int Saturation = 100, int Brightness = 0, int Contrast = 100, int Opacity = 100)
{
    public void Validate()
    {
        if (Hue is < -180 or > 180 || Saturation is < 0 or > 200 || Brightness is < -100 or > 100 ||
            Contrast is < 0 or > 200 || Opacity is < 0 or > 100)
            throw new ArgumentException("请检查调色参数。");
    }
}

public readonly record struct BrushPoint(double X, double Y);
/// <summary>点为相对原图的坐标，直径按原图短边的比例保存，便于跨预览分辨率重放。</summary>
public sealed record MaskStroke(BrushPoint[] Points, double Diameter, double Strength, bool Restore)
{
    public void Validate()
    {
        if (Points is not { Length: > 0 and <= 8192 } ||
            !(Diameter is > 0 and <= 1 && Strength is > 0 and <= 1) ||
            Points.Any(p => !(p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1)))
            throw new ArgumentException("画笔轨迹无效。");
    }
}

public sealed record FrameLayer(bool OverrideKey = false, BackgroundKey? Key = null,
    ColorGrade? Grade = null, MaskStroke[]? Strokes = null)
{
    public void Validate()
    {
        Key?.Validate();
        Grade?.Validate();
        if (Strokes == null) return;
        if (Strokes.Length > 500 || Strokes.Any(s => s == null))
            throw new ArgumentException("单帧画笔操作过多。");
        foreach (var stroke in Strokes) stroke.Validate();
    }
}

/// <summary>以整段共用的画布保持动画锚点。先等比装入画布，再按 X、Y 百分比缩放和平移。</summary>
public sealed record CanvasLayout(int Width, int Height, double ScaleX = 100, double ScaleY = 100,
    double OffsetX = 0, double OffsetY = 0, bool MirrorX = false, bool MirrorY = false,
    bool PixelArt = false)
{
    public void Validate()
    {
        if (Width is < 1 or > 16384 || Height is < 1 or > 16384 || (long)Width * Height > 64_000_000)
            throw new ArgumentException("画布边长需在 1 到 16384 像素之间，总像素不超过 6400 万。");
        if (!(ScaleX is >= 1 and <= 2000 && ScaleY is >= 1 and <= 2000 &&
              OffsetX is >= -131072 and <= 131072 && OffsetY is >= -131072 and <= 131072))
            throw new ArgumentException("请检查缩放和偏移参数。");
    }

    public (double Left, double Top, double W, double H) Placement(int inputWidth, int inputHeight)
    {
        double factor = Math.Min(Width / (double)inputWidth, Height / (double)inputHeight);
        double w = inputWidth * factor * ScaleX / 100, h = inputHeight * factor * ScaleY / 100;
        return ((Width - w) / 2 + OffsetX, (Height - h) / 2 + OffsetY, w, h);
    }

    public BrushPoint? ToSource(double x, double y, int inputWidth, int inputHeight)
    {
        var (left, top, w, h) = Placement(inputWidth, inputHeight);
        var u = (x * Width - left) / w;
        var v = (y * Height - top) / h;
        if (u is < 0 or > 1 || v is < 0 or > 1) return null;
        return new(MirrorX ? 1 - u : u, MirrorY ? 1 - v : v);
    }
}
