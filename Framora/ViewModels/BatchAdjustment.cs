using CommunityToolkit.Mvvm.ComponentModel;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

/// <summary>单条视频独立试算。仅在用户采纳后替换整批中的对应项。</summary>
public sealed partial class BatchAdjustment : ObservableObject, IDisposable
{
    private readonly BatchStep _initial;
    private readonly BatchItem _candidate;
    private BatchPreview? _result;
    internal BatchItem Original { get; }
    internal VideoInfo Source { get; }
    public BatchItem Shown => _result != null ? _candidate : Original;
    public BatchForm Form { get; }
    public decimal Duration => Source.DurationMs / 1000m;
    public string SourceDetails => "原片  ·  " + Source;
    [ObservableProperty] private decimal? _start;
    [ObservableProperty] private decimal? _end;
    [ObservableProperty] private decimal? _playback;
    [ObservableProperty] private decimal? _hue;
    public bool CanApply => _result != null && Matches(_result.Step);
    public string PreviewLabel => Shown.Snapshot is not { } preview ? "原片封面"
        : !Matches(preview.Step) ? "参数已改，画面仍为上次预览" : _result == null ? "批量预览" : "调整后预览";

    internal BatchAdjustment(BatchItem item)
    {
        Original = item;
        (Source, _initial) = item.Plan ?? throw new InvalidOperationException("请先生成批量预览。");
        _candidate = new BatchItem(item.Item);
        Form = BatchForm.From(_initial);
        Start = _initial.StartMs / 1000m;
        End = _initial.EndMs / 1000m;
        Playback = _initial.PlaybackFps;
        Hue = _initial.Hue;
        Form.PropertyChanged += (_, _) => Refresh();
    }

    partial void OnStartChanged(decimal? value) => Refresh();
    partial void OnEndChanged(decimal? value) => Refresh();
    partial void OnPlaybackChanged(decimal? value) => Refresh();
    partial void OnHueChanged(decimal? value) => Refresh();

    private void Refresh()
    {
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(PreviewLabel));
    }

    private bool Matches(BatchStep step)
    {
        try { return Read() == step; }
        catch (ArgumentException) { return false; }
    }

    internal BatchStep Read()
    {
        var form = Form.Read();
        if (Start is not >= 0 || End is not > 0 || End > Duration || Start >= End)
            throw new ArgumentException("请检查起止秒数，结束时间不能超出原片。");
        if (Playback is not (>= 1 and <= 120) || Playback != decimal.Truncate(Playback.Value) ||
            Hue is not (>= -180 and <= 180) || Hue != decimal.Truncate(Hue.Value))
            throw new ArgumentException("播放帧率和色相需要填写范围内的整数。");
        var source = new BatchSource(_initial.Id, Original.Name, Source.DurationMs, Source.OriginalFps, Source.Width, Source.Height);
        var step = form.For(source) with
        {
            StartMs = (long)Math.Round(Start.Value * 1000), EndMs = (long)Math.Round(End.Value * 1000),
            PlaybackFps = (int)Playback.Value, Hue = (int)Hue.Value
        };
        step.Validate(source);
        return step;
    }

    internal void Show(BatchPreview result)
    {
        if (Source != result.Source || !Matches(result.Step))
            throw new ArgumentException("参数已改变，请重新预览这条视频。");
        _candidate.Load(result);
        _result = result;
        OnPropertyChanged(nameof(Shown));
        Refresh();
    }

    internal void Apply()
    {
        if (!CanApply || _result == null) throw new ArgumentException("参数已改变，请重新预览这条视频。");
        Source.EnsureUnchanged();
        Original.Load(_result with { Note = string.IsNullOrEmpty(_result.Note) ? "已单独调整" : $"已单独调整  ·  {_result.Note}" });
        Original.Item.Checked = true;
    }

    public void Dispose() => _candidate.Dispose();
}
