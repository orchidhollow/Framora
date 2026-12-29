using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using SkiaSharp;

namespace Framora.Services;

internal sealed record ImageSequence(string[] Paths, int Fps, int Columns = 1, int Rows = 1, int Count = 0);
internal sealed class SequenceImporter
{
    internal const int MaxEntries = 10000;
    private const int MaxBytes = 48_000_000;

    // 自然排序使 run_2 位于 run_10 之前。用数字串长度比较，避免文件名里的长数字溢出。
    private static int CompareNames(string? first, string? second)
    {
        first ??= "";
        second ??= "";
        int i = 0, j = 0;
        while (i < first.Length && j < second.Length)
        {
            if (char.IsAsciiDigit(first[i]) && char.IsAsciiDigit(second[j]))
            {
                int a = i, b = j;
                while (i < first.Length && char.IsAsciiDigit(first[i])) i++;
                while (j < second.Length && char.IsAsciiDigit(second[j])) j++;
                var x = first.AsSpan(a, i - a).TrimStart('0');
                var y = second.AsSpan(b, j - b).TrimStart('0');
                if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
                int match = x.SequenceCompareTo(y);
                if (match != 0) return match;
                continue;
            }
            var compare = char.ToUpperInvariant(first[i++]).CompareTo(char.ToUpperInvariant(second[j++]));
            if (compare != 0) return compare;
        }
        int length = (first.Length - i).CompareTo(second.Length - j);
        return length == 0 ? string.CompareOrdinal(first, second) : length;
    }

    internal static readonly IComparer<string> Natural = Comparer<string>.Create(CompareNames);
    internal static bool IsZip(string path) => Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    internal static string[] Ordered(IEnumerable<string> paths) =>
        paths.Distinct(MediaCatalog.PathComparer).OrderBy(x => Path.GetFileName(x), Natural).ToArray();

    // 只用同目录 sprite.json 的排版数字，不跟随其中的文件路径。其他图集仍可手动指定网格。
    internal static ImageSequence? ReadSpriteLayout(string image, int width, int height)
    {
        if (!Path.GetFileName(image).Equals("sprite.png", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var manifest = new FileInfo(Path.Combine(Path.GetDirectoryName(image)!, "sprite.json"));
            if (manifest.LinkTarget != null || !manifest.Exists || manifest.Length is < 1 or > 4_000_000) return null;
            using var stream = manifest.OpenRead();
            using var data = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 12 });
            var root = data.RootElement;
            int Read(string name) => root.GetProperty(name).GetInt32();
            int columns = Read("columns"), rows = Read("rows"), fps = Read("fps"), count = Read("frameCount");
            if (root.GetProperty("image").GetString() != "sprite.png" || Read("width") != width || Read("height") != height ||
                columns is < 1 or > 128 || rows is < 1 or > MaxEntries || rows * columns > MaxEntries ||
                width % columns != 0 || height % rows != 0 || fps is < 1 or > 120 || count < 1 || count > columns * rows)
                return null;
            var frames = root.GetProperty("frames");
            if (frames.GetArrayLength() != count) return null;
            int w = width / columns, h = height / rows, i = 0;
            foreach (var frame in frames.EnumerateArray())
            {
                if (frame.GetProperty("x").GetInt32() != (i % columns) * w || frame.GetProperty("y").GetInt32() != i / columns * h
                    || frame.GetProperty("w").GetInt32() != w || frame.GetProperty("h").GetInt32() != h) return null;
                i++;
            }
            return new([image], fps, columns, rows, count);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException
                                  or InvalidOperationException or FormatException) { return null; }
    }

    internal static async Task<string> ComposeAsync(ImageSequence sequence, string destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var paths = Ordered(sequence.Paths);
        if (paths.Length is < 1 or > MaxEntries || sequence.Fps is < 1 or > 120)
            throw new ArgumentException("请选择 1 到 10000 张图片，帧率为 1 到 120。");
        bool zip = paths.Length == 1 && IsZip(paths[0]);
        bool tiles = sequence.Columns != 1 || sequence.Rows != 1;
        if ((tiles && (paths.Length != 1 || zip)) || sequence.Columns is < 1 or > 128 || sequence.Rows is < 1 or > MaxEntries
                || sequence.Columns * sequence.Rows > MaxEntries || sequence.Count < 0 || sequence.Count > sequence.Columns * sequence.Rows)
            throw new ArgumentException("请检查精灵图的行列数和有效帧数。");
        Directory.CreateDirectory(destination);
        using var temp = new ScratchDirectory(destination);
        int width = 0, height = 0, count = 0;
        async Task WriteAsync(SKBitmap image)
        {
            ct.ThrowIfCancellationRequested();
            if (count == 0) { width = image.Width; height = image.Height; }
            if (image.Width != width || image.Height != height)
                throw new ArgumentException($"第 {count + 1} 帧尺寸不一致，序列中的每张图片需要相同画布。");
            var file = Path.Combine(temp.Folder, $"source_{++count:0000}.png");
            await File.WriteAllBytesAsync(file, FrameProcessor.Png(image), ct).ConfigureAwait(false);
        }

        if (zip)
        {
            using var archive = ZipFile.OpenRead(paths[0]);
            var images = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name) && !e.Name.StartsWith('.') &&
                    !e.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal) &&
                    Path.GetExtension(e.Name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".svg")
                .OrderBy(e => e.FullName, Natural).ToArray();
            if (images.Length is < 1 or > MaxEntries || images.Any(x => x.Length is < 1 or > MaxBytes)
                || images.Sum(x => x.Length) > 2_000_000_000L)
                throw new ArgumentException("ZIP 需包含 1 至 10000 张图片，单张不超过 48 MB，总计不超过 2 GB。");
            foreach (var entry in images)
            {
                ct.ThrowIfCancellationRequested();
                // 不使用压缩包里的路径创建文件。只读图片内容，并以新的连续编号编码到临时目录。
                await using var stream = entry.Open();
                var bytes = new byte[(int)entry.Length];
                await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
                if (stream.ReadByte() != -1) throw new InvalidDataException("压缩包内的图片大小不匹配。");
                using var bitmap = FrameProcessor.Decode(MediaCatalog.RasterIfNeeded(entry.Name, bytes));
                await WriteAsync(bitmap).ConfigureAwait(false);
            }
        }
        else foreach (string path in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (!MediaCatalog.IsImage(path) || new FileInfo(path).Length > MaxBytes)
                throw new ArgumentException("请选择 48 MB 以内的静态图片或单个 ZIP。");
            using var frame = FrameProcessor.Decode(MediaCatalog.RasterIfNeeded(path, await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false)));
            if (!tiles) { await WriteAsync(frame).ConfigureAwait(false); continue; }
            if (frame.Width % sequence.Columns != 0 || frame.Height % sequence.Rows != 0)
                throw new ArgumentException("图片尺寸不能均分，请检查精灵图行列数。");
            int w = frame.Width / sequence.Columns, h = frame.Height / sequence.Rows;
            int frames = sequence.Count == 0 ? sequence.Rows * sequence.Columns : sequence.Count;
            for (int i = 0; i < frames; ++i)
            {
                using var cell = new SKBitmap();
                if (!frame.ExtractSubset(cell, SKRectI.Create(i % sequence.Columns * w, i / sequence.Columns * h, w, h)))
                    throw new InvalidDataException("无法拆分精灵图。");
                await WriteAsync(cell).ConfigureAwait(false);
            }
        }

        ct.ThrowIfCancellationRequested();
        await LocalProcess.RunAsync(FFmpegService.Find().Encoder, temp.Folder,
            ["-nostdin", "-v", "error", "-n", "-framerate", sequence.Fps.ToString(CultureInfo.InvariantCulture),
             "-start_number", "1", "-i", "source_%04d.png", "-an", "-c:v", "png", "-pix_fmt", "rgba",
             "-compression_level", "4", "-movflags", "+faststart", "result.mov"], ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var stem = new string(Path.GetFileNameWithoutExtension(paths[0]).Where(c => char.IsLetterOrDigit(c) || c is '-' or '_')
            .Take(32).ToArray());
        string target = Path.Combine(destination, $"序列_{stem}_{Guid.NewGuid().ToString("N")[..6]}.mov");
        File.Move(Path.Combine(temp.Folder, "result.mov"), target);
        return target;
    }
}
