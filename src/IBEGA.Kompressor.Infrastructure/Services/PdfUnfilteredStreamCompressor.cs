using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Recomprime streams de un PDF: reempaqueta object streams, aplica Flate a
/// streams sin filtro y vuelve a codificar JPEG (DCTDecode y fotos en Flate).
/// Conserva el trailer y la generación de cada objeto. Si el PDF está cifrado
/// o un flujo inflado supera el tope, no reescribe: el servicio copia el original.
/// </summary>
internal static class PdfUnfilteredStreamCompressor
{
    private static readonly byte[] ObjToken = "obj"u8.ToArray();
    private static readonly byte[] EndObjToken = "endobj"u8.ToArray();
    private static readonly byte[] StreamToken = "stream"u8.ToArray();
    private static readonly byte[] EndStreamToken = "endstream"u8.ToArray();

    /// <summary>Tope de un solo flujo inflado. Por encima se considera una bomba.</summary>
    internal const int MaxDecompressedStreamBytes = 64 * 1024 * 1024;

    /// <summary>Tope acumulado de bytes inflados en un intento de reescritura.</summary>
    internal const long MaxDecompressedTotalBytes = 256L * 1024 * 1024;

    private static readonly AsyncLocal<InflateBudget?> ActiveInflateBudget = new();

    internal readonly record struct PdfRewriteResult(bool WroteSmallerFile, bool PassThroughOriginal)
    {
        public static PdfRewriteResult Smaller() => new(true, false);

        public static PdfRewriteResult PassThrough() => new(false, true);

        public static PdfRewriteResult NoGain() => new(false, false);
    }

    private sealed class InflateBudget
    {
        public long Total { get; private set; }

        public void Account(int count) => Total += count;
    }

    private sealed class PdfDecompressionLimitException : Exception;

    public static Task<PdfRewriteResult> TryWrite(string inputPath, string outputPath, CancellationToken cancellationToken)
        => TryWrite(inputPath, outputPath, quality: 55, jpegRecompress: null, cancellationToken);

    public static async Task<PdfRewriteResult> TryWrite(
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
                return PdfRewriteResult.NoGain();
            }

            if (!PdfDocumentStructure.TryRead(source, out var trailer))
            {
                return PdfRewriteResult.NoGain();
            }

            // Sin la clave no se pueden reescribir streams cifrados. Copiar el
            // original evita un PDF que conserva /Encrypt pero con bytes distintos.
            if (trailer.HasEncrypt)
            {
                return PdfRewriteResult.PassThrough();
            }

            if (!trailer.TryGetReference("/Root", out var rootObjectNumber, out _))
            {
                return PdfRewriteResult.NoGain();
            }

            var rawObjects = new SortedDictionary<int, byte[]>();
            var cursor = 0;
            while (TryFindNextObject(
                       source,
                       cursor,
                       rawObjects,
                       out var objectNumber,
                       out var objStart,
                       out var objEnd,
                       out var unsafeStream))
            {
                if (unsafeStream)
                {
                    return PdfRewriteResult.NoGain();
                }

                cancellationToken.ThrowIfCancellationRequested();
                rawObjects[objectNumber] = source.AsSpan(objStart, objEnd - objStart).ToArray();
                cursor = objEnd;
            }

            if (rawObjects.Count == 0 || !rawObjects.ContainsKey(rootObjectNumber))
            {
                return PdfRewriteResult.NoGain();
            }

            var attempts = QualityAttempts(quality).ToArray();
            for (var attemptIndex = 0; attemptIndex < attempts.Length; attemptIndex++)
            {
                var candidate = await RenderSmallerCandidateAsync(
                        rawObjects,
                        rootObjectNumber,
                        trailer,
                        attempts[attemptIndex],
                        descend: attemptIndex == 0,
                        jpegRecompress,
                        source.Length,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (candidate == null)
                {
                    continue;
                }

                await File.WriteAllBytesAsync(outputPath, candidate, cancellationToken).ConfigureAwait(false);
                return PdfRewriteResult.Smaller();
            }

            TryDelete(outputPath);
            return PdfRewriteResult.NoGain();
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPath);
            throw;
        }
        catch (PdfDecompressionLimitException)
        {
            TryDelete(outputPath);
            return PdfRewriteResult.PassThrough();
        }
        catch
        {
            TryDelete(outputPath);
            return PdfRewriteResult.NoGain();
        }
    }

    private static async Task<byte[]?> RenderSmallerCandidateAsync(
        SortedDictionary<int, byte[]> rawObjects,
        int rootObjectNumber,
        PdfDocumentStructure.Trailer trailer,
        int quality,
        bool descend,
        Func<byte[], int, CancellationToken, Task<byte[]?>>? jpegRecompress,
        int originalSize,
        CancellationToken cancellationToken)
    {
        byte[]? best = null;
        foreach (var expand in new[] { false, true })
        {
            byte[]? rendered;
            try
            {
                rendered = await RenderAsync(
                        rawObjects,
                        rootObjectNumber,
                        trailer,
                        expand,
                        quality,
                        descend,
                        jpegRecompress,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not PdfDecompressionLimitException)
            {
                continue;
            }

            if (rendered == null || rendered.Length == 0 || rendered.Length >= originalSize)
            {
                continue;
            }

            if (!PdfDocumentStructure.TryValidate(rendered, out _))
            {
                continue;
            }

            if (best == null || rendered.Length < best.Length)
            {
                best = rendered;
            }
        }

        return best;
    }

    private static async Task<byte[]?> RenderAsync(
        SortedDictionary<int, byte[]> rawObjects,
        int rootObjectNumber,
        PdfDocumentStructure.Trailer trailer,
        bool expand,
        int quality,
        bool descend,
        Func<byte[], int, CancellationToken, Task<byte[]?>>? jpegRecompress,
        CancellationToken cancellationToken)
    {
        var previousBudget = ActiveInflateBudget.Value;
        ActiveInflateBudget.Value = new InflateBudget();
        try
        {
            return await RenderWithBudgetAsync(
                    rawObjects,
                    rootObjectNumber,
                    trailer,
                    expand,
                    quality,
                    descend,
                    jpegRecompress,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            ActiveInflateBudget.Value = previousBudget;
        }
    }

    private static async Task<byte[]?> RenderWithBudgetAsync(
        SortedDictionary<int, byte[]> rawObjects,
        int rootObjectNumber,
        PdfDocumentStructure.Trailer trailer,
        bool expand,
        int quality,
        bool descend,
        Func<byte[], int, CancellationToken, Task<byte[]?>>? jpegRecompress,
        CancellationToken cancellationToken)
    {
        var sourceObjects = expand ? ExpandObjectStreams(rawObjects) : rawObjects;
        if (sourceObjects.Count == 0 || !sourceObjects.ContainsKey(rootObjectNumber))
        {
            return null;
        }

        var objects = new SortedDictionary<int, byte[]>();
        foreach (var (number, original) in sourceObjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            objects[number] = await RecompressObjectAsync(
                    original,
                    sourceObjects,
                    quality,
                    jpegRecompress,
                    cancellationToken,
                    descend)
                .ConfigureAwait(false);
        }

        if (!objects.ContainsKey(rootObjectNumber))
        {
            return null;
        }

        return RenderPdf(objects, rootObjectNumber, trailer);
    }

    private static async Task<byte[]> RecompressObjectAsync(
        byte[] original,
        IReadOnlyDictionary<int, byte[]> objects,
        int quality,
        Func<byte[], int, CancellationToken, Task<byte[]?>>? jpegRecompress,
        CancellationToken cancellationToken,
        bool descend = true,
        bool repackObjectStreams = true)
    {
        if (TryRecompressUnfiltered(original, objects, out var flate))
        {
            return flate;
        }

        if (jpegRecompress != null)
        {
            var jpeg = await TryRecompressDctAsync(
                    original,
                    objects,
                    quality,
                    descend,
                    jpegRecompress,
                    cancellationToken)
                .ConfigureAwait(false);
            if (jpeg != null)
            {
                return jpeg;
            }

            if (AllowsFlatePhotoToJpeg(quality))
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

        if (repackObjectStreams)
        {
            var packed = await TryRepackObjectStreamAsync(
                    original,
                    objects,
                    quality,
                    descend,
                    jpegRecompress,
                    cancellationToken)
                .ConfigureAwait(false);
            if (packed != null)
            {
                return packed;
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
        header = InsertFlateFilter(header);
        recompressed = BuildStreamObject(header, compressed);
        return true;
    }

    private static async Task<byte[]?> TryRecompressDctAsync(
        byte[] original,
        IReadOnlyDictionary<int, byte[]> objects,
        int quality,
        bool descend,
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
        var attempts = descend ? LossyJpegQualities(quality) : LossyJpegQualities(quality).Take(1);
        foreach (var attempt in attempts)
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
        if (SkipsLossyImage(header))
        {
            return null;
        }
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

        if (!TryInflate(raw, out var pixels))
        {
            return null;
        }

        if (pixels.Length != width * height * components)
        {
            return null;
        }

        if (!LooksLikePhotograph(pixels, components))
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

        var jpeg = await WinRtJpegBytesRecompressor.EncodeBgraAsync(bgra, width, height, Math.Clamp(quality, 1, 100), cancellationToken)
            .ConfigureAwait(false);
        if (jpeg == null || jpeg.Length >= raw.Length)
        {
            return null;
        }

        header = header.Replace("/FlateDecode", "/DCTDecode", StringComparison.Ordinal);
        if (components == 1)
        {
            // El JPEG de WinRT sale en tres canales. Dejar /DeviceGray
            // haría que el visor leyera mal la imagen.
            header = ReplacePdfName(header, "/DeviceGray", "/DeviceRGB");
        }

        return BuildStreamObject(ReplaceLength(header, jpeg.Length), jpeg);
    }

    /// <summary>
    /// Una pasada por calidad pedida. Rápida, Equilibrada y Máxima no
    /// vuelven a renderizar el PDF a 40 y a 22.
    /// </summary>
    private static IEnumerable<int> QualityAttempts(int quality)
    {
        yield return Math.Clamp(quality, 1, 100);
    }

    /// <summary>
    /// Calidades JPEG con pérdida. Rápida no recodifica. Equilibrada no
    /// baja de 80. Máxima usa la calidad pedida, que ya es baja.
    /// </summary>
    internal static int[] LossyJpegQualities(int quality)
    {
        if (quality >= 80)
        {
            return [];
        }

        if (quality > 25)
        {
            return [Math.Max(quality, 80)];
        }

        return [Math.Clamp(quality, 1, 100)];
    }

    internal static bool AllowsFlatePhotoToJpeg(int quality) => quality <= 25;

    internal static bool LooksLikePhotograph(ReadOnlySpan<byte> pixels, int components)
    {
        if (components is not (1 or 3) || pixels.Length < components)
        {
            return false;
        }

        var count = pixels.Length / components;
        var step = Math.Max(1, count / 4096);
        var histogram = new int[256];
        var colors = new HashSet<int>();
        var samples = 0;
        for (var pixel = 0; pixel < count; pixel += step)
        {
            var offset = pixel * components;
            int luminance;
            int key;
            if (components == 1)
            {
                luminance = pixels[offset];
                key = luminance;
            }
            else
            {
                luminance = (pixels[offset] + pixels[offset + 1] + pixels[offset + 2]) / 3;
                key = (pixels[offset] << 16) | (pixels[offset + 1] << 8) | pixels[offset + 2];
            }

            histogram[luminance]++;
            samples++;
            if (colors.Count < 4096)
            {
                colors.Add(key);
            }
        }

        if (samples == 0)
        {
            return false;
        }

        double entropy = 0;
        for (var bin = 0; bin < histogram.Length; bin++)
        {
            if (histogram[bin] == 0)
            {
                continue;
            }

            var probability = histogram[bin] / (double)samples;
            entropy -= probability * Math.Log2(probability);
        }

        // Una foto reparte muchos tonos (cerca de 6-8 bits). Un diagrama
        // o una captura se queda en pocos colores y poca entropía.
        return entropy >= 6.0 && colors.Count >= 64;
    }

    private static bool SkipsLossyImage(string header)
        => PdfSyntax.ContainsName(header, "/DeviceCMYK")
            || PdfSyntax.ContainsName(header, "/Indexed")
            || PdfSyntax.ContainsName(header, "/Decode")
            || PdfSyntax.ContainsName(header, "/SMask")
            || PdfSyntax.ContainsName(header, "/Mask")
            || PdfSyntax.ContainsName(header, "/JBIG2Decode")
            || PdfSyntax.ContainsName(header, "/CCITTFaxDecode");

    private static string ReplacePdfName(string text, string name, string replacement)
    {
        var index = 0;
        while (index < text.Length)
        {
            var found = text.IndexOf(name, index, StringComparison.Ordinal);
            if (found < 0)
            {
                return text;
            }

            var after = found + name.Length;
            if (after >= text.Length || !char.IsLetterOrDigit(text[after]))
            {
                return text[..found] + replacement + text[after..];
            }

            index = after;
        }

        return text;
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

    private static byte[]? RenderPdf(
        SortedDictionary<int, byte[]> objects,
        int rootObjectNumber,
        PdfDocumentStructure.Trailer trailer)
    {
        using var stream = new MemoryStream();
        if (!WriteClassicPdf(stream, objects, rootObjectNumber, trailer))
        {
            return null;
        }

        return stream.ToArray();
    }

    private static bool WriteClassicPdf(
        Stream stream,
        SortedDictionary<int, byte[]> objects,
        int rootObjectNumber,
        PdfDocumentStructure.Trailer trailer)
    {
        var maxObject = objects.Keys.Max();
        var offsets = new long[maxObject + 1];
        var generations = new int[maxObject + 1];
        stream.Write(Encoding.ASCII.GetBytes($"%PDF-{trailer.Version}\n%"));
        stream.Write([0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);

        foreach (var (number, body) in objects)
        {
            offsets[number] = stream.Position;
            if (TryReadObjectHeader(body, number, out var generation))
            {
                if (generation > 65535)
                {
                    return false;
                }

                generations[number] = generation;
                stream.Write(body);
            }
            else
            {
                stream.Write(Encoding.ASCII.GetBytes($"{number} 0 obj\n"));
                stream.Write(body);
            }

            if (body.Length == 0 || body[^1] != (byte)'\n')
            {
                stream.Write("\n"u8);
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
                xref.Append(CultureInfo.InvariantCulture, $"{offsets[i]:D10} {generations[i]:D5} n \n");
            }
            else
            {
                xref.Append("0000000000 65535 f \n");
            }
        }

        xref.Append("trailer\n");
        xref.Append(trailer.ToRewrittenDictionary(maxObject + 1, rootObjectNumber, generations[rootObjectNumber]));
        xref.Append(CultureInfo.InvariantCulture, $"\nstartxref\n{xrefPos}\n%%EOF\n");
        stream.Write(Encoding.Latin1.GetBytes(xref.ToString()));
        return true;
    }

    private static bool TryReadObjectHeader(ReadOnlySpan<byte> body, int expectedNumber, out int generation)
    {
        generation = 0;
        var index = 0;
        if (!TryReadAsciiInt(body, ref index, out var number) || number != expectedNumber)
        {
            return false;
        }

        if (!ConsumeWhitespace(body, ref index) || !TryReadAsciiInt(body, ref index, out generation))
        {
            return false;
        }

        if (!ConsumeWhitespace(body, ref index) || index + 3 > body.Length || !body[index..].StartsWith("obj"u8))
        {
            return false;
        }

        var after = index + 3;
        return after >= body.Length || !IsAsciiLetterOrDigit(body[after]);
    }

    private static bool TryReadAsciiInt(ReadOnlySpan<byte> data, ref int index, out int value)
    {
        value = 0;
        var start = index;
        while (index < data.Length && data[index] is >= (byte)'0' and <= (byte)'9')
        {
            index++;
        }

        return index > start
            && int.TryParse(
                Encoding.ASCII.GetString(data[start..index]),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value);
    }

    private static bool ConsumeWhitespace(ReadOnlySpan<byte> data, ref int index)
    {
        var start = index;
        while (index < data.Length && IsAsciiWhite(data[index]))
        {
            index++;
        }

        return index > start;
    }

    private static bool TryFindNextObject(
        byte[] source,
        int start,
        IReadOnlyDictionary<int, byte[]> knownObjects,
        out int objectNumber,
        out int objStart,
        out int objEnd,
        out bool unsafeStream)
    {
        objectNumber = 0;
        objStart = 0;
        objEnd = 0;
        unsafeStream = false;
        var idx = IndexOf(source, ObjToken, start);
        while (idx >= 0)
        {
            if (IsObjectKeyword(source, idx)
                && idx >= 2
                && IsObjectToken(source, idx, out var number, out var headerStart))
            {
                var end = FindObjectEnd(source, idx, headerStart, knownObjects, out unsafeStream);
                if (unsafeStream)
                {
                    objectNumber = number;
                    objStart = headerStart;
                    return true;
                }

                if (end >= 0)
                {
                    objectNumber = number;
                    objStart = headerStart;
                    objEnd = end;
                    return true;
                }
            }

            idx = IndexOf(source, ObjToken, idx + 1);
        }

        return false;
    }

    private static int FindObjectEnd(
        byte[] source,
        int objKeyword,
        int headerStart,
        IReadOnlyDictionary<int, byte[]> knownObjects,
        out bool unsafeStream)
    {
        unsafeStream = false;
        var streamAt = IndexOf(source, StreamToken, objKeyword);
        var directEnd = IndexOf(source, EndObjToken, objKeyword + ObjToken.Length);
        if (streamAt >= 0 && (directEnd < 0 || streamAt < directEnd))
        {
            var dict = source.AsSpan(headerStart, streamAt - headerStart);
            if (TryResolveStreamLength(source, dict, knownObjects, out var length))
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

            // Hay un stream, pero su /Length no se pudo leer. No se usa el primer
            // endobj: puede ser un byte casual dentro de la imagen.
            unsafeStream = true;
            return -1;
        }

        return directEnd < 0 ? -1 : directEnd + EndObjToken.Length;
    }

    private static bool TryResolveStreamLength(
        byte[] source,
        ReadOnlySpan<byte> dict,
        IReadOnlyDictionary<int, byte[]> knownObjects,
        out int length)
    {
        if (TryResolveLength(dict, knownObjects, out length) && length > 0)
        {
            return true;
        }

        length = 0;
        var text = Encoding.ASCII.GetString(dict);
        return PdfSyntax.TryGetIndirectLength(text, out var objectNumber)
            && TryFindIntegerObject(source, objectNumber, out length)
            && length > 0;
    }

    private static bool TryFindIntegerObject(byte[] source, int objectNumber, out int value)
    {
        value = 0;
        var token = Encoding.ASCII.GetBytes(objectNumber.ToString(CultureInfo.InvariantCulture));
        var at = 0;
        while (at < source.Length)
        {
            var idx = IndexOf(source, token, at);
            if (idx < 0)
            {
                return false;
            }

            if ((idx == 0 || !IsAsciiLetterOrDigit(source[idx - 1]))
                && TryReadObjectHeader(source.AsSpan(idx), objectNumber, out _))
            {
                var windowLength = Math.Min(64, source.Length - idx);
                var window = Encoding.ASCII.GetString(source, idx, windowLength);
                var obj = window.IndexOf("obj", StringComparison.Ordinal);
                var end = window.IndexOf("endobj", StringComparison.Ordinal);
                if (obj >= 0 && end > obj)
                {
                    var middle = window[(obj + 3)..end].Trim();
                    if (int.TryParse(middle, out value) && value > 0)
                    {
                        return true;
                    }
                }
            }

            at = idx + token.Length;
        }

        return false;
    }

    private static string InsertFlateFilter(string header)
    {
        if (header.Contains("/FlateDecode", StringComparison.Ordinal))
        {
            return header;
        }

        var close = header.LastIndexOf(">>", StringComparison.Ordinal);
        if (close < 0)
        {
            return header;
        }

        return header[..close] + "/Filter /FlateDecode " + header[close..];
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
        if (!PdfSyntax.TryGetIndirectLength(text, out var objectNumber)
            || !objects.TryGetValue(objectNumber, out var body))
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

    private static async Task<byte[]?> TryRepackObjectStreamAsync(
        byte[] original,
        IReadOnlyDictionary<int, byte[]> objects,
        int quality,
        bool descend,
        Func<byte[], int, CancellationToken, Task<byte[]?>>? jpegRecompress,
        CancellationToken cancellationToken)
    {
        if (!TryReadObjectStream(original, objects, out var header, out var entries))
        {
            return null;
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var body = entries[i].Body;
            var updated = await RecompressObjectAsync(
                    body,
                    objects,
                    quality,
                    jpegRecompress,
                    cancellationToken,
                    descend,
                    repackObjectStreams: false)
                .ConfigureAwait(false);
            if (ReferenceEquals(updated, body))
            {
                continue;
            }

            updated = StripTrailingEndObj(updated);
            if (updated.Length < body.Length)
            {
                entries[i] = (entries[i].Number, updated);
            }
        }

        var offsets = new int[entries.Count];
        var cursor = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            offsets[i] = cursor;
            cursor += entries[i].Body.Length;
        }

        var index = new StringBuilder();
        for (var i = 0; i < entries.Count; i++)
        {
            if (i > 0)
            {
                index.Append(' ');
            }

            index.Append(entries[i].Number.ToString(CultureInfo.InvariantCulture));
            index.Append(' ');
            index.Append(offsets[i].ToString(CultureInfo.InvariantCulture));
        }

        index.Append('\n');
        var indexBytes = Encoding.ASCII.GetBytes(index.ToString());
        var payload = new byte[indexBytes.Length + cursor];
        Buffer.BlockCopy(indexBytes, 0, payload, 0, indexBytes.Length);
        var writeAt = indexBytes.Length;
        foreach (var entry in entries)
        {
            Buffer.BlockCopy(entry.Body, 0, payload, writeAt, entry.Body.Length);
            writeAt += entry.Body.Length;
        }

        var compressed = Flate(payload);
        var newHeader = ReplaceIntEntry(header, "/First", indexBytes.Length);
        newHeader = InsertFlateFilter(newHeader);

        newHeader = ReplaceLength(newHeader, compressed.Length);
        var rebuilt = BuildStreamObject(newHeader, compressed);
        return rebuilt.Length < original.Length ? rebuilt : null;
    }

    private static byte[] StripTrailingEndObj(byte[] body)
    {
        if (body.AsSpan().EndsWith("endobj\n"u8))
        {
            return body[..^"endobj\n".Length];
        }

        if (body.AsSpan().EndsWith("endobj"u8))
        {
            return body[..^"endobj".Length];
        }

        return body;
    }

    private static bool TryExpandObjectStream(
        byte[] original,
        IReadOnlyDictionary<int, byte[]> objects,
        out List<(int Number, byte[] Body)> children)
    {
        children = [];
        if (!TryReadObjectStream(original, objects, out _, out var entries))
        {
            return false;
        }

        foreach (var (number, body) in entries)
        {
            using var wrapped = new MemoryStream();
            wrapped.Write(Encoding.ASCII.GetBytes($"{number} 0 obj\n"));
            wrapped.Write(body);
            if (body.Length == 0 || body[^1] != (byte)'\n')
            {
                wrapped.Write("\n"u8);
            }

            wrapped.Write("endobj\n"u8);
            children.Add((number, wrapped.ToArray()));
        }

        return children.Count == entries.Count;
    }

    private static bool TryReadObjectStream(
        byte[] original,
        IReadOnlyDictionary<int, byte[]> objects,
        out string header,
        out List<(int Number, byte[] Body)> entries)
    {
        header = string.Empty;
        entries = [];
        if (!TryGetStreamPayload(original, objects, out var dict, out var raw))
        {
            return false;
        }

        if (!Contains(dict, "/ObjStm"u8))
        {
            return false;
        }

        header = Encoding.ASCII.GetString(dict);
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

        var located = new (int Number, int Offset)[count];
        for (var i = 0; i < count; i++)
        {
            if (!int.TryParse(index[i * 2], out var childNumber)
                || !int.TryParse(index[(i * 2) + 1], out var offset))
            {
                return false;
            }

            located[i] = (childNumber, offset);
        }

        var order = located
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
            if (body == null || located[i].Number <= 0)
            {
                return false;
            }

            entries.Add((located[i].Number, body));
        }

        return entries.Count == count;
    }

    private static bool TryInflate(byte[] raw, out byte[] inflated)
    {
        inflated = [];
        var budget = ActiveInflateBudget.Value;
        if (budget == null)
        {
            return false;
        }

        try
        {
            using var input = new MemoryStream(raw, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            long streamTotal = 0;
            while (true)
            {
                var read = zlib.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }

                // El tope se comprueba antes de conservar el bloque. Si se
                // supera, no se escribe el PDF: el llamador copia el original.
                if (streamTotal + read > MaxDecompressedStreamBytes
                    || budget.Total + read > MaxDecompressedTotalBytes)
                {
                    throw new PdfDecompressionLimitException();
                }

                output.Write(buffer, 0, read);
                streamTotal += read;
                budget.Account(read);
            }

            inflated = output.ToArray();
            return inflated.Length > 0;
        }
        catch (PdfDecompressionLimitException)
        {
            throw;
        }
        catch
        {
            inflated = [];
            return false;
        }
    }

    private static bool TryGetDirectLength(ReadOnlySpan<byte> dict, out int length)
        => PdfSyntax.TryGetDirectLength(Encoding.ASCII.GetString(dict), out length);

    private static string ReplaceIntEntry(string dict, string key, int value)
    {
        var at = 0;
        while (at < dict.Length)
        {
            var found = dict.IndexOf(key, at, StringComparison.Ordinal);
            if (found < 0)
            {
                return dict;
            }

            var after = found + key.Length;
            if (after < dict.Length && char.IsLetter(dict[after]))
            {
                at = after;
                continue;
            }

            var valueStart = after;
            while (valueStart < dict.Length && char.IsWhiteSpace(dict[valueStart])) valueStart++;
            var valueEnd = valueStart;
            while (valueEnd < dict.Length && (char.IsDigit(dict[valueEnd]) || dict[valueEnd] == '-')) valueEnd++;
            if (valueEnd == valueStart)
            {
                return dict;
            }

            return dict[..valueStart] + value.ToString(CultureInfo.InvariantCulture) + dict[valueEnd..];
        }

        return dict;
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
