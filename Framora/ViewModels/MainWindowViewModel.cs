using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Models;
using Framora.Services;
using Framora.Services.Api;
using Framora.Utilities;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly IFrameExtractor _extractor;
    private readonly ICodexService _codex;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _operation;
    private byte[]? _boardBytes;
    private bool _disposed;
    private bool _suggestionFailed;
    private sealed record ExportIntent(VideoInfo Video, FrameRange Range, OutputOptions Options, string Directory);
    private ExportIntent? _pendingExport;

    public MainWindowViewModel(IFrameExtractor extractor, ICodexService codex, ApiKeyService api, MediaCatalog catalog)
    {
        _extractor = extractor;
        _codex = codex;
        _api = api;
        _catalog = catalog;
        _outputDirectory = "";
        ReloadRecent();
    }

    public static string SamplePath => Path.Combine(AppContext.BaseDirectory, "Samples", "Dusk-Run.mp4");
    public string[] Formats { get; } = ["PNG", "JPG"];
    public VideoInfo? Source { get; private set; }
    public bool HasSource => Source != null;
    public bool IsSample => Source != null && IsDemoFile(Source.FilePath);
    public string FileTitle => Source == null ? "导入视频开始制作" : DisplayName(Source.FilePath, IsSample);
    public string FileDetails => Source?.ToString() ?? "支持 MP4、MOV、MKV、WebM 等本地视频";
    public decimal DurationSeconds => (Source?.DurationMs ?? 0) / 1000m;
    public string EndLabel => VideoInfo.Timecode(Source?.DurationMs ?? 0);
    public string MiddleLabel => VideoInfo.Timecode((Source?.DurationMs ?? 0) / 2);

    [ObservableProperty] private decimal? _startSeconds = 0;
    [ObservableProperty] private decimal? _endSeconds = 0;
    [ObservableProperty] private decimal? _fps = 12;
    [ObservableProperty] private decimal? _columns = 6;
    [ObservableProperty] private string _format = "PNG";
    [ObservableProperty] private bool _includeSheet;
    [ObservableProperty] private string _outputDirectory;
    [ObservableProperty] private string _prompt = "";
    [ObservableProperty] private string _assistantText = "按动作选段时，勾选「参考画面」再描述动作。";
    [ObservableProperty] private bool _shareStoryboard;
    [ObservableProperty] private bool _connected;
    [ObservableProperty] private string _connectionText = "连接中…";
    [ObservableProperty] private string _connectionHint = "正在查找本机 Codex";
    [ObservableProperty] private string _statusText = "选择视频，或将文件拖入窗口。";
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isConfirming;
    [ObservableProperty] private string _confirmationText = "";
    [ObservableProperty] private bool _indeterminate;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string? _resultFolder;
    [ObservableProperty] private Bitmap? _storyboard;

    public bool CanEdit => !IsBusy && CanUseEditor;
    public bool CanAdjust => CanEdit && !BatchOpen && HasSource && !IsCreateMode;
    public bool CanAsk => IsSelectionMode && CanAdjust && Connected && !string.IsNullOrWhiteSpace(Prompt);
    public bool CanPreview => CanAdjust && CurrentRange != null;
    public bool CanExport => CanPreview && IsFresh && !_suggestionFailed && CurrentOutput != null && !string.IsNullOrWhiteSpace(OutputDirectory);
    public bool HasResult => !string.IsNullOrEmpty(ResultFolder);
    public string OutputDisplayPath
    {
        get
        {
            if (HasProject && OutputDirectory == Path.Combine(ProjectFolder, "Exports"))
                return "项目文件夹 / Exports";
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var path = OutputDirectory.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                ? "~" + OutputDirectory[home.Length..] : OutputDirectory;
            return path.Length > 33 ? "…" + path[^32..] : path;
        }
    }
    public string PrivacyText => ShareStoryboard ? "将附带 12 张低分辨率采样画面" : "仅发送文字与选段参数";
    public string SelectionLabel => CurrentRange is { } r ? $"{r.DurationMs / 1000d:0.###} 秒" : "请调整范围";
    public string ExportLabel => !_suggestionFailed && IsFresh && CurrentRange is { } r
        ? $"导出  ·  {(r.PreviewStride == 1 ? _frames.Count.ToString() : $"约 {r.EstimatedFrames}")} 帧"
        : "导出帧序列";
    public string PreviewButtonText => IsFresh && !_suggestionFailed ? "重新预览" : "更新预览";

    private FrameRange? CurrentRange
    {
        get
        {
            if (Source == null || StartSeconds is not { } start || EndSeconds is not { } end ||
                Fps is not { } fps || start < 0 || end > DurationSeconds || end <= start ||
                fps < 1 || fps > 120 || fps != decimal.Truncate(fps)) return null;
            var range = new FrameRange((long)Math.Round(start * 1000), (long)Math.Round(end * 1000), (int)fps);
            return range.DurationMs > 0 ? range : null;
        }
    }

    private OutputOptions? CurrentOutput =>
        AnimationFps is { } rate && Format is "PNG" or "JPG" && (!IncludeSheet || (Columns is >= 1 and <= 32 && Columns == decimal.Truncate(Columns.Value)))
            ? new(Format.ToLowerInvariant(), IncludeSheet, IncludeSheet ? (int)Columns!.Value : 6, UnityPackage, _edits, rate, Extras) : null;

    private void RefreshActions()
    {
        OnPropertyChanged(nameof(CanUseEditor));
        OnPropertyChanged(nameof(CanUseMain));
        OnPropertyChanged(nameof(CycleText));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanAdjust));
        OnPropertyChanged(nameof(CanAsk));
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanSaveProgress));
        OnPropertyChanged(nameof(SelectionLabel));
        OnPropertyChanged(nameof(AnimationLength));
        OnPropertyChanged(nameof(CanRestoreRange));
        OnPropertyChanged(nameof(IsFresh));
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(ExportLabel));
        OnPropertyChanged(nameof(PreviewButtonText));
        OnPropertyChanged(nameof(PreviewLabel));
        RefreshFrameActions();
        RefreshArtActions();
        RefreshBatch();
    }

    private void RangeChanged()
    {
        Pause();
        ResultFolder = null;
        if (!IsBusy && HasSource)
        {
            HasError = CurrentRange == null;
            StatusText = CurrentRange == null ? "请设定有效的起止时间与整数帧率。" :
                IsFresh ? "预览已就绪。" : "选段已更改，请更新预览后再导出。";
        }
        RefreshActions();
    }

    partial void OnStartSecondsChanged(decimal? value) => RangeChanged();
    partial void OnEndSecondsChanged(decimal? value) => RangeChanged();
    partial void OnFpsChanged(decimal? value) => RangeChanged();
    partial void OnIsBusyChanged(bool value) => RefreshActions();
    partial void OnIsConfirmingChanged(bool value)
    {
        if (!value)
        {
            _pendingExport = null;
            ClearSheetPreview();
        }
        RefreshActions();
    }
    partial void OnColumnsChanged(decimal? value) => RefreshActions();
    partial void OnIncludeSheetChanged(bool value) => RefreshActions();
    partial void OnFormatChanged(string value) => RefreshActions();
    partial void OnPromptChanged(string value)
    {
        OnPropertyChanged(nameof(CanAsk));
        OnPropertyChanged(nameof(CanCreate));
    }
    partial void OnConnectedChanged(bool value)
    {
        RefreshBatch();
        OnPropertyChanged(nameof(CanAsk));
        RefreshArtActions();
    }
    partial void OnResultFolderChanged(string? value) => OnPropertyChanged(nameof(HasResult));
    partial void OnShareStoryboardChanged(bool value)
    {
        OnPropertyChanged(nameof(PrivacyText));
        if (Connected) AssistantText = value ? "将按画面估算范围，可在时间轴上继续微调。" : "只发送文字与视频参数，可按时间选取片段。";
    }
    partial void OnOutputDirectoryChanged(string value)
    {
        OnPropertyChanged(nameof(OutputDisplayPath));
        RefreshActions();
    }

    private async Task DetectCodexAsync()
    {
        var generation = ++_connectionGeneration;
        Connected = false;
        ConnectionText = "连接中…";
        ConnectionHint = "检测本机 Codex 登录状态";
        try
        {
            var ok = await _codex.CheckAsync(_lifetime.Token);
            if (_disposed || generation != _connectionGeneration || ApiMode) return;
            Connected = ok;
            ConnectionText = Connected ? "已连接" : "未登录";
            ConnectionHint = Connected ? "已检测到本机 Codex 登录，生成预览时请求模型。点击重新检测。" : "请在 Codex 登录后，点击重新连接。";
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception e)
        {
            if (generation != _connectionGeneration || ApiMode) return;
            ConnectionText = "重新连接";
            ConnectionHint = e.Message;
        }
        if (!Connected && !_disposed) AssistantText = $"{ConnectionHint} 仍可手动选段。";
        else if (Connected && AssistantText.EndsWith("仍可手动选段。", StringComparison.Ordinal))
            AssistantText = "连接成功。试试“最后 2 秒，每秒 12 帧”。";
    }

    public async Task OpenAsync(string path)
    {
        if (!CanEdit) return;
        if (_project == null || !Library.Any(i => MediaCatalog.PathComparer.Equals(i.Path, path)))
        {
            ReportError("请先将视频导入当前项目。");
            return;
        }
        await RunAsync("正在读取视频…", async ct =>
        {
            _project.Relative(path);
            RememberClip();
            var video = await _extractor.GetVideoInfoAsync(path, ct);
            var previous = _clips.GetValueOrDefault(video.FilePath);
            if (previous?.Source != video) previous = null;
            string? notice = null;
            if (previous == null)
            {
                try
                {
                    previous = await Task.Run(() => _clipStore.LoadAsync(video, ct), ct);
                    if (previous != null) notice = "已恢复上次保存的选段和帧编辑。";
                }
                catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException
                    or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
                {
                    notice = "视频有变化或进度无法读取，已按原片打开，旧进度保留。";
                }
            }
            var generated = IsGenerated(video);
            var sequence = generated || video.IsAnimatedImage || MediaCatalog.PathComparer.Equals(Path.GetDirectoryName(video.FilePath),
                Path.Combine(ProjectFolder, "Sequences"));
            int fps = sequence && video.OriginalFps is >= 1 and <= 120
                ? (int)Math.Round(video.OriginalFps) : 12;
            var range = previous?.Range ?? new FrameRange(0, sequence ? video.DurationMs : Math.Min(video.DurationMs, 4000), fps);
            StatusText = "正在生成时间轴和循环预览…";
            var bytes = await _extractor.GetStoryboardAsync(video, ct);
            var frames = await _extractor.PreviewAsync(video, range, ct);
            ct.ThrowIfCancellationRequested();
            if (generated && previous == null)
                previous = new ClipState(video, range, new FrameEdits(Key: IsWorkshopVideo(video) ? null : FrameProcessor.Detect(frames.Images)),
                    0, true, true, true, (int)Math.Ceiling(Math.Sqrt(frames.Images.Count)), "PNG", fps);
            if (previous == null && IsDemoFile(path) && Examples[Path.GetFileName(path)].Preset is { } preset)
                previous = new ClipState(video, range, new FrameEdits(Key: FrameProcessor.Preset(preset, frames.Images)),
                    0, true, true, true, 6, "PNG", range.Fps);
            if (previous != null && (previous.Edits.Order?.Any(i => i >= frames.Images.Count) == true ||
                previous.Edits.Patches?.Keys.Any(i => i >= frames.Images.Count) == true ||
                previous.Edits.Layers?.Keys.Any(i => i >= frames.Images.Count) == true))
            {
                previous = null;
                notice = "帧数发生变化，已跳过旧进度。";
            }
            var display = previous?.Edits.HasChanges == true
                ? await Task.Run(() => FrameProcessor.Preview(frames, previous.Edits, ct), ct) : frames;
            using var stream = new MemoryStream(bytes, writable: false);
            var board = new Bitmap(stream);
            List<Bitmap> decoded;
            try { decoded = await DecodePreviewAsync(display, ct); }
            catch { board.Dispose(); throw; }
            // 确定新素材可以显示后再切换。导入失败或取消时仍能回到原选段。
            ReleaseMedia();
            SetMode("range");
            ShareStoryboard = false;
            _prompts.Remove("repair");
            Prompt = "";
            _boardBytes = bytes;
            Storyboard = board;
            Source = video;
            NotifyMedia();
            ApplyClip(previous ?? new ClipState(video, range, new(), 0, sequence, false, false, 6, "PNG", range.Fps),
                frames, display, decoded);
            if (!_savedClips.TryGetValue(video.FilePath, out var saved) || saved.Source != video)
                _savedClips[video.FilePath] = Stable(CaptureClip()!);
            UpdateLibrarySelection();
            if (notice != null) StatusText = notice;
            if (Connected) AssistantText = "按动作选段时，勾选「参考画面」再描述动作。";
        });
    }

    private void NotifyMedia()
    {
        OnPropertyChanged(nameof(Source));
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(ShowTransparency));
        OnPropertyChanged(nameof(IsSample));
        OnPropertyChanged(nameof(GeneratedVideo));
        OnPropertyChanged(nameof(FileTitle));
        OnPropertyChanged(nameof(FileDetails));
        OnPropertyChanged(nameof(DurationSeconds));
        OnPropertyChanged(nameof(EndLabel));
        OnPropertyChanged(nameof(MiddleLabel));
        RefreshActions();
    }

    private void ApplyRange(FrameRange range)
    {
        StartSeconds = range.StartMs / 1000m;
        EndSeconds = range.EndMs / 1000m;
        Fps = range.Fps;
    }

    [RelayCommand]
    public async Task SelectAllAsync()
    {
        if (!CanAdjust) return;
        StartSeconds = 0;
        EndSeconds = DurationSeconds;
        await PreviewAsync();
    }

    [RelayCommand]
    public async Task PreviewAsync()
    {
        if (!CanAdjust || Source is not { } video || CurrentRange is not { } range) return;
        await RunAsync("正在更新预览…", ct => RenderRangeAsync(video, range, ct));
    }

    [RelayCommand]
    public async Task AskAsync()
    {
        if (!CanAsk || Source is not { } source) return;
        var range = CurrentRange ?? _rendered;
        var output = CurrentOutput;
        if (range == null || output == null) { ReportError("请先检查选段与输出参数。"); return; }
        var request = new SelectionRequest(Prompt.Trim(), source.DurationMs, source.OriginalFps, range, output,
            ShareStoryboard ? _boardBytes : null);
        await RunAsync($"{ProviderName} 正在分析选段…", async ct =>
        {
            source.EnsureUnchanged();
            var proposal = ApiMode ? await _api.SelectAsync(request, ct) : await _codex.SelectAsync(request, ct);
            ct.ThrowIfCancellationRequested();
            StatusText = "正在生成建议片段的预览…";
            await RenderRangeAsync(source, proposal.Range, ct);
            Format = proposal.Output.Format.ToUpperInvariant();
            Columns = proposal.Output.Columns;
            IncludeSheet = proposal.Output.IncludeSheet;
            AssistantText = proposal.Explanation;
            if (RequiresPng) Format = "PNG";
        }, assistant: true);
    }

    [RelayCommand]
    public void ReviewExport()
    {
        if (!CanExport || Source is not { } video || CurrentRange is not { } range || CurrentOutput is not { } output) return;
        Pause();
        try
        {
            video.EnsureUnchanged();
            var count = range.PreviewStride == 1 ? _frames.Count : range.EstimatedFrames;
            var countText = range.PreviewStride == 1 ? $"{count} 帧" : $"约 {count} 帧（已抽样预览）";
            var extras = "";
            if (output.IncludeSheet)
            {
                var size = output.SheetSize(video, count);
                if (range.PreviewStride == 1)
                    BuildSheetPreview(output.Columns, size.Rows, size.Width, size.Height);
                extras = $"\n精灵图 {output.Columns} 列 × {size.Rows} 行  ·  {size.Width} × {size.Height} px  +  JSON";
            }
            if (output.Edits?.Canvas is { } layout) extras += $"\n画布 {layout.Width} × {layout.Height} px";
            if (output.Extras != AnimationExtras.None) extras += $"\n附加 {AnimationWriter.Labels(output.Extras)}";
            if (output.UnityPackage) extras += "\nUnity · PNG 精灵 + 循环 AnimationClip" +
                (output.Edits?.Canvas?.PixelArt == true ? "  ·  Point" : "");
            if (HasColorKey) extras += $"\n透明背景  ·  原底色 {ActiveColor}";
            var fpsText = output.AnimationRate(range) == range.Fps ? $"{range.Fps} fps"
                : $"取帧 {range.Fps} fps  ·  播放 {output.AnimationRate(range)} fps";
            ConfirmationText = $"{FileTitle}\n{VideoInfo.Timecode(range.StartMs)}  –  {VideoInfo.Timecode(range.EndMs)}\n" +
                $"{fpsText}  ·  {Format} 序列  ·  {countText}{extras}";
            _pendingExport = new(video, range, output, OutputDirectory);
            IsConfirming = true;
        }
        catch (Exception e) { ReportError(e.Message); }
    }

    [RelayCommand]
    public void BackToEditor() => IsConfirming = false;

    [RelayCommand]
    public async Task ConfirmExportAsync()
    {
        if (!IsConfirming || _pendingExport is not { } intent) return;
        IsConfirming = false;
        if (!CanExport || Source != intent.Video || CurrentRange != intent.Range ||
            CurrentOutput != intent.Options || OutputDirectory != intent.Directory)
        {
            ReportError("导出参数已变化，请重新检查后确认。");
            return;
        }
        await RunAsync("正在准备导出…", async ct =>
        {
            var progress = new Progress<ExportProgress>(p =>
            {
                // 阻止已经结束或取消的任务通过异步进度回调覆盖最终状态。
                if (_operation?.Token != ct || ct.IsCancellationRequested) return;
                Indeterminate = false;
                Progress = Math.Clamp(100.0 * p.Written / Math.Max(1, p.Expected), 0, 99);
                StatusText = $"{p.Stage}  ·  {p.Written} / 约 {p.Expected} 帧";
            });
            EnsureProjectOutput(intent.Directory);
            var result = await _extractor.ExportAsync(intent.Video, intent.Range, intent.Options, intent.Directory, progress, ct);
            ResultFolder = result.Folder;
            Progress = 100;
            StatusText = $"已导出 {result.FrameCount} 帧" + (result.HasSheet ? "、精灵图与 JSON" : "") + (intent.Options.UnityPackage ? "、Unity 动画包" : "") +
                (intent.Options.Extras == AnimationExtras.None ? "" : "、" + AnimationWriter.Labels(intent.Options.Extras)) + "。";
        });
    }

    [RelayCommand]
    public void Cancel()
    {
        if (_operation == null) return;
        StatusText = "正在取消…";
        _operation.Cancel();
    }

    public void ReportError(string message)
    {
        HasError = true;
        StatusText = message;
    }

    private async Task RunAsync(string status, Func<CancellationToken, Task> action, bool assistant = false)
    {
        if (_operation != null || _disposed) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        Pause();
        HasError = false;
        IsBusy = true;
        Indeterminate = true;
        Progress = 0;
        StatusText = status;
        ResultFolder = null;
        try { await action(operation.Token); }
        catch (OperationCanceledException)
        {
            StatusText = "已取消，未写入新的导出文件。";
            if (assistant) _suggestionFailed = true;
        }
        catch (Exception e)
        {
            Logger.Warn($"操作未完成，{e.GetType().Name}");
            var detail = e switch
            {
                UnauthorizedAccessException => "没有访问权限，请检查视频或更换输出文件夹。",
                System.ComponentModel.Win32Exception => "无法启动所需程序，请检查安装与运行权限。",
                _ => e.Message
            };
            ReportError(detail);
            if (assistant)
            {
                _suggestionFailed = true;
                AssistantText = detail;
                StatusText = "未应用新建议。请重试，或用手动参数更新预览。";
            }
        }
        finally
        {
            _operation = null;
            IsBusy = false;
            Indeterminate = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        ClearSheetPreview();
        ClearArtwork();
        ClearGuide();
        ClearSequence();
        DisposeBatch();
        StudioOpen = false;
        RefreshRaw();
        Reference = null;
        ReleaseMedia();
        foreach (var item in Library) item.Dispose();
        Library.Clear();
        _clips.Clear();
        _savedClips.Clear();
        _previousRanges.Clear();
    }
}
