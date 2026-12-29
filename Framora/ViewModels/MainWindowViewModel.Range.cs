using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ClipState? PreviousRange => Source != null && _previousRanges.TryGetValue(Source.FilePath, out var clip)
        && clip.Source == Source ? clip : null;
    public bool CanRestoreRange => CanAdjust && _rendered != null && (!IsFresh || PreviousRange != null);

    private void ApplyClip(ClipState clip, PreviewFrames raw, PreviewFrames display, List<Bitmap> decoded)
    {
        ApplyRange(clip.Range);
        PlaybackFps = clip.PlaybackFps;
        _originalPreview = raw;
        _edits = clip.Edits;
        _history.Clear();
        _history.AddRange(clip.History);
        FramesPanel = clip.FramesPanel;
        UnityPackage = clip.Unity;
        IncludeSheet = clip.Sheet;
        Columns = clip.Columns;
        Format = RequiresPng ? "PNG" : clip.Format;
        if (_edits.Key is { } savedKey)
        {
            KeyColor = "自定义";
            CustomColor = savedKey.Hex;
            Tolerance = savedKey.Tolerance;
            Feather = savedKey.Feather;
            EdgeOnly = savedKey.EdgeOnly;
            Despill = savedKey.Despill;
        }
        else
        {
            KeyColor = "自动取色";
            Tolerance = 42;
            Feather = 32;
            EdgeOnly = false;
            Despill = true;
        }
        ShowPreview(display, decoded);
        Pause();
        SetIndex(clip.Index);
        Play();
    }

    private async Task RenderRangeAsync(VideoInfo video, FrameRange range, CancellationToken ct, ClipState? restore = null)
    {
        var before = CaptureClip();
        bool changed = range != _rendered;
        // 底色与素材相关，保留到新选段。挑帧和修正按取帧编号定位，不能直接套到新选段。
        var edits = restore?.Edits ?? (changed ? new FrameEdits(Key: _edits.Key) : _edits);
        var raw = await _extractor.PreviewAsync(video, range, ct);
        var display = edits.HasChanges ? await Task.Run(() => FrameProcessor.Preview(raw, edits, ct), ct) : raw;
        var decoded = await DecodePreviewAsync(display, ct);
        if (changed && before != null) _previousRanges[video.FilePath] = before;
        if (restore != null)
        {
            ApplyClip(restore, raw, display, decoded);
            return;
        }

        ApplyRange(range);
        if (changed)
        {
            _history.Clear();
            _edits = edits;
            PlaybackFps = range.Fps;
            FramesPanel = false;
        }
        _originalPreview = raw;
        ShowPreview(display, decoded);
        if (changed && before?.Edits.HasChanges == true)
            StatusText = "已更新选段。点击「上个选段」可恢复之前的挑帧和修正。";
    }

    [RelayCommand]
    public async Task RestoreRangeAsync()
    {
        if (!CanRestoreRange || _rendered == null) return;
        if (!IsFresh) { ApplyRange(_rendered); return; }
        if (PreviousRange is { } saved)
            await RunAsync("正在恢复上个选段…", ct => RenderRangeAsync(saved.Source, saved.Range, ct, saved));
    }
}
