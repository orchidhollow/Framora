using Framora.Models;

namespace Framora.Services;

internal sealed record BatchPreview(VideoInfo Source, BatchStep Step, OutputOptions Output, int Count,
    string Note, IReadOnlyList<byte[]> Images)
{
    public string RangeText => $"{VideoInfo.Timecode(Step.StartMs)} – {VideoInfo.Timecode(Step.EndMs)}   ·   " +
        $"{(Step.Range.PreviewStride > 1 ? "约 " : "")}{Count} 帧   ·   {Step.PlaybackFps} fps";
    public string OutputText
    {
        get
        {
            var (w, h) = Output.Dimensions(Source);
            var key = Output.Edits?.Key;
            string matte = key?.Mode switch
            {
                MatteMode.Effect => "半透明特效", MatteMode.Composite => "角色 + 特效", _ => "纯色抠图"
            };
            return $"{w} × {h}  ·  PNG" + (key == null ? "" : $"  ·  {matte} {key.Hex}") +
                (Step.IncludeSheet ? $"  ·  {Step.Columns} 列图集" : "") + (Step.Unity ? "  ·  Unity" : "") +
                (Output.Extras == AnimationExtras.None ? "" : $"  ·  {AnimationWriter.Labels(Output.Extras)}");
        }
    }
}

internal sealed class BatchProcessor(IFrameExtractor extractor)
{
    public async Task<BatchPreview> PreviewAsync(VideoInfo source, BatchStep step, int previewBudget, CancellationToken ct)
    {
        source.EnsureUnchanged();
        var range = step.Range;
        var raw = await extractor.PreviewAsync(source, range, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            List<string> notes = [];
            BackgroundKey? key;
            try { key = FrameProcessor.Preset(step.Key, raw.Images); }
            catch (InvalidOperationException) when (step.Key is "auto" or "mixed" or "effect")
            {
                key = null;
                notes.Add("透明边缘，保留原图");
            }
            var layout = step.Size > 0 ? new CanvasLayout(step.Size, step.Size) : null;
            var edits = new FrameEdits(Key: key, Grade: step.Hue == 0 ? null : new(step.Hue), Canvas: layout);
            var result = FrameProcessor.Preview(raw, edits, ct);
            if (step.Loop || step.Deduplicate)
            {
                var analysis = FrameAnalyzer.Analyze(result.Images, ct);
                var order = analysis.Selected(result.Images.Count, step.Loop, step.Deduplicate);
                if (step.Loop) notes.Add(analysis.Loops.Length == 0 ? "无可靠循环，保留选段" : $"循环 {analysis.Loops[0].Label}");
                if (step.Deduplicate)
                    notes.Add($"去重 {(step.Loop ? analysis.Loops.FirstOrDefault()?.Length : null) ?? result.Images.Count} → {order.Length} 帧");
                edits = edits with { Order = order };
                result = new(range, order.Select(i => result.Images[i]).ToArray());
            }
            if (step.Hue != 0) notes.Add($"色相 {step.Hue}°");
            if (step.Fps != step.PlaybackFps) notes.Add($"取帧 {step.Fps} fps");
            var output = new OutputOptions("png", step.IncludeSheet, step.Columns, step.Unity, edits, step.PlaybackFps,
                AnimationWriter.Parse(step.Extra));
            output.Validate();
            int count = range.PreviewStride == 1 ? result.Images.Count : checked((int)range.EstimatedFrames);
            if (step.IncludeSheet) output.SheetSize(source, count);
            int limit = Math.Min(previewBudget, result.Images.Count);
            if (limit < count) notes.Add($"抽样预览 {limit} 帧");
            var images = new List<byte[]>(limit);
            for (int i = 0; i < limit; ++i)
            {
                ct.ThrowIfCancellationRequested();
                var data = result.Images[(int)((long)i * result.Images.Count / limit)];
                using var bitmap = FrameProcessor.Decode(data);
                double scale = Math.Min(1, Math.Min(320d / bitmap.Width, 204d / bitmap.Height));
                images.Add(scale >= 1 ? data : FrameProcessor.FitPng(data,
                    Math.Max(1, (int)Math.Round(bitmap.Width * scale)), Math.Max(1, (int)Math.Round(bitmap.Height * scale))));
            }
            return new BatchPreview(source, step, output, count, string.Join("  ·  ", notes), images);
        }, ct).ConfigureAwait(false);
    }

    // 所有子任务在同一临时目录中完成，批次整体成功后一次移动。任一失败或取消都不会留下半套批量成品。
    public async Task<string> ExportAsync(IReadOnlyList<BatchPreview> previews, string directory,
        IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        if (previews.Count == 0 || !Path.IsPathFullyQualified(directory))
            throw new ArgumentException("请选择需要导出的预览和保存目录。");
        foreach (var preview in previews) preview.Source.EnsureUnchanged();
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        using var staging = new ScratchDirectory(directory);
        for (int i = 0; i < previews.Count; ++i)
        {
            ct.ThrowIfCancellationRequested();
            var item = previews[i];
            progress?.Report(new(i, previews.Count, $"正在导出 {Path.GetFileName(item.Source.FilePath)}"));
            var result = await extractor.ExportAsync(item.Source, item.Step.Range, item.Output, staging.Folder, null, ct)
                .ConfigureAwait(false);
            if (item.Step.Range.PreviewStride == 1 && result.FrameCount != item.Count)
                throw new InvalidOperationException("导出帧数与预览不同，请重新预览。");
        }
        foreach (var preview in previews) preview.Source.EnsureUnchanged();
        ct.ThrowIfCancellationRequested();
        var target = Path.Combine(directory, $"批量导出_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..5]}");
        Directory.Move(staging.Folder, target);
        return target;
    }
}
