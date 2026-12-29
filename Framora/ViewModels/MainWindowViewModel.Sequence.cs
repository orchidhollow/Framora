using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    private string[] _sequence = [];
    private int _imageWidth, _imageHeight;
    [ObservableProperty] private Bitmap? _tilePreview;
    [ObservableProperty] private bool _sequenceDialog;
    [ObservableProperty] private decimal? _sequenceRate = 12;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TileSummary))] private decimal? _tileColumns = 1;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TileSummary))] private decimal? _tileRows = 1;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TileSummary))] private decimal? _tileCount = 0;
    public string TileSummary
    {
        get
        {
            if (_imageWidth == 0 || _imageHeight == 0) return "";
            if (TileColumns is not (>= 1 and <= 128) || TileRows is not (>= 1 and <= SequenceImporter.MaxEntries)
                || TileCount is not >= 0 || TileColumns != decimal.Truncate(TileColumns.Value) ||
                TileRows != decimal.Truncate(TileRows.Value) || TileCount != decimal.Truncate(TileCount.Value))
                return "请填写完整的整数行列和有效帧数。";
            int cols = (int)TileColumns, rows = (int)TileRows;
            if (_imageWidth % cols != 0 || _imageHeight % rows != 0)
                return $"原图 {_imageWidth} × {_imageHeight}，当前行列不能均分。";
            if (cols * rows > SequenceImporter.MaxEntries || TileCount > cols * rows)
                return "最多拆分 10000 格，有效帧数需在格数内。";
            int count = TileCount == 0 ? rows * cols : (int)TileCount;
            return $"每帧 {_imageWidth / cols} × {_imageHeight / rows} px   ·   {count} 帧" +
                (count == cols * rows ? "" : $"   ·   跳过末尾 {cols * rows - count} 格");
        }
    }
    public bool SingleSheet => _sequence.Length == 1 && !SequenceImporter.IsZip(_sequence[0]);
    public string SequenceHeading => SingleSheet ? "拆分精灵图" : "导入图片序列";
    public string SequenceDetail => _sequence.Length == 0 ? "" : _sequence.Length == 1 ? Path.GetFileName(_sequence[0]) :
        $"{_sequence.Length} 张图片    ·    {Path.GetFileName(_sequence[0])}  →  {Path.GetFileName(_sequence[^1])}";
    public string SequenceTip => SingleSheet
        ? "按从左到右、从上到下拆分。有效帧数为 0 时保留所有格子。单张图片可按 1 行 1 列导入。"
        : "按文件名中的数字顺序排列。每张静态图片应具有相同尺寸，透明通道将保留。";

    partial void OnSequenceDialogChanged(bool value)
    {
        OnPropertyChanged(nameof(SingleSheet));
        OnPropertyChanged(nameof(SequenceHeading));
        OnPropertyChanged(nameof(SequenceDetail));
        OnPropertyChanged(nameof(SequenceTip));
        RefreshActions();
    }

    public async Task PrepareSequenceAsync(IEnumerable<string> files)
    {
        if (!HasProject || !CanEdit) return;
        _sequence = SequenceImporter.Ordered(files);
        if (_sequence.Length == 0) return;
        Pause();
        TileColumns = TileRows = 1;
        TileCount = 0;
        SequenceRate = 12;
        HasError = false;
        StatusText = "";
        if (SingleSheet)
        {
            string path = _sequence[0];
            await RunAsync("正在读取精灵图…", async ct =>
            {
                if (!MediaCatalog.IsImage(path)) throw new ArgumentException("请选择一张静态精灵图。");
                var image = await MediaCatalog.ReadImageAsync(path, 896, ct);
                var layout = await Task.Run(() => SequenceImporter.ReadSpriteLayout(path, image.Width, image.Height), ct);
                ct.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(image.Bytes, writable: false);
                TilePreview = new Bitmap(stream);
                _imageWidth = image.Width;
                _imageHeight = image.Height;
                TileColumns = layout?.Columns ?? 1;
                TileRows = layout?.Rows ?? 1;
                TileCount = layout?.Count ?? 0;
                SequenceRate = layout?.Fps ?? 12;
                OnPropertyChanged(nameof(TileSummary));
                StatusText = layout == null ? "" : "已读取 sprite.json 的网格、有效帧数和播放帧率，可手动修改。";
            });
            if (TilePreview == null || _disposed) { ClearSequence(); return; }
        }
        SequenceDialog = true;
    }

    private void ClearSequence()
    {
        _sequence = [];
        SequenceDialog = false;
        var previous = TilePreview;
        TilePreview = null;
        previous?.Dispose();
        _imageWidth = _imageHeight = 0;
    }

    [RelayCommand]
    public void DismissSequence()
    {
        if (IsBusy) return;
        ClearSequence();
        StatusText = "已取消序列导入。";
    }

    [RelayCommand]
    public async Task ImportSequenceAsync()
    {
        if (!SequenceDialog || IsBusy || !HasProject) return;
        static int Number(decimal? value, int min, int max)
        {
            if (value == null || value.Value != decimal.Truncate(value.Value) || value < min || value > max)
                throw new ArgumentException("请检查帧率和行列数，使用有效整数。");
            return (int)value.Value;
        }
        string? path = null;
        await RunAsync("正在合成透明无损序列…", async ct =>
        {
            var sequence = new ImageSequence(_sequence, Number(SequenceRate, 1, 120), Number(TileColumns, 1, 128),
                Number(TileRows, 1, SequenceImporter.MaxEntries), Number(TileCount, 0, SequenceImporter.MaxEntries));
            var folder = Project.DirectoryPath("Sequences");
            path = await Task.Run(() => SequenceImporter.ComposeAsync(sequence, folder, ct), ct);
        });
        if (path == null || _disposed) return;
        ClearSequence();
        await ImportAsync([path]);
        if (HasSource && Source?.FilePath == path && !HasError)
            StatusText = "序列已保存为透明无损 MOV，可在帧工作台继续编辑。";
    }
}
