using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Framora.Controls;

/// <summary>在同一张缩略图上画分格线和尾部遮罩。改动数字不需要重复解码大图。</summary>
public sealed class SpriteGrid : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty = AvaloniaProperty.Register<SpriteGrid, Bitmap?>(nameof(Source));
    public static readonly StyledProperty<decimal?> ColumnsProperty = AvaloniaProperty.Register<SpriteGrid, decimal?>(nameof(Columns));
    public static readonly StyledProperty<decimal?> RowsProperty = AvaloniaProperty.Register<SpriteGrid, decimal?>(nameof(Rows));
    public static readonly StyledProperty<decimal?> CountProperty = AvaloniaProperty.Register<SpriteGrid, decimal?>(nameof(Count));
    public Bitmap? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public decimal? Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public decimal? Rows { get => GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public decimal? Count { get => GetValue(CountProperty); set => SetValue(CountProperty, value); }

    static SpriteGrid() => AffectsRender<SpriteGrid>(SourceProperty, ColumnsProperty, RowsProperty, CountProperty);

    private static readonly Pen GridPen = new(Brush.Parse("#A774DBBF"), 1);
    private static readonly IBrush HiddenCells = Brush.Parse("#B40C1016");

    public override void Render(DrawingContext context)
    {
        if (Source is not { } sheet || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        double scale = Math.Min(Bounds.Width / sheet.Size.Width, Bounds.Height / sheet.Size.Height);
        var region = new Rect(Bounds.Size).CenterRect(new Rect(sheet.Size * scale));
        context.DrawImage(sheet, region);
        if (Columns is not (>= 1 and <= 128) || Rows is not (>= 1 and <= 10000)) return;
        int cols = (int)Columns.Value, rows = (int)Rows.Value;
        double w = region.Width / cols, h = region.Height / rows;
        if (w >= 4)
            for (int x = 1; x < cols; x++)
                context.DrawLine(GridPen, new(region.X + w * x, region.Y), new(region.X + w * x, region.Bottom));
        if (h >= 4)
            for (int y = 1; y < rows; y++)
                context.DrawLine(GridPen, new(region.X, region.Y + h * y), new(region.Right, region.Y + h * y));
        if (Count is > 0 && Count < rows * cols)
        {
            int n = (int)Count.Value;
            double x = region.X + w * (n % cols), y = region.Y + h * (n / cols);
            context.FillRectangle(HiddenCells, new(x, y, region.Right - x, h));
            if (n / cols + 1 < rows)
                context.FillRectangle(HiddenCells, new(region.X, y + h, region.Width, region.Bottom - y - h));
        }
        context.DrawRectangle(null, GridPen, region);
    }
}
