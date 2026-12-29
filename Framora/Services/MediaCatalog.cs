using System.Text.Json;
using Framora.Models;
using SkiaSharp;

namespace Framora.Services;

internal sealed record MediaEntry(string Path, bool IsImage, string Detail, byte[]? Cover, bool Missing = false);

/// <summary>素材库仅持久化引用。移出素材库不改变用户文件。</summary>
public sealed class MediaCatalog
{
    public static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly string _path;
    internal string DataDirectory { get; }
    public MediaCatalog() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Framora")) { }
    internal MediaCatalog(string directory)
    {
        DataDirectory = directory;
        _path = Path.Combine(directory, "library.json");
    }

    public static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp";

    internal string[] Load()
    {
        if (!File.Exists(_path)) return [];
        try
        {
            var paths = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(_path)) ?? [];
            return paths.Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p))
                .Distinct(PathComparer).ToArray();
        }
        catch (JsonException) { throw new InvalidDataException("素材库记录损坏，未修改原文件。"); }
    }

    internal void Save(IEnumerable<string> paths)
    {
        var saved = paths.Distinct(PathComparer).ToArray();
        Directory.CreateDirectory(DataDirectory);
        string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(saved));
            File.Move(temp, _path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static async Task<MediaEntry> InspectAsync(string path, IFrameExtractor extractor, CancellationToken ct)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("找不到素材文件。");
        if (IsImage(path))
        {
            var data = await LoadImageAsync(path, 256, ct).ConfigureAwait(false);
            return new(path, true, "角色图", data);
        }
        var video = await extractor.GetVideoInfoAsync(path, ct).ConfigureAwait(false);
        using var temp = new ScratchDirectory();
        await LocalProcess.RunAsync(FFmpegService.Find().Encoder, temp.Folder,
            ["-hide_banner", "-nostdin", "-v", "error", "-ss",
             (video.DurationMs / 2000m).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
             "-i", video.FilePath, "-map", $"0:{video.StreamIndex}", "-vf",
             "scale=280:158:force_original_aspect_ratio=decrease", "-frames:v", "1", "-q:v", "3", "cover.jpg"], ct)
            .ConfigureAwait(false);
        var file = Path.Combine(temp.Folder, "cover.jpg");
        var cover = File.Exists(file) ? await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false) : null;
        return new(video.FilePath, false, VideoInfo.Timecode(video.DurationMs).Split('.')[0], cover);
    }

    internal static async Task<byte[]> LoadImageAsync(string path, int maxSide, CancellationToken ct)
    {
        if (new FileInfo(path).Length > 48_000_000) throw new ArgumentException("参考图过大，请使用小于 48 MB 的图片。");
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var bitmap = FrameProcessor.Decode(bytes);
            double factor = Math.Min(1, maxSide / (double)Math.Max(bitmap.Width, bitmap.Height));
            if (factor == 1) return FrameProcessor.Png(bitmap);
            using var scaled = bitmap.Resize(new SKImageInfo(Math.Max(1, (int)Math.Round(bitmap.Width * factor)),
                Math.Max(1, (int)Math.Round(bitmap.Height * factor)), SKColorType.Rgba8888, SKAlphaType.Unpremul),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            return FrameProcessor.Png(scaled);
        }, ct).ConfigureAwait(false);
    }
}
