using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    private string[] _sequence = [];
    [ObservableProperty] private bool _sequenceDialog;
    [ObservableProperty] private decimal? _sequenceRate = 12;
    [ObservableProperty] private decimal? _tileColumns = 1;
    [ObservableProperty] private decimal? _tileRows = 1;
    [ObservableProperty] private decimal? _tileCount = 0;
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

    public void PrepareSequence(IEnumerable<string> files)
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
        SequenceDialog = true;
    }

    [RelayCommand]
    public void DismissSequence()
    {
        if (IsBusy) return;
        _sequence = [];
        SequenceDialog = false;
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
                Number(TileRows, 1, 128), Number(TileCount, 0, 10000));
            var folder = Project.DirectoryPath("Sequences");
            path = await Task.Run(() => SequenceImporter.ComposeAsync(sequence, folder, ct), ct);
        });
        if (path == null || _disposed) return;
        _sequence = [];
        SequenceDialog = false;
        await ImportAsync([path]);
        if (HasSource && Source?.FilePath == path && !HasError)
            StatusText = "序列已保存为透明无损 MOV，可在帧工作台继续编辑。";
    }
}
