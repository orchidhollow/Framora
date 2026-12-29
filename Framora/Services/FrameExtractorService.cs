using System.Globalization;
using System.Text.Json;
using Framora.Models;

namespace Framora.Services;

/// <summary>预览和导出使用同一段 FFmpeg 时间过滤器。所有输出均先写入本次任务的独立目录。</summary>
public sealed class FrameExtractorService : IFrameExtractor
{
    private readonly Func<FFmpegService> _locate;
    private readonly TimeSpan _probeTimeout;
    private static readonly string[] Quiet = ["-hide_banner", "-nostdin", "-v", "error", "-n"];

    public FrameExtractorService() : this(FFmpegService.Find) { }
    public FrameExtractorService(Func<FFmpegService> locate) : this(locate, TimeSpan.FromSeconds(30)) { }
    internal FrameExtractorService(Func<FFmpegService> locate, TimeSpan probeTimeout)
    {
        _locate = locate;
        _probeTimeout = probeTimeout;
    }

    // 文件访问授权或云盘下载可能阻塞探测。限制初次读取，不给完整解码和导出设置时限。
    private async Task<string> ProbeAsync(string probe, string path, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_probeTimeout);
        try
        {
            return await LocalProcess.RunAsync(probe, Path.GetTempPath(),
                ["-v", "error", "-protocol_whitelist", "file,pipe", "-select_streams", "V:0", "-show_entries",
                 "stream=index,width,height,duration,avg_frame_rate,r_frame_rate,codec_name,pix_fmt:stream_side_data=rotation:stream_tags=alpha_mode:format=duration",
                 "-of", "json", path], timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new IOException("读取视频超时。请检查项目目录的读取权限，并确认文件已下载到本机。");
        }
    }

    public async Task<VideoInfo> GetVideoInfoAsync(string videoPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var file = new FileInfo(Path.GetFullPath(videoPath));
        if (!file.Exists) throw new FileNotFoundException("没有找到视频文件，请重新选择。");
        var tools = _locate();
        var output = await ProbeAsync(tools.Probe, file.FullName, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(output);
        if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
            throw new InvalidOperationException("文件没有可用的视频轨道，请换一个视频。");
        var stream = streams[0];
        var width = stream.GetProperty("width").GetInt32();
        var height = stream.GetProperty("height").GetInt32();
        if (stream.TryGetProperty("side_data_list", out var sideData) &&
            sideData.EnumerateArray().Any(data => data.TryGetProperty("rotation", out var angle) && angle.GetInt32() % 180 != 0))
            (width, height) = (height, width);
        var duration = Number(stream, "duration");
        if (duration <= 0 && doc.RootElement.TryGetProperty("format", out var format))
            duration = Number(format, "duration");
        var codec = stream.TryGetProperty("codec_name", out var name) ? name.GetString() : null;
        var pixelFormat = stream.TryGetProperty("pix_fmt", out var pix) ? pix.GetString() ?? "" : "";
        bool taggedAlpha = stream.TryGetProperty("tags", out var tags) && tags.EnumerateObject().Any(tag =>
            string.Equals(tag.Name, "alpha_mode", StringComparison.OrdinalIgnoreCase) && tag.Value.ToString() == "1");
        bool animated = codec is "apng" or "gif";
        int packets = 0;
        if (duration <= 0 && animated)
        {
            // APNG 容器通常不写总时长。用各包真实结束时间，兼容不等长帧。
            await LocalProcess.RunAsync(tools.Probe, Path.GetTempPath(),
                ["-v", "error", "-protocol_whitelist", "file,pipe", "-select_streams", "V:0",
                 "-show_entries", "packet=pts_time,duration_time", "-of", "csv=p=0", file.FullName], ct, line =>
                {
                    var values = line.Split(',');
                    if (values.Length >= 2 &&
                        double.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var start) &&
                        double.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var length) &&
                        double.IsFinite(start + length) && length > 0)
                    {
                        duration = Math.Max(duration, start + length);
                        ++packets;
                    }
                }).ConfigureAwait(false);
        }
        if (duration <= 0 || duration > TimeSpan.MaxValue.TotalSeconds || width < 1 || height < 1)
            throw new InvalidOperationException("无法确定视频时长或分辨率，请使用有完整时间信息的视频。");
        var fps = Number(stream, "avg_frame_rate");
        if (fps <= 0) fps = Number(stream, "r_frame_rate");
        if (fps <= 0 && packets > 0) fps = packets / duration;
        return new(file.FullName, Math.Max(1, (long)Math.Round(duration * 1000)), width, height, fps,
            stream.GetProperty("index").GetInt32(), file.Length, file.LastWriteTimeUtc)
        {
            HasAlpha = taggedAlpha || animated || pixelFormat.StartsWith("yuva", StringComparison.Ordinal)
                || pixelFormat.StartsWith("rgba", StringComparison.Ordinal) || pixelFormat.StartsWith("gbrap", StringComparison.Ordinal)
                || pixelFormat is "bgra" or "argb" or "abgr" or "ya8",
            IsAnimatedImage = animated, AlphaCodec = taggedAlpha && codec is "vp8" or "vp9" ? codec : null
        };
    }

    internal static string[] InputOptions(VideoInfo video) => video.AlphaCodec switch
    {
        "vp9" => ["-protocol_whitelist", "file,pipe", "-c:v", "libvpx-vp9"],
        "vp8" => ["-protocol_whitelist", "file,pipe", "-c:v", "libvpx"],
        _ => ["-protocol_whitelist", "file,pipe"]
    };

    private static double Number(JsonElement element, string key)
    {
        if (!element.TryGetProperty(key, out var value)) return 0;
        var parts = value.ToString().Split('/');
        double Parse(string item) => double.TryParse(item, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0;
        double result = Parse(parts[0]) / (parts.Length > 1 ? Parse(parts[1]) : 1);
        return double.IsFinite(result) ? result : 0;
    }

    private static string Seconds(long ms) => (ms / 1000m).ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>按时间顺序排列的 4 × 3 联系表，同时供时间轴和可选的视觉选段使用。</summary>
    public async Task<byte[]> GetStoryboardAsync(VideoInfo video, CancellationToken ct)
    {
        video.EnsureUnchanged();
        var tools = _locate();
        using var temp = new ScratchDirectory();
        const string scale = "scale=288:162:force_original_aspect_ratio=decrease,pad=288:162:(ow-iw)/2:(oh-ih)/2,setsar=1";
        const string tile = "tile=4x3:nb_frames=12";
        if (video.DurationMs <= 45_000)
        {
            await LocalProcess.RunAsync(tools.Encoder, temp.Folder,
                [.. Quiet, .. InputOptions(video), "-i", video.FilePath, "-map", $"0:{video.StreamIndex}", "-vf",
                 $"fps=12000/{video.DurationMs}:start_time=0:round=near,{scale},{tile}",
                 "-frames:v", "1", "-q:v", "3", "sheet.jpg"], ct).ConfigureAwait(false);
        }
        else
        {
            // 长片分点定位，避免为了时间轴完整解码长视频。
            await Parallel.ForEachAsync(Enumerable.Range(1, 12),
                new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, async (i, token) =>
            {
                var position = video.DurationMs * (2 * i - 1) / 24;
                await LocalProcess.RunAsync(tools.Encoder, temp.Folder,
                    [.. Quiet, "-ss", Seconds(position), .. InputOptions(video), "-i", video.FilePath, "-map", $"0:{video.StreamIndex}",
                     "-vf", scale, "-frames:v", "1", "-q:v", "3", $"thumb_{i:00}.jpg"], token).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await LocalProcess.RunAsync(tools.Encoder, temp.Folder,
                [.. Quiet, "-start_number", "1", "-i", "thumb_%02d.jpg", "-vf", tile,
                 "-frames:v", "1", "-q:v", "3", "sheet.jpg"], ct).ConfigureAwait(false);
        }
        return await File.ReadAllBytesAsync(Path.Combine(temp.Folder, "sheet.jpg"), ct).ConfigureAwait(false);
    }

    private static string[] SequenceArgs(VideoInfo video, FrameRange range, string format, bool preview)
    {
        var filter = video.IsAnimatedImage
            ? $"trim=start={Seconds(range.StartMs)}:end={Seconds(range.EndMs)}"
            : $"trim=duration={Seconds(range.DurationMs)}";
        filter += $",setpts=PTS-STARTPTS,fps={range.Fps}:round=up";
        int stride = preview ? range.PreviewStride : 1;
        if (stride > 1) filter += $",select='not(mod(n,{stride}))'";
        if (preview)
            filter += (range.EstimatedFrames > 96
                ? ",scale=w='min(480,iw)':h='min(270,ih)'"
                : ",scale=w='min(832,iw)':h='min(468,ih)'") + ":force_original_aspect_ratio=decrease";
        var maxFrames = (range.EstimatedFrames + stride - 1) / stride;
        string[] encoding = format == "png" ? ["-c:v", "png", "-compression_level", preview ? "1" : "6"] : ["-c:v", "mjpeg", "-q:v", "2"];
        string[] seek = video.IsAnimatedImage ? [] : ["-ss", Seconds(range.StartMs)];
        return [.. Quiet, .. seek, .. InputOptions(video), "-i", video.FilePath, "-map", $"0:{video.StreamIndex}",
            "-vf", filter, "-frames:v", maxFrames.ToString(CultureInfo.InvariantCulture), "-fps_mode", "passthrough",
            .. encoding, "-f", "image2", "-start_number", "1", "-progress", "pipe:1", $"frame_%04d.{format}"];
    }

    public async Task<PreviewFrames> PreviewAsync(VideoInfo video, FrameRange range, CancellationToken ct)
    {
        range.Validate(video.DurationMs);
        video.EnsureUnchanged();
        using var temp = new ScratchDirectory();
        await LocalProcess.RunAsync(_locate().Encoder, temp.Folder,
            SequenceArgs(video, range, "png", preview: true), ct, _ => { }).ConfigureAwait(false);
        var result = new List<byte[]>();
        foreach (var path in Directory.EnumerateFiles(temp.Folder, "frame_*.png").Order(StringComparer.Ordinal))
            result.Add(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
        if (result.Count == 0) throw new InvalidOperationException("这段时间没有可用画面，请扩大选段。");
        return new(range, result);
    }

    public async Task<ExportResult> ExportAsync(VideoInfo video, FrameRange range, OutputOptions options,
        string outputDirectory, IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        video.EnsureUnchanged();
        range.Validate(video.DurationMs);
        options.Validate();
        var edits = options.Edits ?? new FrameEdits();
        edits.Validate(range.EstimatedFrames);
        if (options.IncludeSheet) options.SheetSize(video, edits.Order?.Length ?? range.EstimatedFrames);
        if (string.IsNullOrWhiteSpace(outputDirectory) || !Path.IsPathFullyQualified(outputDirectory))
            throw new ArgumentException("请先选择输出文件夹。");
        var tools = _locate();
        Directory.CreateDirectory(outputDirectory);
        using var temp = new ScratchDirectory(outputDirectory);
        progress?.Report(new(0, range.EstimatedFrames, "正在导出序列"));
        await LocalProcess.RunAsync(tools.Encoder, temp.Folder,
            SequenceArgs(video, range, options.Format, preview: false), ct, line =>
            {
                if (line.StartsWith("frame=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(6), out var current))
                    progress?.Report(new(current, range.EstimatedFrames, "正在导出序列"));
            }).ConfigureAwait(false);
        var count = Directory.EnumerateFiles(temp.Folder, $"frame_*.{options.Format}").Count();
        if (count == 0) throw new InvalidOperationException("没有导出任何帧，请检查选段。");
        if (edits.HasChanges)
        {
            int before = count;
            await Task.Run(() => ApplyEdits(temp.Folder, options.Format, video, before, edits, progress, ct), ct)
                .ConfigureAwait(false);
            count = edits.Count(before);
        }
        if (options.IncludeSheet)
        {
            progress?.Report(new(count, count, "正在合成精灵图"));
            await MakeSheetAsync(tools, temp.Folder, video, range, options, count, ct).ConfigureAwait(false);
        }
        if (options.Extras != AnimationExtras.None)
            await AnimationWriter.WriteAsync(tools, temp.Folder, options, count, options.AnimationRate(range), progress, ct)
                .ConfigureAwait(false);
        var stem = Path.GetFileNameWithoutExtension(video.FilePath);
        if (options.UnityPackage)
        {
            progress?.Report(new(count, count, "正在打包 Unity 动画"));
            await Task.Run(() => UnityPackageWriter.Write(temp.Folder, stem, count, options.AnimationRate(range),
                edits.Canvas?.PixelArt == true, ct), ct).ConfigureAwait(false);
        }
        video.EnsureUnchanged();
        ct.ThrowIfCancellationRequested();
        var name = $"{stem}_frames_{DateTime.Now:yyyyMMdd_HHmmss}";
        for (var n = 1; ; n++)
        {
            ct.ThrowIfCancellationRequested();
            var destination = Path.Combine(outputDirectory, n == 1 ? name : $"{name}_{n}");
            try
            {
                Directory.Move(temp.Folder, destination);
                return new(destination, count, options.IncludeSheet);
            }
            catch (IOException) when (Directory.Exists(destination) || File.Exists(destination)) { }
        }
    }

    private static void ApplyEdits(string folder, string format, VideoInfo video, int total, FrameEdits edits,
        IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        edits.Validate(total);
        string source = Directory.CreateDirectory(Path.Combine(folder, "originals")).FullName;
        string Name(int index) => $"frame_{index + 1:0000}.{format}";
        for (int i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            File.Move(Path.Combine(folder, Name(i)), Path.Combine(source, Name(i)));
        }
        int count = edits.Count(total);
        for (int n = 0; n < count; n++)
        {
            ct.ThrowIfCancellationRequested();
            int index = edits.SourceIndex(n);
            string input = Path.Combine(source, Name(index)), output = Path.Combine(folder, Name(n));
            if (edits.HasPixels)
                File.WriteAllBytes(output, FrameProcessor.Render(File.ReadAllBytes(input), index, edits, false, ct));
            else File.Move(input, output);
            if (n % 4 == 0 || n + 1 == count) progress?.Report(new(n + 1, count,
                edits.Key == null ? "正在整理帧顺序" : "正在移除背景"));
        }
        Directory.Delete(source, true);
    }

    private static async Task MakeSheetAsync(FFmpegService tools, string folder, VideoInfo video, FrameRange range,
        OutputOptions options, int count, CancellationToken ct)
    {
        var size = options.SheetSize(video, count);
        await LocalProcess.RunAsync(tools.Encoder, folder,
            [.. Quiet, "-start_number", "1", "-i", $"frame_%04d.{options.Format}", "-vf",
             $"format=rgba,tile={options.Columns}x{size.Rows}:nb_frames={count}:color=black@0",
             "-frames:v", "1", "sprite.png"], ct).ConfigureAwait(false);
        if (!File.Exists(Path.Combine(folder, "sprite.png"))) throw new IOException("精灵图未生成。");
        var dimensions = options.Dimensions(video);
        var manifest = new
        {
            image = "sprite.png", width = size.Width, height = size.Height, columns = options.Columns, rows = size.Rows,
            fps = options.AnimationRate(range), sampleFps = range.Fps, startMs = range.StartMs, endMs = range.EndMs,
            frameCount = count, durationMs = (long)Math.Round(count * 1000d / options.AnimationRate(range)),
            colorKey = options.Edits?.Key?.Hex, pixelArt = options.Edits?.Canvas?.PixelArt == true,
            frames = Enumerable.Range(0, count).Select(i => new
            {
                index = i, sourceIndex = options.Edits?.SourceIndex(i) ?? i,
                repaired = options.Edits?.Patches?.ContainsKey(options.Edits.SourceIndex(i)) == true,
                file = $"frame_{i + 1:0000}.{options.Format}",
                x = i % options.Columns * dimensions.Width, y = i / options.Columns * dimensions.Height,
                w = dimensions.Width, h = dimensions.Height
            })
        };
        await using var stream = File.Create(Path.Combine(folder, "sprite.json"));
        await JsonSerializer.SerializeAsync(stream, manifest, new JsonSerializerOptions { WriteIndented = true }, ct)
            .ConfigureAwait(false);
    }
}
