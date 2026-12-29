using System.Diagnostics;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Models;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly Stopwatch _playback = new();
    private List<Bitmap> _frames = [];
    private FrameRange? _rendered;
    private int _index;
    private int _anchor;
    [ObservableProperty] private Bitmap? _currentFrame;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private decimal? _playbackFps = 12;
    private int? AnimationFps => PlaybackFps is >= 1 and <= 120 && PlaybackFps == decimal.Truncate(PlaybackFps.Value)
        ? (int)PlaybackFps.Value : null;
    public string AnimationLength => AnimationFps is { } rate && _rendered is { } range
        ? $"{(Sampled ? "约 " : "")}{(Sampled ? range.EstimatedFrames : _frames.Count) / (double)rate:0.###} 秒"
        : "–";

    partial void OnPlaybackFpsChanged(decimal? value)
    {
        if (!IsBusy && HasFrames)
        {
            ResultFolder = null;
            if (AnimationFps == null)
            {
                Pause();
                ReportError("播放帧率应为 1 到 120 之间的整数。");
            }
            else
            {
                if (IsPlaying) Play();
                HasError = false;
                StatusText = $"循环时长 {AnimationLength}，播放帧率会同步到图集和 Unity 动画。";
            }
        }
        RefreshActions();
    }

    public bool IsFresh => _rendered != null && _frames.Count > 0 && _rendered == CurrentRange;
    public bool CanPlay => CanAdjust && IsFresh;
    public bool HasFrames => _frames.Count > 0;
    public string FrameLabel => HasFrames ? $"{_index + 1:00} / {_frames.Count:00}" : "00 / 00";
    public string TimeLabel => VideoInfo.Timecode(PlayheadMs);
    public string PreviewLabel => !HasFrames ? "预览" : _suggestionFailed ? "上次预览" : !IsFresh ? "待更新" :
        _rendered!.PreviewStride == 1 ? "循环预览" : $"抽样预览  ·  每 {_rendered.PreviewStride} 帧";
    public long PlayheadMs => _rendered is { } range
        ? range.StartMs + (long)(OriginalIndex(_index) * 1000d / range.Fps) : 0;

    private static List<Bitmap> DecodeFrames(PreviewFrames preview, CancellationToken ct)
    {
        var decoded = new List<Bitmap>(preview.Images.Count);
        try
        {
            foreach (var data in preview.Images)
            {
                ct.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(data, writable: false);
                decoded.Add(new Bitmap(stream));
            }
            return decoded;
        }
        catch
        {
            foreach (var frame in decoded) frame.Dispose();
            throw;
        }
    }

    private static async Task<List<Bitmap>> DecodePreviewAsync(PreviewFrames preview, CancellationToken ct)
    {
        var decoded = await Task.Run(() => DecodeFrames(preview, ct), ct);
        if (ct.IsCancellationRequested)
        {
            foreach (var frame in decoded) frame.Dispose();
            ct.ThrowIfCancellationRequested();
        }
        return decoded;
    }

    private void ShowPreview(PreviewFrames preview, List<Bitmap> decoded)
    {
        ClearAnalysis();
        _display = preview;
        var range = preview.Range;
        var previous = _frames;
        _suggestionFailed = false;
        _frames = decoded;
        _rendered = range;
        SetIndex(0);
        BuildCells();
        foreach (var frame in previous) frame.Dispose();
        var count = range.PreviewStride > 1 ? $"约 {range.EstimatedFrames} 帧，已抽样预览 {_frames.Count} 帧" : $"{_frames.Count} 帧";
        StatusText = $"预览就绪  ·  {count}  ·  确认导出后才会保存。";
        RefreshActions();
        Play();
    }

    private void ReleaseMedia()
    {
        Pause();
        Source = null;
        _boardBytes = null;
        _rendered = null;
        ResetSequence();
        var old = Storyboard;
        Storyboard = null;
        old?.Dispose();
        var previous = _frames;
        _frames = [];
        SetIndex(0);
        BuildCells();
        foreach (var frame in previous) frame.Dispose();
        NotifyMedia();
    }

    private void SetIndex(int index)
    {
        if (_index < Cells.Count) Cells[_index].Current = false;
        _index = HasFrames ? Math.Clamp(index, 0, _frames.Count - 1) : 0;
        if (_index < Cells.Count) Cells[_index].Current = true;
        CurrentFrame = HasFrames ? _frames[_index] : null;
        if (StudioOpen && ShowRaw) RefreshRaw();
        else OnPropertyChanged(nameof(StudioFrame));
        OnPropertyChanged(nameof(HasFrames));
        OnPropertyChanged(nameof(PlayheadMs));
        OnPropertyChanged(nameof(FrameLabel));
        if (!IsPlaying)
        {
            OnPropertyChanged(nameof(RepairButtonLabel));
            OnPropertyChanged(nameof(CurrentPosition));
        }
        OnPropertyChanged(nameof(TimeLabel));
    }

    [RelayCommand]
    public void TogglePlay()
    {
        if (!CanPlay) return;
        if (IsPlaying) Pause();
        else Play();
    }

    private void Play()
    {
        if (!IsFresh || _frames.Count < 2 || AnimationFps == null) return;
        if (StudioOpen)
        {
            CompareOriginal = false;
            ChangeTool("浏览");
        }
        _anchor = _index;
        _playback.Restart();
        IsPlaying = true;
    }

    public void Pause()
    {
        IsPlaying = false;
        _playback.Stop();
    }

    // 用经过时间计算当前帧，避免在 UI 忙碌时逐帧计时造成播放漂移。
    public void Tick()
    {
        if (BatchOpen) { TickBatch(); return; }
        if (IsReviewingArtwork) { TickArtwork(); return; }
        if (!IsPlaying || _rendered == null || _frames.Count == 0) return;
        var position = (long)(_playback.Elapsed.TotalSeconds * (AnimationFps ?? _rendered.Fps) / _rendered.PreviewStride);
        int next = _loop is { } loop ? loop.Start + (int)((_anchor - loop.Start + position) % loop.Length)
            : (int)((_anchor + position) % _frames.Count);
        if (next != _index) SetIndex(next);
    }

    public void Seek(long videoMs)
    {
        if (!CanPlay || _rendered == null) return;
        Pause();
        var position = Math.Clamp(videoMs - _rendered.StartMs, 0, _rendered.DurationMs);
        SetIndex(NearestIndex(position * _rendered.Fps / 1000));
    }

    [RelayCommand]
    public void Step(string direction)
    {
        if (!CanPlay) return;
        Pause();
        StopLoop();
        SetIndex((_index + _frames.Count + (direction == "back" ? -1 : 1)) % _frames.Count);
    }
}
