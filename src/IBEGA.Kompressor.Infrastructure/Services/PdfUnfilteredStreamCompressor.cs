using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Recomprime streams PDF que no tienen /Filter usando Flate (zlib).
/// Solo opera sobre PDF clásicos con xref de tabla; no toca object streams.
/// </summary>
internal static class PdfUnfilteredStreamCompressor
{
    private static readonly byte[] ObjToken = "obj"u8.ToArray();
    private static readonly byte[] EndObjToken = "endobj"u8.ToArray();
    private static readonly byte[] StreamToken = "stream"u8.ToArray();
    private static readonly byte[] EndStreamToken = "endstream"u8.ToArray();

    public static bool TryWrite(string inputPath, string outputPath, CancellationToken cancellationToken)
    {
        try
        {
            var source = File.ReadAllBytes(inputPath);
            if (source.Length < 8 || source[0] != (byte)'%' || source[1] != (byte)'P')
            {
                return false;
            }

            if (Contains(source, "/Type /ObjStm"u8) || Contains(source, "/Type/ObjStm"u8)
                || Contains(source, "/Type /XRef"u8) || Contains(source, "/Type/XRef"u8))
            {
                return false;
            }

            if (!TryGetRootReference(source, out var rootObjectNumber))
            {
                return false;
            }

            var objects = new SortedDictionary<int, byte[]>();
            var cursor = 0;
            while (TryFindNextObject(source, cursor, out var objectNumber, out var objStart, out var objEnd))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var original = source.AsSpan(objStart, objEnd - objStart);
                objects[objectNumber] = TryRecompressObject(original, out var recompressed)
                    ? recompressed
                    : original.ToArray();
                cursor = objEnd;
            }

            if (objects.Count == 0 || !objects.ContainsKey(rootObjectNumber))
            {
                return false;
            }

            WriteClassicPdf(outputPath, objects, rootObjectNumber);
            return File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPath);
            throw;
        }
        catch
        {
            TryDelete(outputPath);
            return false;
        }
    }

    private static bool TryRecompressObject(ReadOnlySpan<byte> original, out byte[] recompressed)
    {
        recompressed = [];
        var streamKeyword = IndexOf(original, StreamToken, 0);
        if (streamKeyword < 0)
        {
            return false;
        }

        var dict = original[..streamKeyword];
        if (Contains(dict, "/Filter"u8) || !Contains(dict, "/Length"u8))
        {
            return false;
        }

        if (TryGetIndirectLength(dict))
        {
            return false;
        }

        if (!TryGetDirectLength(dict, out var length) || length <= 0)
        {
            return false;
        }

        var streamDataStart = SkipStreamNewline(original, streamKeyword + StreamToken.Length);
        if (streamDataStart + length > original.Length)
        {
            return false;
        }

        var endStream = IndexOf(original, EndStreamToken, streamDataStart + length);
        if (endStream < 0)
        {
            return false;
        }

        var raw = original.Slice(streamDataStart, length).ToArray();
        if (raw.Length >= 2 && raw[0] == 0x78 && (raw[1] == 0x01 || raw[1] == 0x9C || raw[1] == 0xDA))
        {
            return false;
        }

        var compressed = Flate(raw);
        if (compressed.Length >= raw.Length)
        {
            return false;
        }

        var header = Encoding.ASCII.GetString(dict);
        header = ReplaceLength(header, compressed.Length);
        if (!header.Contains("/Filter", StringComparison.Ordinal))
        {
            header = header.Replace(">>", "/Filter /FlateDecode >>", StringComparison.Ordinal);
        }

        using var output = new MemoryStream();
        output.Write(Encoding.ASCII.GetBytes(header.TrimEnd() + "\nstream\n"));
        output.Write(compressed);
        output.Write("\nendstream\nendobj\n"u8);
        recompressed = output.ToArray();
        return true;
    }

    private static void WriteClassicPdf(
        string outputPath,
        SortedDictionary<int, byte[]> objects,
        int rootObjectNumber)
    {
        var maxObject = objects.Keys.Max();
        var offsets = new long[maxObject + 1];
        using var stream = File.Create(outputPath);
        stream.Write("%PDF-1.4\n%"u8);
        stream.Write([0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);

        foreach (var (number, body) in objects)
        {
            offsets[number] = stream.Position;
            if (StartsWithObjectHeader(body, number))
            {
                stream.Write(body);
                if (body.Length == 0 || body[^1] != (byte)'\n')
                {
                    stream.Write("\n"u8);
                }
            }
            else
            {
                stream.Write(Encoding.ASCII.GetBytes($"{number} 0 obj\n"));
                stream.Write(body);
                if (body.Length == 0 || body[^1] != (byte)'\n')
                {
                    stream.Write("\n"u8);
                }
            }
        }

        var xrefPos = stream.Position;
        var xref = new StringBuilder();
        xref.Append(CultureInfo.InvariantCulture, $"xref\n0 {maxObject + 1}\n");
        xref.Append("0000000000 65535 f \n");
        for (var i = 1; i <= maxObject; i++)
        {
            if (objects.ContainsKey(i))
            {
                xref.Append(CultureInfo.InvariantCulture, $"{offsets[i]:D10} 00000 n \n");
            }
            else
            {
                xref.Append("0000000000 65535 f \n");
            }
        }

        xref.Append(CultureInfo.InvariantCulture,
            $"trailer\n<< /Size {maxObject + 1} /Root {rootObjectNumber} 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        stream.Write(Encoding.ASCII.GetBytes(xref.ToString()));
    }

    private static bool StartsWithObjectHeader(byte[] body, int number)
    {
        var prefix = Encoding.ASCII.GetBytes($"{number} 0 obj");
        return body.AsSpan().StartsWith(prefix);
    }

    private static bool TryFindNextObject(
        byte[] source,
        int start,
        out int objectNumber,
        out int objStart,
        out int objEnd)
    {
        objectNumber = 0;
        objStart = 0;
        objEnd = 0;
        var idx = IndexOf(source, ObjToken, start);
        while (idx >= 0)
        {
            if (IsObjectKeyword(source, idx)
                && idx >= 2
                && IsObjectToken(source, idx, out var number, out var headerStart))
            {
                var end = IndexOf(source, EndObjToken, idx + ObjToken.Length);
                if (end < 0)
                {
                    return false;
                }

                objectNumber = number;
                objStart = headerStart;
                objEnd = end + EndObjToken.Length;
                return true;
            }

            idx = IndexOf(source, ObjToken, idx + 1);
        }

        return false;
    }

    private static bool IsObjectKeyword(byte[] source, int objIndex)
    {
        if (objIndex > 0 && IsAsciiLetterOrDigit(source[objIndex - 1]))
        {
            return false;
        }

        var after = objIndex + ObjToken.Length;
        return after >= source.Length || !IsAsciiLetterOrDigit(source[after]);
    }

    private static bool IsObjectToken(byte[] source, int objIndex, out int number, out int headerStart)
    {
        number = 0;
        headerStart = 0;
        var i = objIndex - 1;
        while (i >= 0 && IsAsciiWhite(source[i])) i--;
        var genEnd = i;
        while (i >= 0 && source[i] >= (byte)'0' && source[i] <= (byte)'9') i--;
        if (genEnd == i)
        {
            return false;
        }

        while (i >= 0 && IsAsciiWhite(source[i])) i--;
        var numEnd = i;
        while (i >= 0 && source[i] >= (byte)'0' && source[i] <= (byte)'9') i--;
        if (numEnd == i)
        {
            return false;
        }

        var numStart = i + 1;
        if (!int.TryParse(Encoding.ASCII.GetString(source, numStart, numEnd - numStart + 1), out number))
        {
            return false;
        }

        headerStart = numStart;
        return true;
    }

    private static bool TryGetRootReference(byte[] source, out int root)
    {
        root = 1;
        var trailer = IndexOf(source, "trailer"u8.ToArray(), 0);
        if (trailer < 0)
        {
            return true;
        }

        var slice = Encoding.ASCII.GetString(source, trailer, Math.Min(400, source.Length - trailer));
        var marker = "/Root";
        var at = slice.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0)
        {
            return true;
        }

        var rest = slice[(at + marker.Length)..].TrimStart();
        var token = rest.Split(' ', 2)[0];
        return int.TryParse(token, out root);
    }

    private static bool TryGetDirectLength(ReadOnlySpan<byte> dict, out int length)
    {
        length = 0;
        var text = Encoding.ASCII.GetString(dict);
        var marker = "/Length";
        var at = text.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0)
        {
            return false;
        }

        var rest = text[(at + marker.Length)..].TrimStart();
        var token = rest.Split([' ', '\r', '\n', '/', '>'], 2)[0];
        return int.TryParse(token, out length);
    }

    private static bool TryGetIndirectLength(ReadOnlySpan<byte> dict)
    {
        var text = Encoding.ASCII.GetString(dict);
        var at = text.IndexOf("/Length", StringComparison.Ordinal);
        if (at < 0)
        {
            return false;
        }

        var rest = text[(at + 7)..].TrimStart();
        var parts = rest.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 3 && parts[1] == "0" && parts[2].StartsWith('R');
    }

    private static string ReplaceLength(string dict, int newLength)
    {
        var at = dict.IndexOf("/Length", StringComparison.Ordinal);
        if (at < 0)
        {
            return dict;
        }

        var valueStart = at + 7;
        while (valueStart < dict.Length && char.IsWhiteSpace(dict[valueStart])) valueStart++;
        var valueEnd = valueStart;
        while (valueEnd < dict.Length && char.IsDigit(dict[valueEnd])) valueEnd++;
        return dict[..valueStart] + newLength.ToString(CultureInfo.InvariantCulture) + dict[valueEnd..];
    }

    private static int SkipStreamNewline(ReadOnlySpan<byte> original, int pos)
    {
        if (pos < original.Length && original[pos] == (byte)'\r') pos++;
        if (pos < original.Length && original[pos] == (byte)'\n') pos++;
        return pos;
    }

    private static byte[] Flate(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        return output.ToArray();
    }

    private static bool Contains(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
        => IndexOf(haystack, needle, 0) >= 0;

    private static bool Contains(byte[] haystack, ReadOnlySpan<byte> needle)
        => IndexOf(haystack, needle.ToArray(), 0) >= 0;

    private static int IndexOf(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle, int start)
    {
        for (var i = start; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.Slice(i, needle.Length).SequenceEqual(needle))
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int start)
        => IndexOf(haystack.AsSpan(), needle.AsSpan(), start);

    private static bool IsAsciiWhite(byte value)
        => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static bool IsAsciiLetterOrDigit(byte value)
        => value is (>= (byte)'0' and <= (byte)'9')
            or (>= (byte)'A' and <= (byte)'Z')
            or (>= (byte)'a' and <= (byte)'z');

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best-effort
        }
    }
}
