using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace FfMeowpeg.Core.Image;

public enum PngMetadataStripMode
{
    /// <summary>Removes only the EXIF chunk (forced/ignored orientation); text chunks are kept.</summary>
    ExifOnly,

    /// <summary>Removes EXIF and textual chunks ("clear metadata").</summary>
    All
}

/// <summary>
/// Removes EXIF and textual metadata chunks from a committed PNG file. ffmpeg's PNG encoder copies
/// the decoder's EXIF side data into an <c>eXIf</c> chunk even with <c>-map_metadata -1</c>, so the
/// only reliable strip is a chunk-level rewrite after the encode. Structural and colour chunks
/// (<c>pHYs</c>, <c>iCCP</c>, <c>gAMA</c>, ...) are kept so DPI and colour management survive.
/// </summary>
public static class ImageMetadataStripper
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly HashSet<string> TextChunks = new(StringComparer.Ordinal)
    {
        "tEXt",
        "zTXt",
        "iTXt",
    };

    private static readonly Regex SequencePlaceholder = new(
        "%0?\\d*d",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Returns true when at least one metadata chunk was removed.</summary>
    public static bool StripPng(string path, PngMetadataStripMode mode = PngMetadataStripMode.All)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < PngSignature.Length || !bytes.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
        {
            throw new InvalidDataException($"不是 PNG 文件：{path}");
        }

        using var output = new MemoryStream(bytes.Length);
        output.Write(PngSignature);

        var index = PngSignature.Length;
        var removed = false;
        while (index + 12 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(index, 4));
            if (length > int.MaxValue)
            {
                throw new InvalidDataException($"PNG 数据块长度损坏：{path}");
            }

            var total = 12 + (int)length;
            if (index + total > bytes.Length)
            {
                throw new InvalidDataException($"PNG 数据块被截断：{path}");
            }

            var type = Encoding.ASCII.GetString(bytes, index + 4, 4);
            if (type == "eXIf" || (mode == PngMetadataStripMode.All && TextChunks.Contains(type)))
            {
                removed = true;
            }
            else
            {
                output.Write(bytes, index, total);
            }

            index += total;
            if (type == "IEND")
            {
                break;
            }
        }

        if (!removed)
        {
            return false;
        }

        var temporaryPath = path + ".strip";
        File.WriteAllBytes(temporaryPath, output.ToArray());
        File.Move(temporaryPath, path, overwrite: true);
        return true;
    }

    /// <summary>
    /// Strips every frame written by an image2 pattern (frame sequences). Returns the number of files
    /// that were rewritten; zero means no frame matched the pattern.
    /// </summary>
    public static int StripPngSequence(string patternPath, PngMetadataStripMode mode = PngMetadataStripMode.All)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(patternPath);
        if (!SequencePlaceholder.IsMatch(patternPath))
        {
            throw new ArgumentException($"帧序列路径需要 printf 占位符：{patternPath}", nameof(patternPath));
        }

        var directory = Path.GetDirectoryName(patternPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return 0;
        }

        var wildcard = SequencePlaceholder.Replace(Path.GetFileName(patternPath), "*");
        var frames = Directory
            .EnumerateFiles(directory, wildcard, SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var stripped = 0;
        foreach (var frame in frames)
        {
            if (StripPng(frame, mode))
            {
                stripped++;
            }
        }

        return stripped;
    }

    public static IReadOnlyList<string> ReadPngChunkTypes(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < PngSignature.Length || !bytes.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
        {
            throw new InvalidDataException($"不是 PNG 文件：{path}");
        }

        var types = new List<string>();
        var index = PngSignature.Length;
        while (index + 12 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(index, 4));
            if (length > int.MaxValue || index + 12 + (int)length > bytes.Length)
            {
                throw new InvalidDataException($"PNG 数据块被截断：{path}");
            }

            var type = Encoding.ASCII.GetString(bytes, index + 4, 4);
            types.Add(type);
            index += 12 + (int)length;
            if (type == "IEND")
            {
                break;
            }
        }

        return types;
    }
}
