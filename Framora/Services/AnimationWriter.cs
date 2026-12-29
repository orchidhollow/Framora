using System.Globalization;
using System.IO.Compression;
using Framora.Models;

namespace Framora.Services;

internal static class AnimationWriter
{
    internal static readonly AnimationExtras[] Kinds =
        [AnimationExtras.Zip, AnimationExtras.Gif, AnimationExtras.Apng, AnimationExtras.WebM, AnimationExtras.Mp4, AnimationExtras.Mov, AnimationExtras.Svg];
    internal static string Labels(AnimationExtras extras) =>
        string.Join("、", Kinds.Where(k => extras.HasFlag(k)).Select(Label));

    internal static AnimationExtras Parse(string value) => value switch
    {
        "none" => AnimationExtras.None, "zip" => AnimationExtras.Zip, "gif" => AnimationExtras.Gif,
        "apng" => AnimationExtras.Apng, "webm" => AnimationExtras.WebM, "mp4" => AnimationExtras.Mp4,
        "mov" => AnimationExtras.Mov, "svg" => AnimationExtras.Svg, _ => throw new ArgumentException("不支持的动画格式。")
    };

    private static string Label(AnimationExtras kind) => kind == AnimationExtras.WebM ? "WebM" : kind.ToString().ToUpperInvariant();

    internal static async Task WriteAsync(FFmpegService tools, string folder, OutputOptions options,
        int count, int fps, IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        foreach (var kind in Kinds)
        {
            if (!options.Extras.HasFlag(kind)) continue;
            ct.ThrowIfCancellationRequested();
            progress?.Report(new(count, count, $"正在生成 {Label(kind)}"));
            if (kind == AnimationExtras.Svg)
            {
                var destination = Directory.CreateDirectory(Path.Combine(folder, "svg")).FullName;
                await Task.Run(() =>
                {
                    for (int i = 1; i <= count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var data = File.ReadAllBytes(Path.Combine(folder, $"frame_{i:0000}.png"));
                        SvgFrame.Write(data, Path.Combine(destination, $"frame_{i:0000}.svg"), ct);
                    }
                }, ct).ConfigureAwait(false);
                continue;
            }
            if (kind == AnimationExtras.Zip)
            {
                await ZipAsync(folder, count, options.Format, ct).ConfigureAwait(false);
                continue;
            }
            // 动图和视频都从已经挑选、修整的最终帧生成，使用播放帧率，不再从原视频重采样。
            var output = "animation." + kind.ToString().ToLowerInvariant();
            string[] args = kind switch
            {
                AnimationExtras.Gif => ["-filter_complex",
                    "[0:v]split[a][b];[a]palettegen=stats_mode=diff:reserve_transparent=1[p];[b][p]paletteuse=dither=bayer:bayer_scale=3:alpha_threshold=128", "-loop", "0"],
                AnimationExtras.Apng => ["-c:v", "apng", "-pix_fmt", "rgba", "-plays", "0", "-f", "apng"],
                AnimationExtras.WebM => ["-c:v", "libvpx-vp9", "-pix_fmt", "yuva420p", "-lossless", "1", "-auto-alt-ref", "0",
                    "-threads", "4", "-row-mt", "1", "-cpu-used", "4", "-metadata:s:v:0", "alpha_mode=1"],
                AnimationExtras.Mp4 => ["-vf", "format=gbrap,premultiply=inplace=1,pad=ceil(iw/2)*2:ceil(ih/2)*2:color=black,format=yuv420p",
                    "-c:v", "libx264", "-crf", "16", "-movflags", "+faststart"],
                AnimationExtras.Mov => ["-c:v", "png", "-pix_fmt", "rgba", "-movflags", "+faststart"],
                _ => throw new ArgumentException("不支持的动画格式。")
            };
            try
            {
                await LocalProcess.RunAsync(tools.Encoder, folder, ["-nostdin", "-hide_banner", "-v", "error", "-n",
                    "-framerate", fps.ToString(CultureInfo.InvariantCulture), "-start_number", "1", "-i", "frame_%04d.png",
                    "-an", .. args, output], ct).ConfigureAwait(false);
                if (new FileInfo(Path.Combine(folder, output)).Length <= 0)
                    throw new IOException($"{Label(kind)} 导出为空。");
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidOperationException($"无法生成 {Label(kind)}，请检查编码器和画布尺寸。{e.Message}", e);
            }
        }
    }

    private static async Task ZipAsync(string folder, int count, string format, CancellationToken ct)
    {
        await using var stream = File.Create(Path.Combine(folder, "frames.zip"));
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        for (int i = 1; i <= count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var name = $"frame_{i:0000}.{format}";
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            await using var input = File.OpenRead(Path.Combine(folder, name));
            await using var output = entry.Open();
            await input.CopyToAsync(output, ct).ConfigureAwait(false);
        }
    }
}
