using System.Diagnostics;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, string> _prompts = [];
    private string _mode = "range";
    private byte[]? _referencePng;
    private AnimationSheet? _pendingSheet;
    private (SpriteAction Action, AnimationSheet Sheet)? _guide;
    [ObservableProperty] private Bitmap? _guidePreview;
    public bool HasGuide => _guide != null;
    public string GuideText => _guide is { } g ? $"{g.Action.Label}  ·  {g.Action.Count} 帧  ·  {g.Action.Rate} fps" : "";
    internal string WorkshopDirectory => Environment.GetEnvironmentVariable("FRAMORA_SPRITE_STUDIO")
        ?? Path.Combine(_catalog.DataDirectory, "sprite-action-studio");
    private byte[]? _pendingPatch;
    private int _patchIndex;
    private readonly Stopwatch _candidateClock = new();
    private List<Bitmap> _poses = [];
    [ObservableProperty] private Bitmap? _candidate;
    [ObservableProperty] private Bitmap? _candidatePose;
    [ObservableProperty] private bool _isReviewingArtwork;

    public bool IsSelectionMode => _mode == "range";
    public bool IsCreateMode => _mode == "create";
    public bool IsRepairMode => _mode == "repair";
    public bool IsSheetReview => _pendingSheet != null;
    public bool CanTypePrompt => CanEdit && (HasSource || IsCreateMode);
    public bool CanSplit => IsCreateMode && CanEdit && HasReference && _referencePng != null;
    public bool CanCreate => CanSplit && Connected && (HasGuide || !string.IsNullOrWhiteSpace(Prompt));
    public bool CanRepair => IsRepairMode && CanPickFrames && !IsPlaying && Connected;
    public string PromptHint => _mode switch
    {
        "create" when HasGuide => "可选，补充表情、道具或服装细节…",
        "create" => "描述动作，例如，面向右侧原地奔跑，围巾随动作摆动…",
        "repair" => "描述这帧要修正的地方，留空则按相邻动作修复轮廓…",
        _ => "例如，截取中间 2 秒，每秒 12 帧，排成 6 列精灵图…"
    };
    public string ArtHint => !Connected ? "请连接 Codex，或在设置中启用图像 API。也可使用下方的离线功能。" :
        IsCreateMode && HasGuide ? "将发送角色图与姿势图，描述可留空。" :
        IsCreateMode ? "发送一张角色图，生成九个动作姿势。确认后在本机合成视频。" :
        !HasFrames ? "请先从素材库选择视频。" : Sampled ? $"请将选段缩短至 {FrameRange.PreviewLimit} 帧以内。" :
        !IsFresh ? "请先更新预览。" : IsPlaying ? "暂停播放，或在序列帧中点击要修正的画面。" :
        "仅发送当前帧和相邻帧，最多三张。可对比并选择是否替换。";
    public string ArtCost => ApiMode ? "图像请求按接口计费" : "使用 Codex 图片额度";
    public string RepairButtonLabel => CanPickFrames && !IsPlaying ? $"生成第 {_index + 1} 帧的修正图" : "生成修正图";
    public string ReviewTitle => IsSheetReview ? "检查角色动作" : $"检查第 {_index + 1} 帧";
    public string ReviewHint => _pendingSheet is { } sheet
        ? $"确认后保存无损 MOV，按 {sheet.Rate} fps 取出 {sheet.Frames.Length} 帧。"
        : "只替换当前帧，保留其余画面和帧序。替换后可在序列帧中撤销。";
    public string ReviewAction => IsSheetReview ? "生成视频并取帧" : "替换当前帧";
    public string CandidateLabel => _pendingSheet is { } sheet ? $"动作原画  ·  {sheet.Frames.Length} 帧" : "原帧";
    public string ResultLabel => _pendingSheet is { } sheet ? $"透明预览  ·  {sheet.Rate} fps" : "修正候选";
    public string GeneratedDirectory => Path.Combine(ProjectFolder, "Generated");
    public bool GeneratedVideo => Source != null && IsGenerated(Source);

    private bool IsWorkshopVideo(VideoInfo video) =>
        MediaCatalog.PathComparer.Equals(Path.GetDirectoryName(video.FilePath), GeneratedDirectory) &&
        Path.GetFileName(video.FilePath).StartsWith("工坊_", StringComparison.Ordinal) && video.HasAlpha &&
        video.OriginalFps is >= 1 and <= 120;

    private bool IsGenerated(VideoInfo video) => IsWorkshopVideo(video) ||
        MediaCatalog.PathComparer.Equals(Path.GetDirectoryName(video.FilePath), GeneratedDirectory) &&
        Path.GetFileName(video.FilePath).StartsWith("角色动作_", StringComparison.Ordinal) &&
        video.DurationMs == 1000 && Math.Abs(video.OriginalFps - AnimationComposer.Fps) < 0.01;

    private void RefreshArtActions()
    {
        OnPropertyChanged(nameof(CanTypePrompt));
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanRepair));
        OnPropertyChanged(nameof(RepairButtonLabel));
        OnPropertyChanged(nameof(ArtHint));
    }

    [RelayCommand]
    public void ChooseMode(string mode)
    {
        if (!CanEdit || mode is not ("range" or "create" or "repair")) return;
        SetMode(mode);
        if (!IsSelectionMode) Pause();
        if (IsRepairMode) FramesPanel = true;
    }

    private void SetMode(string mode)
    {
        if (_mode == mode) return;
        _prompts[_mode] = Prompt;
        _mode = mode;
        Prompt = _prompts.GetValueOrDefault(mode) ?? "";
        ShareStoryboard = false;
        foreach (var name in new[] { nameof(IsSelectionMode), nameof(IsCreateMode), nameof(IsRepairMode),
                     nameof(PromptHint), nameof(ProviderLabel) }) OnPropertyChanged(name);
        UpdateLibrarySelection();
        RefreshActions();
    }

    partial void OnIsPlayingChanged(bool value)
    {
        RefreshArtActions();
        OnPropertyChanged(nameof(StudioPlayText));
    }

    partial void OnIsReviewingArtworkChanged(bool value)
    {
        foreach (var name in new[] { nameof(IsSheetReview), nameof(ReviewTitle), nameof(ReviewHint),
                     nameof(ReviewAction), nameof(CandidateLabel), nameof(ResultLabel) }) OnPropertyChanged(name);
        RefreshActions();
    }

    private Task<byte[]> RequestArtAsync(string prompt, IReadOnlyList<byte[]> images, CancellationToken ct, bool transparent = false) =>
        ApiMode ? _api.EditImageAsync(prompt, images, ct, transparent) : _codex.GenerateImageAsync(prompt, images, ct);

    [RelayCommand]
    public void ClearGuide()
    {
        _guide = null;
        var old = GuidePreview;
        GuidePreview = null;
        old?.Dispose();
        NotifyGuide();
    }

    private void NotifyGuide()
    {
        OnPropertyChanged(nameof(HasGuide));
        OnPropertyChanged(nameof(GuideText));
        OnPropertyChanged(nameof(PromptHint));
        RefreshArtActions();
    }

    internal async Task ApplyWorkshopAsync(SpriteAction action, AnimationSheet sheet, bool import)
    {
        if (!HasProject || !CanEdit || !IsCreateMode) return;
        if (import)
        {
            await SaveAnimationAsync(sheet);
            return;
        }
        using var stream = new MemoryStream(sheet.Contact, writable: false);
        var old = GuidePreview;
        GuidePreview = new Bitmap(stream);
        old?.Dispose();
        _guide = (action, sheet);
        NotifyGuide();
        HasError = false;
        StatusText = "已选动作参考。可补充动作描述，点击生成前不会发送图片。";
    }

    [RelayCommand] public Task GenerateCharacterAsync() => PrepareCharacterAsync(useAi: true);
    [RelayCommand] public Task SplitCharacterAsync() => PrepareCharacterAsync(useAi: false);

    private async Task PrepareCharacterAsync(bool useAi)
    {
        if (!(useAi ? CanCreate : CanSplit) || Reference is not { } reference || _referencePng is not { } attached) return;
        string instruction = Prompt.Trim();
        var guide = useAi ? _guide : null;
        await RunAsync(useAi ? $"{ProviderName} 正在绘制动作姿势，可能需要几分钟…" : "正在本机切分九宫格…", async ct =>
        {
            // Use the exact reviewed snapshots. No paths or library metadata go to the model.
            var data = guide is { } g
                ? await RequestArtAsync(AnimationPrompts.Guided(g.Action, instruction), [attached, g.Sheet.Contact], ct, transparent: true)
                : useAi ? await RequestArtAsync(AnimationPrompts.Character(instruction), [attached], ct)
                : await MediaCatalog.LoadImageAsync(reference.Path, 2304, ct);
            ct.ThrowIfCancellationRequested();
            StatusText = "正在检查动作图并预览透明动画…";
            var sheet = await Task.Run(() => guide is { } selected
                ? AnimationComposer.PrepareGuided(data, selected.Action, ct) : AnimationComposer.Prepare(data, ct), ct);
            var preview = new PreviewFrames(new(0, (long)Math.Round(sheet.Frames.Length * 1000d / sheet.Rate), sheet.Rate), sheet.Frames);
            var keyed = sheet.Key == null ? preview :
                await Task.Run(() => FrameProcessor.Preview(preview, new(Key: sheet.Key), ct), ct);
            _poses = await DecodePreviewAsync(keyed, ct);
            using var stream = new MemoryStream(sheet.Contact, writable: false);
            Candidate = new Bitmap(stream);
            _pendingSheet = sheet;
            CandidatePose = _poses[0];
            _candidateClock.Restart();
            IsReviewingArtwork = true;
            StatusText = "请检查角色是否完整、动作能否衔接。";
        });
    }

    private void TickArtwork()
    {
        if (!IsReviewingArtwork || _poses.Count == 0) return;
        int n = (int)(_candidateClock.Elapsed.TotalSeconds * _pendingSheet!.Rate) % _poses.Count;
        CandidatePose = _poses[n];
    }

    [RelayCommand]
    public async Task RepairAsync()
    {
        if (!CanRepair || _originalPreview == null || Source == null || CurrentFrame == null) return;
        string instruction = Prompt.Trim();
        if (instruction.Length == 0) instruction = "修正动作衔接和线条，保持角色大小和位置。";
        var prompt = AnimationPrompts.Repair(instruction, _edits.KeyAt(RawIndex)?.Hex);
        int target = _index;
        using var source = FrameProcessor.Decode(_originalPreview.Images[_edits.SourceIndex(target)]);
        var size = source.Info;
        await RunAsync($"{ProviderName} 正在修正第 {target + 1} 帧，可能需要几分钟…", async ct =>
        {
            Source.EnsureUnchanged();
            var pictures = await Task.Run(() =>
            {
                var images = new List<byte[]>();
                // 使用编辑后的实际相邻关系。仅发送无路径及元数据的预览尺寸 PNG。
                foreach (int position in new[] { target, target - 1, target + 1 })
                {
                    ct.ThrowIfCancellationRequested();
                    if (position < 0 || position >= _frames.Count) continue;
                    int index = _edits.SourceIndex(position);
                    images.Add(_edits.Patches?.TryGetValue(index, out var patch) == true
                        ? FrameProcessor.FitPng(patch, size.Width, size.Height) : _originalPreview.Images[index]);
                }
                return images;
            }, ct);
            ct.ThrowIfCancellationRequested();
            var data = await RequestArtAsync(prompt, pictures, ct);
            await ReviewPatchAsync(data, target, ct);
        });
    }

    public async Task ReplaceFromFileAsync(string path)
    {
        if (!CanPickFrames || !IsRepairMode) return;
        var target = _index;
        await RunAsync("正在读取替换图…", async ct =>
            await ReviewPatchAsync(await MediaCatalog.LoadImageAsync(path, 4096, ct), target, ct));
    }

    private async Task ReviewPatchAsync(byte[] data, int target, CancellationToken ct)
    {
        var index = _edits.SourceIndex(target);
        var raw = _originalPreview!.Images[index];
        var patch = await Task.Run(() =>
        {
            using var bitmap = FrameProcessor.Decode(data);
            using var source = FrameProcessor.Decode(raw);
            double ratio = (double)bitmap.Width * source.Height / (bitmap.Height * (double)source.Width);
            if (Math.Abs(ratio - 1) > .08)
                throw new InvalidDataException("候选图与原帧宽高比差异较大。请使用相近画幅的单帧图片。");
            var normalized = FrameProcessor.Png(bitmap);
            var edits = _edits with { Patches = new Dictionary<int, byte[]> { [index] = normalized } };
            var display = FrameProcessor.Render(raw, index, edits, true, ct, _originalPreview.Images.Count > 96);
            return (normalized, display);
        }, ct);
        ct.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(patch.display, writable: false);
        Candidate = new Bitmap(stream);
        _pendingPatch = patch.normalized;
        _patchIndex = _edits.SourceIndex(target);
        IsReviewingArtwork = true;
        StatusText = "请对照原帧检查修正结果。";
    }

    private void ClearArtwork()
    {
        _candidateClock.Reset();
        _pendingSheet = null;
        _pendingPatch = null;
        var old = Candidate;
        Candidate = null;
        CandidatePose = null;
        IsReviewingArtwork = false;
        old?.Dispose();
        foreach (var pose in _poses) pose.Dispose();
        _poses.Clear();
    }

    [RelayCommand]
    public void RejectArtwork()
    {
        if (!IsReviewingArtwork) return;
        ClearArtwork();
        StatusText = "已放弃候选图，保留当前序列。";
    }

    [RelayCommand]
    public async Task AcceptArtworkAsync()
    {
        if (!IsReviewingArtwork || IsBusy) return;
        var sheet = _pendingSheet;
        var patch = _pendingPatch;
        ClearArtwork();
        if (patch != null && CanPickFrames && _patchIndex == _edits.SourceIndex(_index))
        {
            var patches = _edits.Patches?.ToDictionary() ?? [];
            patches[_patchIndex] = patch;
            await ChangeEditsAsync(_edits with { Patches = patches }, "正在替换当前帧…");
            if (_edits.Patches == patches) StatusText = $"已替换第 {_index + 1} 帧，可撤销。原视频未更改。";
            return;
        }
        if (sheet != null) await SaveAnimationAsync(sheet);
    }

    private async Task SaveAnimationAsync(AnimationSheet sheet)
    {
        string? path = null;
        await RunAsync("正在合成无损视频…", async ct =>
        {
            path = await AnimationComposer.ComposeAsync(sheet, Project.DirectoryPath("Generated"), ct);
        });
        if (path == null || _disposed) return;
        await ImportAsync([path]);
        if (Source?.FilePath == path)
        {
            Reference = null;
            ClearGuide();
            StatusText = $"无损 MOV 已加入素材库。已取出 {sheet.Frames.Length} 帧，可继续挑帧、修帧或导出。";
        }
    }

    public async Task ImportPastedImageAsync(Bitmap image)
    {
        if (!CanEdit) return;
        if ((long)image.PixelSize.Width * image.PixelSize.Height > 64_000_000)
        { ReportError("图片过大，请使用不超过 6400 万像素的角色图。"); return; }
        string? path = null;
        await RunAsync("正在将粘贴的角色图加入素材库…", async ct =>
        {
            using var stream = new MemoryStream();
            image.Save(stream);
            if (stream.Length > 48_000_000) throw new ArgumentException("图片过大，请使用小于 48 MB 的图片。");
            var directory = Directory.CreateDirectory(Project.DirectoryPath("Pictures")).FullName;
            using var temp = new ScratchDirectory(directory);
            var file = Path.Combine(temp.Folder, "paste.png");
            await File.WriteAllBytesAsync(file, stream.ToArray(), ct);
            ct.ThrowIfCancellationRequested();
            string target = Path.Combine(directory, $"粘贴图片_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.png");
            File.Move(file, target);
            path = target;
        });
        if (path != null && !_disposed) await ImportAsync([path]);
    }
}
