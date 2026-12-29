using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using SkiaSharp;
using Svg.Skia;

namespace Framora.Services;

/// <summary>仅处理本地静态形状。拒绝外部引用、脚本、嵌入文档、样式表和动态内容。</summary>
internal static class SvgFrame
{
    private static readonly HashSet<string> Shapes = new(StringComparer.Ordinal)
    {
        "svg", "title", "desc", "g", "defs", "path", "rect", "ellipse", "circle", "polygon", "polyline", "line",
        "linearGradient", "radialGradient", "stop", "clipPath", "text", "tspan"
    };

    internal static byte[] Rasterize(byte[] buffer)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16_000_000,
                IgnoreComments = true, IgnoreProcessingInstructions = true
            };
            using var reader = XmlReader.Create(new MemoryStream(buffer, writable: false), settings);
            var doc = XDocument.Load(reader);
            var root = doc.Root;
            if (root?.Name.LocalName != "svg") throw new InvalidDataException("未找到 SVG 根元素。");
            int elements = 0;
            foreach (var element in root.DescendantsAndSelf())
            {
                if (++elements > 100000 || element.Ancestors().Take(65).Count() > 64 ||
                    !Shapes.Contains(element.Name.LocalName) ||
                    element.Name.NamespaceName is not ("" or "http://www.w3.org/2000/svg"))
                    throw new InvalidDataException("SVG 含不支持的内容。请使用静态形状或先转换成 PNG。");
                foreach (var a in element.Attributes())
                {
                    if (a.IsNamespaceDeclaration) continue;
                    var text = a.Value;
                    var name = a.Name.LocalName.ToLowerInvariant();
                    if (name is "href" or "src" or "base" || name.StartsWith("on", StringComparison.Ordinal) ||
                        text.Contains('@') || text.Contains('\\') || text.Contains("/*", StringComparison.Ordinal) ||
                        text.Contains("://", StringComparison.Ordinal) || text.Contains("data:", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("file:", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("此 SVG 包含链接或动态内容，请改用独立的静态图片。");
                    if (text.Contains("url", StringComparison.OrdinalIgnoreCase) &&
                        !(text.StartsWith("url(#", StringComparison.Ordinal) && text.EndsWith(')') &&
                          text[5..^1].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
                        throw new InvalidDataException("SVG 只支持内部渐变或裁剪引用。");
                }
            }
            using var svg = new SKSvg();
            using var source = new MemoryStream(Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting)));
            var picture = svg.Load(source) ?? throw new InvalidDataException("无法读取 SVG 图形。");
            var bounds = picture.CullRect;
            var width = (int)Math.Ceiling(bounds.Width);
            var height = (int)Math.Ceiling(bounds.Height);
            if (width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width * height > 64_000_000)
                throw new InvalidDataException("SVG 画布尺寸超出范围。");
            using var result = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(result))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Translate(-bounds.Left, -bounds.Top);
                canvas.DrawPicture(picture);
            }
            return FrameProcessor.Png(result);
        }
        catch (Exception e) when (e is XmlException or FormatException or ArgumentException)
        { throw new InvalidDataException("静态 SVG 格式无法读取，请检查文件或先转换为 PNG。", e); }
    }

    // 每个横向同色像素段为一个封闭矩形路径。透明像素不输出，半透明像素保留填充不透明度。
    internal static void Write(byte[] frame, string output, CancellationToken ct)
    {
        using var input = FrameProcessor.Decode(frame);
        var paths = new Dictionary<uint, StringBuilder>();
        var pixels = input.GetPixelSpan();
        int count = 0;
        for (int y = 0; y < input.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            int x = 0;
            while (x < input.Width)
            {
                int i = y * input.RowBytes + x * 4;
                int start = x++;
                if (pixels[i + 3] == 0) continue;
                while (x < input.Width && pixels.Slice(y * input.RowBytes + x * 4, 4).SequenceEqual(pixels.Slice(i, 4))) x++;
                uint rgba = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(pixels[i..]);
                if (!paths.TryGetValue(rgba, out var path)) paths[rgba] = path = new();
                if (++count > 300_000 || paths.Count > 90_000)
                    throw new ArgumentException("SVG 图形过于复杂。请先缩小画布，或使用 PNG 序列。");
                path.Append(CultureInfo.InvariantCulture, $"M{start} {y}h{x - start}v1h-{x - start}Z");
            }
        }
        using var writer = new StreamWriter(output, false, new UTF8Encoding(false));
        writer.WriteLine(FormattableString.Invariant($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{input.Width}\" height=\"{input.Height}\" viewBox=\"0 0 {input.Width} {input.Height}\" shape-rendering=\"crispEdges\">"));
        foreach (var (rgba, path) in paths)
        {
            ct.ThrowIfCancellationRequested();
            var opacity = (rgba & 255) / 255d;
            writer.WriteLine(FormattableString.Invariant($"<path fill=\"#{rgba >> 8:X6}\" fill-opacity=\"{opacity:0.######}\" d=\"{path}\"/>"));
        }
        writer.WriteLine("</svg>");
    }
}
