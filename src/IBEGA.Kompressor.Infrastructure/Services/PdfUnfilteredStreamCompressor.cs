using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Recomprime streams de un PDF: abre object streams, aplica Flate a streams
/// sin filtro y vuelve a codificar JPEG (DCTDecode y fotos en Flate).
/// </summary>
internal static class PdfUnfilteredStreamCompressor
{
    private static readonly byte[] ObjToken = "obj"u8.ToArray();
    private static readonly byte[] EndObjToken = "endobj"u8.ToArray();
    private static readonly byte[] StreamToken = "stream"u8.ToArray();
    private static readonly byte[] EndStreamToken = "endstream"u8.ToArray();

    public static Task<bool> TryWrite(string inputPath, string outputPath, CancellationToken cancellationToken)
        => TryWrite(inputPath, outputPath, quality: 55, jpegRecompress: null, cancellationToken);

    public static async Task<bool> TryWrite(
        string inputPath,
        string outputPath,
        int quality,
        Func<byte[], int, CancellationToken, Task<byte[]?>>? jpegRecompress,
        CancellationToken cancellationToken)
    {
        try
        {
            var source = File.ReadAllBytes(inputPath);
            if (source.Length < 8 || source[0] != (byte)'%' || source[1] != (byte)'P')
            {
                return false;
            }

            if (!TryGetRootReference(source, out var rootObjectNumber))
            {
                return false;
            }

            var rawObjects = new SortedDictionary<int, byte[]>();
            var cursor = 0;
            while (TryFindNextObject(source, cursor, out var objectNumber, out var objStart, out var objEnd))
            {
                cancellationToken.ThrowIfCancellationRequested();
                rawObjects[objectNumber] = source.AsSpan(objStart, objEnd - objStart).ToArray();
                cursor = objEnd;
            }

            rawObjects = ExpandObjectStreams(rawObjects);

            var objects = new SortedDictionary<int, byte[]>();
            foreach (var (number, original) in rawObjects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                objects[number] = await RecompressObjectAsync(
                        original,
                        rawObjects,
                        quality,
                        jpegRecompress,
                        cancellationToken)
                    .ConfigureAwait(false);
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

    private static async Task<byte[]> RecompressObjectAsync(
        byte[] original,
        IReadOnlyDictionary<int, byte[]> objects,
        int quality,
        Func<byte[], int, CancellationToken, Task<byte[]?>>? jpegRecompress,
        CancellationToken cancellationToken)
    {
        if (TryRecompressUnfiltered(original, objects, out var flate))
        {
            return flate;
        }

        if (jpegRecompress != null)
        {
            var jpeg = await TryRecompressDctAsync(original, objects, quality, jpegRecompress, cancellationToken)
                .ConfigureAwait(false);
            if (jpeg != null)
            {
                return jpeg;
            }

            if (quality <= 60)
            {
                var fromFlate = await TryRecompressFlateImageAsync(
                        original,
                        objects,
                        quality,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (fromFlate != null)
                {
                    return fromFlate;
                }
            }
        }

        return original;
    }

    private static bool TryRecompressUnfiltered(
        ReadOnlySpan<byte> original,
        IReadOnlyDictionary<int, byte[]> objects,
        out byte[] recompressed)
    {
        recompressed = [];
        if (!TryGetStreamPayload(original, objects, out var dict, out var raw))
        {
            return false;
        }

        if (Contains(dict, "/Filter"u8))
        {
            return false;
        }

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
        header = header.Replace(">>", "/Filter /FlateDecode >>", StringComparison.Ordinal);
        recompressed = BuildStreamObject(header, compressed);
        return true;
    }

    private static async Task<byte[]?> TryRecompressDctAsync(
        byte[] original,
        IReadOnlyDictionary<int, byte[]> objects,
        int quality,
        Func<byte[], int, CancellationToken, Task<byte[]?>> jpegRecompress,
        CancellationToken cancellationToken)
    {
        if (!TryGetStreamPayload(original, objects, out var dict, out var raw))
        {
            return null;
        }

        if (!Contains(dict, "/DCTDecode"u8))
        {
            return null;
        }

        var header = Encoding.ASCII.GetString(dict);
        foreach (var attempt in QualityAttempts(quality))
        {
            var recompressedJpeg = await jpegRecompress(raw, attempt, cancellationToken).ConfigureAwait(false);
            if (recompressedJpeg != null && recompressedJpeg.Length < raw.Length)
            {
                return BuildStreamObject(ReplaceLength(header, recompressedJpeg.Length), recompressedJpeg);
            }
        }

        return null;
    }

    private static async Task<byte[]?> TryRecompressFlateImageAsync(
        byte[] original,
        IReadOnlyDictionary<int, byte[]> objects,
        int quality,
        CancellationToken cancellationToken)
    {
        if (!TryGetStreamPayload(original, objects, out var dict, out var raw))
        {
            return null;
        }

        if (!Contains(dict, "/Subtype"u8) || !Contains(dict, "/Image"u8) || !Contains(dict, "/FlateDecode"u8))
        {
            return null;
        }

        if (Contains(dict, "/DecodeParms"u8) || Contains(dict, "/Predictor"u8))
        {
            return null;
        }

        var header = Encoding.ASCII.GetString(dict);
        if (!TryGetIntEntry(header, "/Width", out var width) || !TryGetIntEntry(header, "/Height", out var height))
        {
            return null;
        }

        if (!TryGetIntEntry(header, "/BitsPerComponent", out var bits) || bits != 8)
        {
            return null;
        }

        var components = header.Contains("/DeviceGray", StringComparison.Ordinal) ? 1
            : header.Contains("/DeviceRGB", StringComparison.Ordinal) ? 3
            : 0;
        if (components == 0)
        {
            return null;
        }

        byte[] pixels;
        try
        {
            using var input = new MemoryStream(raw);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var inflated = new MemoryStream();
            zlib.CopyTo(inflated);
            pixels = inflated.ToArray();
        }
        catch
        {
            return null;
        }

        if (pixels.Length != width * height * components)
        {
            return null;
        }

        var bgra = new byte[width * height * 4];
        if (components == 1)
        {
            for (var i = 0; i < pixels.Length; i++)
            {
                var value = pixels[i];
                var o = i * 4;
                bgra[o] = value;
                bgra[o + 1] = value;
                bgra[o + 2] = value;
                bgra[o + 3] = 255;
            }
        }
        else
        {
            for (var i = 0; i < width * height; i++)
            {
                var s = i * 3;
                var o = i * 4;
                bgra[o] = pixels[s + 2];
                bgra[o + 1] = pixels[s + 1];
                bgra[o + 2] = pixels[s];
                bgra[o + 3] = 255;
            }
        }

        var attempt = Math.Min(quality, 40);
        var jpeg = await WinRtJpegBytesRecompressor.EncodeBgraAsync(bgra, width, height, attempt, cancellationToken)
            .ConfigureAwait(false);
        if (jpeg == null || jpeg.Length >= raw.Length)
        {
            return null;
        }

        header = header.Replace("/FlateDecode", "/DCTDecode", StringComparison.Ordinal);
        return BuildStreamObject(ReplaceLength(header, jpeg.Length), jpeg);
    }

    private static IEnumerable<int> QualityAttempts(int quality)
    {
        yield return Math.Clamp(quality, 1, 100);
        if (quality > 40)
        {
            yield return 40;
        }

        if (quality > 22)
        {
            yield return 22;
        }
    }

    private static bool TryGetStreamPayload(
        ReadOnlySpan<byte> original,
        IReadOnlyDictionary<int, byte[]> objects,
        out ReadOnlySpan<byte> dict,
        out byte[] raw)
    {
        dict = [];
        raw = [];
        var streamKeyword = IndexOf(original, StreamToken, 0);
        if (streamKeyword < 0)
        {
            return false;
        }

        dict = original[..streamKeyword];
        if (!Contains(dict, "/Length"u8) || !TryResolveLength(dict, objects, out var length) || length <= 0)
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

        raw = original.Slice(streamDataStart, length).ToArray();
        return true;
    }

    private static byte[] BuildStreamObject(string header, byte[] payload)
    {
        using var output = new MemoryStream();
        output.Write(Encoding.ASCII.GetBytes(header.TrimEnd() + "\nstream\n"));
        output.Write(payload);
        output.Write("\nendstream\nendobj\n"u8);
        return output.ToArray();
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
                var end = FindObjectEnd(source, idx, headerStart);
                if (end < 0)
                {
                    return false;
                }

                objectNumber = number;
                objStart = headerStart;
                objEnd = end;
                return true;
            }

            idx = IndexOf(source, ObjToken, idx + 1);
        }

        return false;
    }

    private static int FindObjectEnd(byte[] source, int objKeyword, int headerStart)
    {
        var streamAt = IndexOf(source, StreamToken, objKeyword);
        var directEnd = IndexOf(source, EndObjToken, objKeyword + ObjToken.Length);
        if (streamAt >= 0 && (directEnd < 0 || streamAt < directEnd))
        {
            var dict = source.AsSpan(headerStart, streamAt - headerStart);
            if (TryGetDirectLength(dict, out var length) && length > 0)
            {
                var dataStart = SkipStreamNewline(source, streamAt + StreamToken.Length);
                var afterPayload = dataStart + length;
                if (afterPayload <= source.Length)
                {
                    var end = IndexOf(source, EndObjToken, afterPayload);
                    if (end >= 0)
                    {
                        return end + EndObjToken.Length;
                    }
                }
            }
        }

        return directEnd < 0 ? -1 : directEnd + EndObjToken.Length;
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
        root = 0;
        var marker = "/Root"u8.ToArray();
        var at = 0;
        var found = false;
        while (true)
        {
            var idx = IndexOf(source, marker, at);
            if (idx < 0)
            {
                break;
            }

            var slice = Encoding.ASCII.GetString(source, idx, Math.Min(40, source.Length - idx));
            var rest = slice["/Root".Length..].TrimStart();
            var token = rest.Split([' ', '\r', '\n', '/'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (int.TryParse(token, out var number))
            {
                root = number;
                found = true;
            }

            at = idx + marker.Length;
        }

        return found;
    }

    private static bool TryResolveLength(
        ReadOnlySpan<byte> dict,
        IReadOnlyDictionary<int, byte[]> objects,
        out int length)
    {
        if (TryGetDirectLength(dict, out length))
        {
            return true;
        }

        var text = Encoding.ASCII.GetString(dict);
        var at = text.IndexOf("/Length", StringComparison.Ordinal);
        if (at < 0)
        {
            return false;
        }

        var rest = text[(at + "/Length".Length)..].TrimStart();
        var parts = rest.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || parts[1] != "0" || !parts[2].StartsWith("R", StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(parts[0], out var objectNumber) || !objects.TryGetValue(objectNumber, out var body))
        {
            return false;
        }

        return TryReadIntegerObject(body, out length);
    }

    private static bool TryReadIntegerObject(byte[] body, out int value)
    {
        value = 0;
        var text = Encoding.ASCII.GetString(body);
        var obj = text.IndexOf("obj", StringComparison.Ordinal);
        if (obj < 0)
        {
            return false;
        }

        var rest = text[(obj + 3)..];
        var end = rest.IndexOf("endobj", StringComparison.Ordinal);
        if (end >= 0)
        {
            rest = rest[..end];
        }

        var token = rest.Trim().Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return int.TryParse(token, out value);
    }

    private static bool TryGetIntEntry(string dict, string key, out int value)
    {
        value = 0;
        var at = 0;
        while (at < dict.Length)
        {
            var found = dict.IndexOf(key, at, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            var after = found + key.Length;
            if (after < dict.Length && char.IsLetter(dict[after]))
            {
                at = after;
                continue;
            }

            var rest = dict[after..].TrimStart();
            var token = rest.Split([' ', '\r', '\n', '/', '>'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return int.TryParse(token, out value);
        }

        return false;
    }

    private static SortedDictionary<int, byte[]> ExpandObjectStreams(SortedDictionary<int, byte[]> objects)
    {
        var expanded = new SortedDictionary<int, byte[]>(objects);
        foreach (var (number, original) in objects)
        {
            if (!TryExpandObjectStream(original, objects, out var children))
            {
                continue;
            }

            foreach (var (childNumber, childBody) in children)
            {
                if (!expanded.ContainsKey(childNumber))
                {
                    expanded[childNumber] = childBody;
                }
            }

            expanded.Remove(number);
        }

        return expanded;
    }

    private static bool TryExpandObjectStream(
        byte[] original,
        IReadOnlyDictionary<int, byte[]> objects,
        out List<(int Number, byte[] Body)> children)
    {
        children = [];
        if (!TryGetStreamPayload(original, objects, out var dict, out var raw))
        {
            return false;
        }

        if (!Contains(dict, "/ObjStm"u8))
        {
            return false;
        }

        var header = Encoding.ASCII.GetString(dict);
        if (!TryGetIntEntry(header, "/N", out var count) || count <= 0 || count > 200_000)
        {
            return false;
        }

        if (!TryGetIntEntry(header, "/First", out var first) || first < 0)
        {
            return false;
        }

        var inflated = raw;
        if (Contains(dict, "/FlateDecode"u8) && !TryInflate(raw, out inflated))
        {
            return false;
        }

        if (first > inflated.Length)
        {
            return false;
        }

        var index = Encoding.ASCII.GetString(inflated, 0, first)
            .Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (index.Length < count * 2)
        {
            return false;
        }

        var entries = new (int Number, int Offset)[count];
        for (var i = 0; i < count; i++)
        {
            if (!int.TryParse(index[i * 2], out var childNumber)
                || !int.TryParse(index[(i * 2) + 1], out var offset))
            {
                return false;
            }

            entries[i] = (childNumber, offset);
        }

        var order = entries
            .Select((entry, position) => (entry.Number, entry.Offset, Position: position))
            .OrderBy(entry => entry.Offset)
            .ToArray();
        var bodies = new byte[count][];
        for (var i = 0; i < order.Length; i++)
        {
            var start = first + order[i].Offset;
            var end = i + 1 < order.Length ? first + order[i + 1].Offset : inflated.Length;
            if (start < first || end > inflated.Length || end < start)
            {
                return false;
            }

            bodies[order[i].Position] = inflated[start..end];
        }

        for (var i = 0; i < count; i++)
        {
            var body = bodies[i];
            if (body == null || entries[i].Number <= 0)
            {
                return false;
            }

            using var wrapped = new MemoryStream();
            wrapped.Write(Encoding.ASCII.GetBytes($"{entries[i].Number} 0 obj\n"));
            wrapped.Write(body);
            if (body.Length == 0 || body[^1] != (byte)'\n')
            {
                wrapped.Write("\n"u8);
            }

            wrapped.Write("endobj\n"u8);
            children.Add((entries[i].Number, wrapped.ToArray()));
        }

        return children.Count == count;
    }

    private static bool TryInflate(byte[] raw, out byte[] inflated)
    {
        try
        {
            using var input = new MemoryStream(raw);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            inflated = output.ToArray();
            return inflated.Length > 0;
        }
        catch
        {
            inflated = [];
            return false;
        }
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
        var parts = rest.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !int.TryParse(parts[0], out length))
        {
            return false;
        }

        return parts.Length < 3 || parts[1] != "0" || !parts[2].StartsWith('R');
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
        var after = valueEnd;
        while (after < dict.Length && char.IsWhiteSpace(dict[after])) after++;
        if (after < dict.Length && dict[after] == '0')
        {
            var reference = after + 1;
            while (reference < dict.Length && char.IsWhiteSpace(dict[reference])) reference++;
            if (reference < dict.Length && dict[reference] == 'R')
            {
                valueEnd = reference + 1;
            }
        }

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
