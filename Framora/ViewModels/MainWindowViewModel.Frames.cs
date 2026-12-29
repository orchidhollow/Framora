using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class FrameCell(int position, int sourceIndex, Bitmap image) : ObservableObject
{
    public Bitmap Image { get; } = image;
    public int Position { get; } = position;
    public bool Repaired { get; init; }
    public string Label => $"{Position + 1:00}";
    public string Description => $"第 {Position + 1} 帧，取自原序列第 {sourceIndex + 1} 帧";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Flagged))] private string _marker = "";
    public bool Flagged => Marker.Length > 0;
    [ObservableProperty] private bool _selected;
    [ObservableProperty] private bool _current;
}

public sealed partial class MainWindowViewModel
{
    private PreviewFrames? _originalPreview;
    private FrameEdits _edits = new();
    private readonly List<FrameEdits> _history = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StudioCells))] private IReadOnlyList<FrameCell> _cells = [];
    [ObservableProperty] private bool _framesPanel;
    [ObservableProperty] private bool _unityPackage;
    [ObservableProperty] private bool _keyPanel;
    [ObservableProperty] private string _keyColor = "自动取色";
    [ObservableProperty] private double _tolerance = 42;
    [ObservableProperty] private double _feather = 32;
    [ObservableProperty] private bool _edgeOnly;
    [ObservableProperty] private bool _despill = true;
    [ObservableProperty] private string _customColor = "#00FF00";
    public string[] KeyColors { get; } = ["自动取色", "绿色", "蓝色", "白色", "黑色", "自定义"];
    public int CurrentPosition => _index;
    public bool HasColorKey => _edits.Key != null || _edits.Layers?.Values.Any(layer => layer.Key != null) == true;
    public bool ShowTransparency => Source?.HasAlpha == true || _edits.HasPixels;
    public bool RequiresPng => UnityPackage || ShowTransparency || (Extras & ~AnimationExtras.Zip) != 0;
    public bool HasFrameEdits => _edits.HasChanges;
    public bool CanUndo => CanPlay && _history.Count > 0;
    public bool CanPickFrames => CanPlay && _rendered?.PreviewStride == 1;
    public bool Sampled => _rendered?.PreviewStride > 1;
    public bool IsCustomColor => KeyColor == "自定义";
    public string ActiveColor => _edits.Key?.Hex ?? _edits.Layers?.Values.FirstOrDefault(l => l.Key != null)?.Key?.Hex ?? "#737985";
    public string KeyLabel => HasColorKey ? "已抠图  " + ActiveColor : "一键抠图";
    public string FrameSummary => Sampled ? $"精修请缩短选段至 {FrameRange.PreviewLimit} 帧内" :
        $"已选 {Cells.Count(c => c.Selected)} / {Cells.Count} 帧";
    public string FramesTab => "序列帧" + (HasFrames ? $"  {_frames.Count}" : "");
    public string ToleranceLabel => $"容差  {Tolerance:0}";
    public string FeatherLabel => $"柔化  {Feather:0}";

    partial void OnToleranceChanged(double value) => OnPropertyChanged(nameof(ToleranceLabel));
    partial void OnFeatherChanged(double value) => OnPropertyChanged(nameof(FeatherLabel));
    partial void OnKeyColorChanged(string value) => OnPropertyChanged(nameof(IsCustomColor));
    partial void OnUnityPackageChanged(bool value)
    {
        if (value) Format = "PNG";
        OnPropertyChanged(nameof(RequiresPng));
        RefreshActions();
    }

    private void ResetSequence()
    {
        ClearAnalysis();
        _display = null;
        _originalPreview = null;
        _edits = new();
        _history.Clear();
        KeyPanel = false;
        FramesPanel = false;
    }

    private void RefreshFrameActions()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanPickFrames));
        OnPropertyChanged(nameof(CanUseBrush));
        OnPropertyChanged(nameof(Sampled));
    }

    private void BuildCells()
    {
        Cells = _frames.Select((image, i) => new FrameCell(i, OriginalIndex(i), image)
        {
            Current = i == _index,
            Repaired = _edits.Patches?.ContainsKey(_edits.SourceIndex(i)) == true
        }).ToArray();
        foreach (var cell in Cells)
            cell.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(FrameCell.Selected)) OnPropertyChanged(nameof(FrameSummary));
            };
        foreach (var name in new[] { nameof(FrameSummary), nameof(FramesTab), nameof(HasFrameEdits), nameof(HasColorKey),
                     nameof(RequiresPng), nameof(ActiveColor), nameof(KeyLabel), nameof(ShowTransparency) })
            OnPropertyChanged(name);
        RefreshFrameActions();
    }

    private int OriginalIndex(int position) => _edits.SourceIndex(position) * (_rendered?.PreviewStride ?? 1);

    private int NearestIndex(long sourceIndex)
    {
        if (_edits.Order == null)
            return (int)Math.Clamp(sourceIndex / (_rendered?.PreviewStride ?? 1), 0, Math.Max(0, _frames.Count - 1));
        int best = 0;
        for (int i = 1; i < _edits.Order.Length; i++)
            if (Math.Abs(_edits.Order[i] - sourceIndex) < Math.Abs(_edits.Order[best] - sourceIndex)) best = i;
        return best;
    }

    [RelayCommand] public void FrameTab(string which) => FramesPanel = which == "frames";
    [RelayCommand] public void InspectFrame(FrameCell item)
    {
        if (!CanPlay || !Cells.Contains(item)) return;
        Pause();
        StopLoop();
        SetIndex(item.Position);
    }

    [RelayCommand]
    public void MarkFrames(string mode)
    {
        if (!CanPickFrames) return;
        foreach (var cell in Cells)
            cell.Selected = mode switch
            {
                "all" => true, "alternate" => cell.Position % 2 == 0,
                "invert" => !cell.Selected, _ => false
            };
    }

    [RelayCommand]
    public async Task EditFramesAsync(string mode)
    {
        if (!CanPickFrames) return;
        bool selected = Cells.Any(c => c.Selected);
        if (!selected && mode is "remove" or "keep")
        { ReportError("先勾选要保留或移除的帧。"); return; }
        var order = Cells.Where(c => mode switch
        {
            "keep" => c.Selected, "remove" => !c.Selected, _ => true
        }).Select(c => _edits.SourceIndex(c.Position)).ToArray();
        if (order.Length == 0) { ReportError("至少要保留一帧。"); return; }
        if (mode == "reverse") Array.Reverse(order);
        await ChangeEditsAsync(_edits with { Order = order }, "正在整理序列…");
    }

    [RelayCommand]
    public async Task UndoFramesAsync()
    {
        if (CanUndo) await ChangeEditsAsync(_history[^1], "正在还原帧…", undo: true);
    }

    [RelayCommand]
    public async Task ResetFramesAsync()
    {
        if (_edits.HasChanges) await ChangeEditsAsync(new FrameEdits(), "正在还原原始序列…");
    }

    [RelayCommand] public void ToggleKeyPanel() => KeyPanel = !KeyPanel;
    [RelayCommand]
    public async Task ClearKeyAsync()
    {
        if (HasColorKey) await SetKeyAsync(null);
    }

    [RelayCommand]
    public async Task ApplyKeyAsync()
    {
        if (!CanPlay || _originalPreview == null) return;
        BackgroundKey color;
        try
        {
            color = KeyColor switch
            {
                "绿色" or "蓝色" => FrameProcessor.ScreenKey(KeyColor == "绿色", _originalPreview.Images),
                "白色" => new(255, 255, 255), "黑色" => new(0, 0, 0),
                "自定义" => ParseColor(CustomColor),
                _ => FrameProcessor.Detect(_originalPreview.Images)
            };
        }
        catch (Exception e) { ReportError(e.Message); KeyPanel = true; return; }
        color = color with { Tolerance = Rounded(Tolerance), Feather = Rounded(Feather), EdgeOnly = EdgeOnly, Despill = Despill,
            Mode = (MatteMode)Math.Max(0, Array.IndexOf(MatteModes, Matte)), Mix = Rounded(Mix), Cleanup = Rounded(Cleanup),
            Protect = HasProtected ? ProtectedColors.ToArray() : null, ProtectRadius = Rounded(ProtectRadius) };
        await SetKeyAsync(color);
    }

    private static BackgroundKey ParseColor(string value)
    {
        var code = value.Trim().TrimStart('#');
        if (code.Length != 6 || !int.TryParse(code, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out var rgb))
            throw new ArgumentException("请输入六位十六进制底色，例如 #00FF00。");
        return new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private async Task ChangeEditsAsync(FrameEdits edits, string status, bool undo = false)
    {
        if (!CanPlay || _originalPreview is not { } original) return;
        var sourceIndex = OriginalIndex(_index);
        var marked = StudioOpen ? Cells.Where(c => c.Selected).Select(c => _edits.SourceIndex(c.Position)).ToHashSet() : [];
        await RunAsync(status, async ct =>
        {
            var modified = await Task.Run(() => FrameProcessor.Preview(original, edits, ct, _display, _edits), ct);
            var decoded = await DecodePreviewAsync(modified, ct);
            if (undo) _history.RemoveAt(_history.Count - 1);
            else
            {
                _history.Add(_edits);
                if (_history.Count > 12) _history.RemoveAt(0);
            }
            _edits = edits;
            if (RequiresPng) Format = "PNG";
            ShowPreview(modified, decoded);
            if (undo || !edits.HasChanges) SyncEffects();
            if (marked.Count != 0)
                foreach (var cell in Cells) cell.Selected = marked.Contains(edits.SourceIndex(cell.Position));
            Pause();
            SetIndex(NearestIndex(sourceIndex));
            if (edits.Order != null) FramesPanel = true;
            var count = Sampled ? $"约 {_rendered!.EstimatedFrames}" : _frames.Count.ToString();
            StatusText = $"已更新 {count} 帧  ·  " +
                (HasColorKey ? $"底色 {ActiveColor} 已移除，棋盘格代表透明区域。" : "可继续调整或确认导出。");
        });
    }
}
