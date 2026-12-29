using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly Stopwatch _batchClock = new();
    private BatchPreview[] _batchIntent = [];
    private string? _batchDestination;
    private bool _batchChanging;
    [ObservableProperty] private bool _batchOpen;
    [ObservableProperty] private bool _batchReview;
    [ObservableProperty] private BatchForm _batch = new();
    [ObservableProperty] private IReadOnlyList<BatchItem> _batchRows = [];
    [ObservableProperty] private string _batchSummary = "";
    [ObservableProperty] private BatchAdjustment? _batchFocus;

    public bool HasBatchFocus => BatchFocus != null;
    public bool BatchEditable => BatchOpen && CanEdit && !BatchReview && !HasBatchFocus;
    public bool CanBatch => !StudioOpen && CanEdit && HasProject && Library.Any(i => i.CanBatch);
    public string BatchLabel => Library.Count(x => x.CanBatch && x.Checked) is > 0 and var count
        ? $"批量处理  ·  {count}" : "批量处理";
    public string SelectedBatch => $"已选 {BatchRows.Count(i => i.Item.Checked)} / {BatchRows.Count} 个视频";
    public bool CanBatchPreview => BatchEditable && BatchRows.Any(i => i.Item.Checked);
    public bool CanBatchAsk => CanBatchPreview && Connected && !string.IsNullOrWhiteSpace(Batch.Prompt);
    public bool CanBatchExport => CanBatchPreview && BatchRows.Where(i => i.Item.Checked).All(i => i.Ready)
        && !string.IsNullOrWhiteSpace(OutputDirectory);
    public string BatchButton => $"检查导出  ·  {BatchRows.Count(i => i.Item.Checked && i.Ready)} 个视频";
    public string BatchAssistant => $"用 {ProviderName} 生成预览";
    public string BatchConfirmText => $"将导出 {_batchIntent.Length} 个视频，每个视频单独存放。";
    public BatchItem[] BatchChecklist => BatchReview ? BatchRows.Where(i => i.Item.Checked).ToArray() : [];

    partial void OnBatchOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(ProviderLabel));
        RefreshActions();
    }
    partial void OnBatchReviewChanged(bool value)
    {
        if (!value) { _batchIntent = []; _batchDestination = null; }
        OnPropertyChanged(nameof(BatchConfirmText));
        OnPropertyChanged(nameof(BatchChecklist));
        RefreshBatch();
    }
    partial void OnBatchFocusChanged(BatchAdjustment? oldValue, BatchAdjustment? newValue)
    {
        oldValue?.Dispose();
        OnPropertyChanged(nameof(HasBatchFocus));
        RefreshBatch();
    }

    private void RefreshBatch()
    {
        if (_batchChanging) return;
        OnPropertyChanged(nameof(CanBatch));
        OnPropertyChanged(nameof(BatchLabel));
        if (!BatchOpen) return;
        foreach (var name in new[] { nameof(SelectedBatch), nameof(BatchEditable), nameof(CanBatchPreview), nameof(CanBatchAsk),
                     nameof(CanBatchExport), nameof(BatchButton), nameof(BatchAssistant) }) OnPropertyChanged(name);
    }

    private void WatchItem(LibraryItem item) => item.PropertyChanged += (_, args) =>
    {
        if (args.PropertyName == nameof(LibraryItem.Checked) && !_batchChanging)
        {
            if (BatchReview) BatchReview = false;
            RefreshBatch();
        }
    };

    [RelayCommand]
    public void OpenBatch()
    {
        if (!CanBatch || BatchOpen) return;
        Pause();
        BatchRows = Library.Where(i => i.CanBatch).Select(i => new BatchItem(i)).ToArray();
        if (!BatchRows.Any(i => i.Item.Checked)) SelectBatch("all");
        Batch = new BatchForm();
        Batch.PropertyChanged += (_, _) =>
        {
            if (!BatchOpen) return;
            ResetBatchPreview();
            RefreshBatch();
        };
        BatchSummary = "";
        HasError = false;
        ResultFolder = null;
        StatusText = "选择本地预览，或输入一句话交给助手。批量处理使用项目中的原片，保留单片编辑。";
        BatchOpen = true;
    }

    private void ResetBatchPreview()
    {
        _batchClock.Reset();
        BatchReview = false;
        BatchFocus = null;
        BatchSummary = "";
        foreach (var row in BatchRows)
            if (row.CanAdjust || row.Note.Length != 0) row.Reset();
    }

    [RelayCommand]
    public void CloseBatch()
    {
        if (IsBusy) return;
        DisposeBatch();
        StatusText = "单片编辑已保留。";
    }

    private void DisposeBatch()
    {
        BatchOpen = false;
        ResetBatchPreview();
        BatchRows = [];
        Batch = new BatchForm();
    }

    [RelayCommand]
    public void SelectBatch(string action)
    {
        if (IsBusy || BatchReview || HasBatchFocus) return;
        _batchChanging = true;
        foreach (var row in BatchRows) row.Item.Checked = action == "all";
        _batchChanging = false;
        RefreshBatch();
    }

    [RelayCommand]
    public async Task PreviewBatchAsync(string? mode = null)
    {
        bool ai = mode == "ai";
        if (!CanBatchPreview || (ai && !CanBatchAsk)) return;
        var selected = BatchRows.Where(row => row.Item.Checked).ToArray();
        ResetBatchPreview();
        await RunAsync("正在读取所选视频…", async ct =>
        {
            if (ai && selected.Length > BatchProtocol.AiLimit)
                throw new ArgumentException($"AI 每次可规划 {BatchProtocol.AiLimit} 个视频，请减少勾选或直接使用本地预览。");
            var form = Batch.Read();
            var clips = new List<VideoInfo>();
            var inputs = new List<BatchSource>();
            foreach (var row in selected)
            {
                ct.ThrowIfCancellationRequested();
                Project.Relative(row.Item.Path);
                var clip = await _extractor.GetVideoInfoAsync(row.Item.Path, ct);
                clips.Add(clip);
                byte[]? board = ai && Batch.Boards ? await _extractor.GetStoryboardAsync(clip, ct) : null;
                var fileName = Path.GetFileName(clip.FilePath);
                var label = row.Name == fileName ? fileName : $"{row.Name} ({fileName})";
                inputs.Add(new(clips.Count, label, clip.DurationMs, clip.OriginalFps,
                    clip.Width, clip.Height, board));
            }

            BatchProposal plan;
            if (ai)
            {
                StatusText = $"{ProviderName} 正在规划 {selected.Length} 个视频的处理参数…";
                var request = new BatchRequest(Batch.Prompt.Trim(), inputs, form);
                plan = ApiMode ? await _api.PlanBatchAsync(request, ct) : await _codex.PlanBatchAsync(request, ct);
            }
            else plan = new("已按右侧参数在本机处理，没有向模型发送内容。", inputs.Select(form.For).ToArray());
            ct.ThrowIfCancellationRequested();
            if (!selected.SequenceEqual(BatchRows.Where(x => x.Item.Checked)) || plan.Steps.Count != inputs.Count)
                throw new InvalidOperationException("所选素材已变化，请重新预览。");
            for (int i = 0; i < selected.Length; i++) plan.Steps[i].Validate(inputs[i]);
            var processor = new BatchProcessor(_extractor);
            int failures = 0, skipped = 0;
            for (int i = 0; i < selected.Length; i++)
            {
                var row = selected[i];
                var step = plan.Steps[i];
                ct.ThrowIfCancellationRequested();
                if (!step.Use)
                {
                    row.Note = "未匹配本次指令";
                    row.Item.Checked = false;
                    skipped++;
                    continue;
                }
                StatusText = $"生成预览  {i + 1} / {selected.Length}   ·   {row.Name}";
                try
                {
                    var preview = await processor.PreviewAsync(clips[i], step, Math.Clamp(240 / selected.Length, 2, 48), ct);
                    ct.ThrowIfCancellationRequested();
                    row.Load(preview);
                }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or IOException or InvalidOperationException)
                {
                    row.Failed(clips[i], step, e.Message);
                    failures++;
                }
            }
            ct.ThrowIfCancellationRequested();
            BatchSummary = plan.Explanation;
            _batchClock.Restart();
            StatusText = $"已预览 {selected.Length - failures - skipped} 个视频，跳过 {skipped} 个。点击缩略图可单独调整。";
            if (failures > 0) ReportError($"有 {failures} 个视频无法预览。可单独调整参数，或取消勾选有问题的视频。");
        });
        if (!_batchClock.IsRunning) ResetBatchPreview();
        RefreshBatch();
    }

    public void TickBatch()
    {
        if (!_batchClock.IsRunning || IsBusy) return;
        var seconds = _batchClock.Elapsed.TotalSeconds;
        if (BatchFocus != null) BatchFocus.Shown.Tick(seconds);
        else foreach (var row in BatchRows) if (row.Ready) row.Tick(seconds);
    }

    public void FocusBatchItem(BatchItem item)
    {
        if (!BatchEditable || !item.CanAdjust || !BatchRows.Contains(item)) return;
        BatchFocus = new BatchAdjustment(item);
        HasError = false;
        StatusText = "仅在本机预览此视频，不会再次向助手发送请求。";
    }

    [RelayCommand]
    public async Task PreviewAdjustmentAsync()
    {
        if (!CanEdit || BatchFocus is not { } edit) return;
        await RunAsync("正在重新预览这条视频…", async ct =>
        {
            Project.Relative(edit.Source.FilePath);
            var step = edit.Read();
            int budget = Math.Clamp(240 / Math.Max(1, BatchRows.Count(row => row.CanAdjust)), 2, 48);
            var result = await new BatchProcessor(_extractor).PreviewAsync(edit.Source, step, budget, ct);
            ct.ThrowIfCancellationRequested();
            if (BatchFocus != edit) return;
            edit.Show(result);
            StatusText = "请检查循环效果，点「应用到批次」保留这次调整。";
        });
    }

    [RelayCommand]
    public void ApplyAdjustment()
    {
        if (!CanEdit || BatchFocus is not { } edit || !edit.CanApply) return;
        try
        {
            Project.Relative(edit.Source.FilePath);
            edit.Apply();
            BatchFocus = null;
            HasError = false;
            BatchSummary = "已单独调整视频，以各项预览中的参数为准。";
            StatusText = $"已更新「{edit.Original.Name}」，其余预览保持不变。";
        }
        catch (Exception e) { ReportError(e.Message); }
    }

    [RelayCommand]
    public void ReviewBatch()
    {
        if (!CanBatchExport) return;
        _batchIntent = BatchRows.Where(i => i.Item.Checked).Select(i => i.Snapshot!).ToArray();
        _batchDestination = OutputDirectory;
        BatchReview = true;
    }

    [RelayCommand] public void DeclineBatch() => BatchReview = false;
    [RelayCommand] public void CloseBatchFocus()
    {
        if (IsBusy) return;
        BatchFocus = null;
        HasError = false;
        StatusText = "保留原有批量预览。";
    }

    [RelayCommand]
    public async Task ConfirmBatchAsync()
    {
        if (!BatchReview || _batchIntent.Length == 0) return;
        var previews = _batchIntent;
        var directory = _batchDestination;
        BatchReview = false;
        if (!CanBatchExport || directory == null || directory != OutputDirectory ||
            !previews.SequenceEqual(BatchRows.Where(i => i.Item.Checked).Select(i => i.Snapshot)))
        { ReportError("预览或目录已修改，请重新确认。"); return; }
        await RunAsync("正在准备批量导出…", async ct =>
        {
            foreach (var preview in previews) Project.Relative(preview.Source.FilePath);
            EnsureProjectOutput(directory);
            var progress = new Progress<ExportProgress>(p =>
            {
                if (_operation?.Token != ct || ct.IsCancellationRequested) return;
                Indeterminate = false;
                Progress = 100d * p.Written / Math.Max(1, p.Expected);
                StatusText = $"{p.Stage}  ·  {p.Written + 1} / {p.Expected}";
            });
            ResultFolder = await new BatchProcessor(_extractor).ExportAsync(previews, directory, progress, ct);
            Progress = 100;
            StatusText = $"已完成 {previews.Length} 个视频的批量导出。原片和单片编辑保持不变。";
        });
    }

    private void EnsureProjectOutput(string directory)
    {
        if (_project != null && MediaCatalog.PathComparer.Equals(directory, Path.Combine(ProjectFolder, "Exports")))
            _project.DirectoryPath("Exports");
    }
}
