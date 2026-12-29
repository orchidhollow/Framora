using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSheetPreview))]
    [NotifyPropertyChangedFor(nameof(SheetPreviewHeight))]
    private RenderTargetBitmap? _sheetPreview;
    public bool HasSheetPreview => SheetPreview != null;
    public double SheetPreviewHeight => (SheetPreview?.PixelSize.Height ?? 0) / 2d;

    // 复用当前预览帧，只在内存中排版，不调用导出服务。
    private void BuildSheetPreview(int columns, int rows, int width, int height)
    {
        ClearSheetPreview();
        double scale = Math.Min(796d / width, 352d / height);
        var size = new PixelSize(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
        var bitmap = new RenderTargetBitmap(size);
        try
        {
            using (var context = bitmap.CreateDrawingContext())
            {
                double w = size.Width / (double)columns, h = size.Height / (double)rows;
                var checker = Brush.Parse("#383C45");
                var dark = Brush.Parse("#252830");
                for (int i = 0; i < rows * columns; i++)
                {
                    var cell = new Rect(i % columns * w, i / columns * h, w, h);
                    if (i < _frames.Count) context.DrawImage(_frames[i], cell);
                    else
                    {
                        using var clip = context.PushClip(cell);
                        context.DrawRectangle(dark, null, cell);
                        for (int y = 0; y < h; y += 12)
                            for (int x = y % 24; x < w; x += 24)
                                context.DrawRectangle(checker, null, new Rect(cell.X + x, cell.Y + y, 12, 12));
                    }
                }
            }
            SheetPreview = bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private void ClearSheetPreview()
    {
        var previous = SheetPreview;
        SheetPreview = null;
        previous?.Dispose();
    }
}
