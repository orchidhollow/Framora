using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    private PreviewFrames? _display;
    private FrameAnalysis? _analysis;
    private LoopCandidate? _loop;
    [ObservableProperty] private bool _studioOpen;
    [ObservableProperty] private bool _preferShort = true;
    [ObservableProperty] private double _duplicateThreshold = 1.3;
    [ObservableProperty] private string _studioTab = "检查";
    [ObservableProperty] private string _scope = "整段";
    [ObservableProperty] private string _backdrop = "棋盘格";
    [ObservableProperty] private bool _compareOriginal;
    [ObservableProperty] private Bitmap? _rawView;
    public IReadOnlyList<FrameCell> StudioCells => StudioOpen ? Cells : [];
    public bool CanUseMain => CanUseEditor && !StudioOpen && !BatchOpen;
    public bool CheckTab => StudioTab == "检查";
    public bool MatteTab => StudioTab == "抠图";
    public bool TouchTab => StudioTab == "精修";
    public bool CanvasTab => StudioTab == "画布";
    public bool ShowScope => MatteTab || TouchTab;
    public string[] Scopes { get; } = ["整段", "当前帧", "勾选帧"];
    public string[] Backdrops { get; } = ["棋盘格", "黑色", "白色", "蓝灰", "绿色"];
    public string BackgroundFill => Backdrop switch
    {
        "黑色" => "#000000", "白色" => "#FFFFFF", "蓝灰" => "#526787", "绿色" => "#25E353", _ => "#101217"
    };
    public bool CheckerBackdrop => Backdrop == "棋盘格";
    public bool Analyzed => _analysis != null;
    public bool HasLoop => _loop != null;
    public string CompareLabel => CompareOriginal ? "返回效果" : "查看原帧";
    public string CycleText => _loop?.Label ?? AnimationLength;
    public string ThresholdText => $"重复阈值  {DuplicateThreshold:0.0}";
    public string DuplicatesText => $"选中重复帧  ·  {_analysis?.Duplicates.Length ?? 0}";
    public string JumpsText => $"选中跳变帧  ·  {_analysis?.Jumps.Length ?? 0}";
    public IReadOnlyList<LoopCandidate> Loops => _analysis?.Loops ?? [];
    public string LoopHint => Analyzed && Loops.Count == 0 ? "没有找到可靠的首尾匹配。可以手动勾选保留。" :
        "点击候选区间循环预览，确认后裁剪。下一轮重复的首帧会被排除。";
    public string StudioPlayText => IsPlaying ? "暂停" : "播放";
    public bool ShowRaw => CompareOriginal || IsPicking;
    public Bitmap? StudioFrame => ShowRaw ? RawView : CurrentFrame;
    public string StudioFrameTitle => $"{FileTitle}    ·    {(_edits.Canvas?.Width ?? Source?.Width)} × {(_edits.Canvas?.Height ?? Source?.Height)}";

    partial void OnStudioOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUseMain));
        OnPropertyChanged(nameof(StudioCells));
    }
    partial void OnBackdropChanged(string value)
    {
        OnPropertyChanged(nameof(BackgroundFill));
        OnPropertyChanged(nameof(CheckerBackdrop));
    }
    partial void OnStudioTabChanged(string value)
    {
        ChangeTool("浏览");
        foreach (string name in new[] { nameof(CheckTab), nameof(MatteTab), nameof(TouchTab), nameof(CanvasTab), nameof(ShowScope) })
            OnPropertyChanged(name);
    }
    partial void OnCompareOriginalChanged(bool value)
    {
        if (value) Pause();
        RefreshRaw();
        OnPropertyChanged(nameof(CompareLabel));
        OnPropertyChanged(nameof(ToolHint));
    }
    partial void OnDuplicateThresholdChanged(double value)
    {
        OnPropertyChanged(nameof(ThresholdText));
        ClearAnalysis();
    }
    partial void OnPreferShortChanged(bool value) => ClearAnalysis();

    private int RawIndex => _edits.SourceIndex(_index);
    private byte[] RawBytes => _edits.Patches?.GetValueOrDefault(RawIndex) ?? _originalPreview!.Images[RawIndex];

    private void RefreshRaw()
    {
        var previous = RawView;
        if (StudioOpen && ShowRaw && _originalPreview != null && _frames.Count != 0)
        {
            using var stream = new MemoryStream(RawBytes, writable: false);
            RawView = new Bitmap(stream);
        }
        else RawView = null;
        OnPropertyChanged(nameof(ShowRaw));
        OnPropertyChanged(nameof(StudioFrame));
        previous?.Dispose();
    }

    [RelayCommand]
    public async Task OpenStudioAsync(string? tab = null)
    {
        if (!CanPlay || StudioOpen || Source == null) return;
        Pause();
        StudioOpen = true;
        Scope = "整段";
        StudioTab = tab ?? "检查";
        if (_edits.Key != null || StudioTab != "抠图") SyncEffects();
        OnPropertyChanged(nameof(StudioFrameTitle));
        RefreshRaw();
        if (Sampled)
        {
            StudioTab = "抠图";
            StatusText = "抽样预览仅支持整段处理。精修前请缩短至 240 帧以内。";
        }
        else if (CheckTab) await AnalyzeFramesAsync();
    }

    [RelayCommand]
    public void CloseStudio()
    {
        if (IsBusy) return;
        Pause();
        ClearAnalysis();
        StudioOpen = false;
        CompareOriginal = false;
        ChangeTool("浏览");
        Scope = "整段";
        FramesPanel = true;
        RefreshRaw();
        StatusText = "工作台调整已应用到当前视频。可继续编辑或预览导出。";
    }

    [RelayCommand] public void SwitchTab(string tab) => StudioTab = tab;
    [RelayCommand] public void CompareFrame()
    {
        ChangeTool("浏览");
        CompareOriginal = !CompareOriginal;
    }
    [RelayCommand] public void StudioPlay()
    {
        CompareOriginal = false;
        ChangeTool("浏览");
        TogglePlay();
    }

    private void NotifyAnalysis()
    {
        foreach (string name in new[] { nameof(DuplicatesText), nameof(JumpsText), nameof(Loops),
                     nameof(Analyzed), nameof(LoopHint), nameof(HasLoop), nameof(CycleText), nameof(ToolHint) })
            OnPropertyChanged(name);
    }

    private void ClearAnalysis()
    {
        if (_analysis == null && _loop == null) return;
        _analysis = null;
        _loop = null;
        foreach (var cell in Cells) cell.Marker = "";
        NotifyAnalysis();
    }

    [RelayCommand]
    public async Task AnalyzeFramesAsync()
    {
        if (!CanPickFrames || _display == null) return;
        var images = _display.Images;
        await RunAsync("正在比较动作和相邻帧…", async ct =>
        {
            var result = await Task.Run(() => FrameAnalyzer.Analyze(images, ct, DuplicateThreshold, PreferShort), ct);
            ct.ThrowIfCancellationRequested();
            _analysis = result;
            _loop = null;
            foreach (var cell in Cells)
                cell.Marker = result.Duplicates.Contains(cell.Position) ? "重复" :
                    result.Jumps.Contains(cell.Position) ? "跳变" : "";
            NotifyAnalysis();
            StatusText = $"发现 {result.Duplicates.Length} 个相邻重复帧、{result.Jumps.Length} 个疑似跳变、{Loops.Count} 组循环候选。";
        });
    }

    [RelayCommand]
    public void SelectIssues(string kind)
    {
        if (!CanPickFrames || _analysis == null) return;
        Pause();
        StopLoop();
        var positions = kind == "repeat" ? _analysis.Duplicates : _analysis.Jumps;
        foreach (var cell in Cells) cell.Selected = positions.Contains(cell.Position);
        if (positions.Length > 0) SetIndex(positions[0]);
        StatusText = $"选中 {positions.Length} 帧。请先复查，有些动作会刻意停顿。";
    }

    public void TryLoop(LoopCandidate loop)
    {
        if (!CanPickFrames || !Loops.Contains(loop)) return;
        Pause();
        CompareOriginal = false;
        _loop = loop;
        NotifyAnalysis();
        SetIndex(loop.Start);
        Play();
        StatusText = $"正在预览第 {loop.Start + 1} 到 {loop.End} 帧。原序列保持完整。";
    }

    [RelayCommand]
    public void StopLoop()
    {
        if (_loop == null) return;
        Pause();
        _loop = null;
        NotifyAnalysis();
    }

    [RelayCommand]
    public async Task TrimLoopAsync()
    {
        if (!CanPickFrames || _loop is not { } loop) return;
        var order = Enumerable.Range(loop.Start, loop.Length).Select(_edits.SourceIndex).ToArray();
        await ChangeEditsAsync(_edits with { Order = order }, "正在保留循环区间…");
    }

    [RelayCommand]
    public async Task MoveFrameAsync(string direction)
    {
        if (!CanPickFrames) return;
        var to = _index + (direction == "left" ? -1 : 1);
        if (to < 0 || to >= _frames.Count) { ReportError("当前帧已在边界。"); return; }
        var order = Enumerable.Range(0, _frames.Count).Select(_edits.SourceIndex).ToArray();
        (order[_index], order[to]) = (order[to], order[_index]);
        await ChangeEditsAsync(_edits with { Order = order }, "正在调整帧顺序…");
    }
}
