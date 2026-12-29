using System.Text.Json;
using Framora.Models;
using SkiaSharp;

namespace Framora.Services;

internal sealed record MediaEntry(string Path, bool IsImage, string Detail, byte[]? Cover, bool Missing = false);
internal sealed record ImagePreview(byte[] Bytes, int Width, int Height);

/// <summary>全局只记录最近项目。旧版引用列表仅供用户选择迁移。</summary>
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

    public static bool IsImage(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => !IsAnimatedPng(path),
        ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".svg" => true,
        _ => false
    };

    private static bool IsAnimatedPng(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var input = File.OpenRead(path);
            Span<byte> header = stackalloc byte[8];
            input.ReadExactly(header);
            if (!header.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return false;
            for (int n = 0; n < 1024 && input.Length - input.Position >= 12; n++)
            {
                input.ReadExactly(header);
                if (header[4..].SequenceEqual("acTL"u8)) return true;
                if (header[4..].SequenceEqual("IDAT"u8)) return false;
                input.Seek(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header) + 4L, SeekOrigin.Current);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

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

    internal bool HasLegacy => File.Exists(_path);
    private string RecentPath => Path.Combine(DataDirectory, "projects.json");

    internal RecentProject[] Recent()
    {
        if (!File.Exists(RecentPath)) return [];
        try
        {
            var projects = JsonSerializer.Deserialize<RecentProject[]>(File.ReadAllBytes(RecentPath)) ?? [];
            return projects.Where(p => p != null && !string.IsNullOrWhiteSpace(p.Folder)
                    && Path.IsPathFullyQualified(p.Folder) && !string.IsNullOrWhiteSpace(p.Name))
                .DistinctBy(p => p.Folder, PathComparer).Take(20).ToArray();
        }
        catch (JsonException) { return []; }
    }

    internal void Track(ProjectWorkspace project) =>
        SaveRecent(new[] { new RecentProject(project.Name, project.Root, project.Paths.Length, DateTime.UtcNow) }
            .Concat(Recent().Where(p => !PathComparer.Equals(p.Folder, project.Root))).Take(20).ToArray());

    internal void Forget(RecentProject project) =>
        SaveRecent(Recent().Where(p => !PathComparer.Equals(p.Folder, project.Folder)).ToArray());

    private void SaveRecent(RecentProject[] saved)
    {
        Directory.CreateDirectory(DataDirectory);
        string temp = RecentPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(saved));
            File.Move(temp, RecentPath, overwrite: true);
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
             .. FrameExtractorService.InputOptions(video), "-i", video.FilePath, "-map", $"0:{video.StreamIndex}", "-vf",
             "scale=280:158:force_original_aspect_ratio=decrease", "-frames:v", "1", "-q:v", "3", "cover.jpg"], ct)
            .ConfigureAwait(false);
        var file = Path.Combine(temp.Folder, "cover.jpg");
        var cover = File.Exists(file) ? await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false) : null;
        return new(video.FilePath, false, VideoInfo.Timecode(video.DurationMs).Split('.')[0], cover);
    }

    internal static byte[] RasterIfNeeded(string name, byte[] bytes) =>
        Path.GetExtension(name).Equals(".svg", StringComparison.OrdinalIgnoreCase) ? SvgFrame.Rasterize(bytes) : bytes;

    internal static async Task<byte[]> LoadImageAsync(string path, int maxSide, CancellationToken ct) =>
        (await ReadImageAsync(path, maxSide, ct).ConfigureAwait(false)).Bytes;

    internal static async Task<ImagePreview> ReadImageAsync(string path, int maxSide, CancellationToken ct)
    {
        if (new FileInfo(path).Length > 48_000_000) throw new ArgumentException("参考图过大，请使用小于 48 MB 的图片。");
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var bitmap = FrameProcessor.Decode(RasterIfNeeded(path, bytes));
            double factor = Math.Min(1, maxSide / (double)Math.Max(bitmap.Width, bitmap.Height));
            if (factor == 1) return new ImagePreview(FrameProcessor.Png(bitmap), bitmap.Width, bitmap.Height);
            using var scaled = bitmap.Resize(new SKImageInfo(Math.Max(1, (int)Math.Round(bitmap.Width * factor)),
                Math.Max(1, (int)Math.Round(bitmap.Height * factor)), SKColorType.Rgba8888, SKAlphaType.Unpremul),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            return new ImagePreview(FrameProcessor.Png(scaled), bitmap.Width, bitmap.Height);
        }, ct).ConfigureAwait(false);
    }
}
