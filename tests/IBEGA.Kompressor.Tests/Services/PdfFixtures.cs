using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace IBEGA.Kompressor.Tests.Services;

/// <summary>
/// PDFs pequeños con xref clásico para los casos que la reescritura solía dañar.
/// </summary>
internal static class PdfFixtures
{
    public const string SampleId = "0123456789ABCDEF0123456789ABCDEF";

    public static void WriteMinimal(string path)
        => WriteDocument(
            path,
            [
                (1, 0, ObjectBytes(1, 0, "<< /Type /Catalog /Pages 2 0 R >>")),
                (2, 0, ObjectBytes(2, 0, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3, 0, ObjectBytes(3, 0, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"))
            ],
            "/Root 1 0 R");

    public static void WriteWithInfoAndId(string path)
    {
        var content = Encoding.ASCII.GetBytes(new string('Q', 24000));
        WriteDocument(
            path,
            [
                (1, 0, ObjectBytes(1, 0, "<< /Type /Catalog /Pages 2 0 R >>")),
                (2, 0, ObjectBytes(2, 0, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3, 0, ObjectBytes(3, 0, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>")),
                (4, 0, StreamBytes(4, 0, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>", content)),
                (5, 0, ObjectBytes(5, 0, "<< /Title (IBEGA Info) /Author (Kompressor) >>"))
            ],
            $"/Root 1 0 R /Info 5 0 R /ID [<{SampleId}><{SampleId}>]");
    }

    public static void WriteNonZeroGeneration(string path)
    {
        var content = Encoding.ASCII.GetBytes(new string('Q', 24000));
        WriteDocument(
            path,
            [
                (1, 2, ObjectBytes(1, 2, "<< /Type /Catalog /Pages 2 1 R >>")),
                (2, 1, ObjectBytes(2, 1, "<< /Type /Pages /Kids [3 4 R] /Count 1 >>")),
                (3, 4, ObjectBytes(3, 4, "<< /Type /Page /Parent 2 1 R /MediaBox [0 0 200 200] /Contents 4 0 R >>")),
                (4, 0, StreamBytes(4, 0, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>", content)),
                (5, 3, ObjectBytes(5, 3, "<< /Title (Generacion) >>"))
            ],
            "/Root 1 2 R /Info 5 3 R /ID [<AABBCCDDEEFF00112233445566778899><AABBCCDDEEFF00112233445566778899>]");
    }

    public static void WriteEncrypted(string path)
    {
        var content = Encoding.ASCII.GetBytes(new string('Q', 24000));
        WriteDocument(
            path,
            [
                (1, 0, ObjectBytes(1, 0, "<< /Type /Catalog /Pages 2 0 R >>")),
                (2, 0, ObjectBytes(2, 0, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3, 0, ObjectBytes(3, 0, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>")),
                (4, 0, StreamBytes(4, 0, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>", content)),
                (5, 0, ObjectBytes(5, 0, "<< /Title (Secreto) >>")),
                (6, 0, ObjectBytes(6, 0, "<< /Filter /Standard /V 1 /R 2 /P -4 /O (0123456789abcdef0123456789abcdef) /U (0123456789abcdef0123456789abcdef) >>"))
            ],
            $"/Root 1 0 R /Info 5 0 R /Encrypt 6 0 R /ID [<{SampleId}><{SampleId}>]");
    }

    public static void WriteDeflateBomb(string path, int uncompressedBytes)
    {
        var compressed = DeflateZeros(uncompressedBytes);
        var content = Encoding.ASCII.GetBytes(new string('Q', 24000));
        WriteDocument(
            path,
            [
                (1, 0, ObjectBytes(1, 0, "<< /Type /Catalog /Pages 2 0 R >>")),
                (2, 0, ObjectBytes(2, 0, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3, 0, ObjectBytes(3, 0, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>")),
                (4, 0, StreamBytes(4, 0, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>", content)),
                (5, 0, StreamBytes(
                    5,
                    0,
                    "<< /Type /ObjStm /N 1 /First 1 /Filter /FlateDecode /Length "
                        + compressed.Length.ToString(CultureInfo.InvariantCulture)
                        + " >>",
                    compressed))
            ],
            "/Root 1 0 R");
    }

    public static void WriteDuplicateObjectHeader(string path)
    {
        var body = "1 0 obj\n1 2 obj\n<< /Type /Catalog >>\nendobj\n"u8.ToArray();
        WriteDocument(path, [(1, 0, body)], "/Root 1 0 R");
    }

    public static void WriteGenerationMismatch(string path)
    {
        WriteDocument(
            path,
            [(1, 2, ObjectBytes(1, 2, "<< /Type /Catalog >>"))],
            "/Root 1 0 R",
            overrideGeneration: static _ => 0);
    }

    public static void WriteMissingTrailer(string path)
    {
        var header = "%PDF-1.4\n"u8.ToArray();
        var body = "1 0 obj\n<< /Type /Catalog >>\nendobj\n"u8.ToArray();
        var xrefStart = header.Length + body.Length;
        var xref = Encoding.ASCII.GetBytes(
            "xref\n0 2\n0000000000 65535 f \n"
            + $"{header.Length:D10} 00000 n \n"
            + $"startxref\n{xrefStart.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n");
        using var output = File.Create(path);
        output.Write(header);
        output.Write(body);
        output.Write(xref);
    }

    public static void WriteCompactLengthSyntax(string path)
    {
        var content = Encoding.ASCII.GetBytes(new string('Q', 24000));
        var side = Encoding.ASCII.GetBytes(new string('Z', 8000));
        WriteDocument(
            path,
            [
                (1, 0, ObjectBytes(1, 0, "<< /Type /Catalog /Pages 2 0 R >>")),
                (2, 0, ObjectBytes(2, 0, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3, 0, ObjectBytes(3, 0, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>")),
                (4, 0, StreamBytes(4, 0, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + ">>", content)),
                (5, 0, StreamBytes(5, 0, "<< /Length 6 0 R>>", side)),
                (6, 0, ObjectBytes(6, 0, side.Length.ToString(CultureInfo.InvariantCulture))),
                (7, 0, StreamBytes(7, 0, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + "/Subtype /XML>>", content))
            ],
            "/Root 1 0 R");
    }

    public static void WriteBookmarksFormAndAttachment(string path)
    {
        var content = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Párrafo de un informe exportado. ", 800)));
        var attachment = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("nota adjunta ", 400)));
        WriteDocument(
            path,
            [
                (1, 0, ObjectBytes(1, 0, "<< /Type /Catalog /Pages 2 0 R /Outlines 5 0 R /AcroForm 7 0 R /Names 9 0 R /PageLabels 11 0 R >>")),
                (2, 0, ObjectBytes(2, 0, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3, 0, ObjectBytes(3, 0, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [8 0 R] >>")),
                (4, 0, StreamBytes(4, 0, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + ">>", content)),
                (5, 0, ObjectBytes(5, 0, "<< /Type /Outlines /First 6 0 R /Last 6 0 R /Count 1 >>")),
                (6, 0, ObjectBytes(6, 0, "<< /Title (Marcador IBEGA) /Parent 5 0 R /Dest [ 3 0 R /Fit ] >>")),
                (7, 0, ObjectBytes(7, 0, "<< /Fields [ 8 0 R ] /NeedAppearances true >>")),
                (8, 0, ObjectBytes(8, 0, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Campo IBEGA) /Rect [ 40 40 200 60 ] /P 3 0 R >>")),
                (9, 0, ObjectBytes(9, 0, "<< /EmbeddedFiles 10 0 R >>")),
                (10, 0, ObjectBytes(10, 0, "<< /Names [ (notas.txt) 12 0 R ] >>")),
                (11, 0, ObjectBytes(11, 0, "<< /Nums [ 0 << /S /D >> ] >>")),
                (12, 0, ObjectBytes(12, 0, "<< /Type /Filespec /F (notas.txt) /EF << /F 13 0 R >> >>")),
                (13, 0, StreamBytes(13, 0, "<< /Type /EmbeddedFile/Subtype /XML/Length " + attachment.Length.ToString(CultureInfo.InvariantCulture) + ">>", attachment)),
                (14, 0, ObjectBytes(14, 0, "<< /Creator (Microsoft Word) /Producer (Microsoft Word) /Title (Informe) >>"))
            ],
            "/Root 1 0 R /Info 14 0 R");
    }

    public static void WriteTwentyPageReport(string path)
    {
        var paragraph = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Texto de la página del informe. ", 120)));
        var objects = new List<(int Number, int Generation, byte[] Bytes)>();
        var kids = new StringBuilder();
        for (var page = 0; page < 20; page++)
        {
            var pageNumber = 3 + page;
            var contentNumber = 23 + page;
            if (page > 0)
            {
                kids.Append(' ');
            }

            kids.Append(pageNumber.ToString(CultureInfo.InvariantCulture));
            kids.Append(" 0 R");
            objects.Add((pageNumber, 0, ObjectBytes(
                pageNumber,
                0,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {contentNumber.ToString(CultureInfo.InvariantCulture)} 0 R >>")));
            objects.Add((contentNumber, 0, StreamBytes(
                contentNumber,
                0,
                "<< /Length " + paragraph.Length.ToString(CultureInfo.InvariantCulture) + ">>",
                paragraph)));
        }

        objects.Add((1, 0, ObjectBytes(1, 0, "<< /Type /Catalog /Pages 2 0 R /Outlines 43 0 R /AcroForm 45 0 R /PageLabels 46 0 R >>")));
        objects.Add((2, 0, ObjectBytes(2, 0, "<< /Type /Pages /Kids [ " + kids + " ] /Count 20 >>")));
        objects.Add((43, 0, ObjectBytes(43, 0, "<< /Type /Outlines /First 44 0 R /Last 44 0 R /Count 1 >>")));
        objects.Add((44, 0, ObjectBytes(44, 0, "<< /Title (Marcador IBEGA) /Parent 43 0 R /Dest [ 3 0 R /Fit ] >>")));
        objects.Add((45, 0, ObjectBytes(45, 0, "<< /Fields [ ] /NeedAppearances false >>")));
        objects.Add((46, 0, ObjectBytes(46, 0, "<< /Nums [ 0 << /S /r >> ] >>")));
        objects.Sort((left, right) => left.Number.CompareTo(right.Number));
        WriteDocument(path, objects, "/Root 1 0 R");
    }

    public static void WriteMarkedJpeg(string path, byte[] jpeg)
    {
        var content = Encoding.ASCII.GetBytes(new string('Q', 12000));
        WriteDocument(
            path,
            [
                (1, 0, ObjectBytes(1, 0, "<< /Type /Catalog /Pages 2 0 R >>")),
                (2, 0, ObjectBytes(2, 0, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3, 0, ObjectBytes(3, 0, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>")),
                (4, 0, StreamBytes(4, 0, $"<< /Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length.ToString(CultureInfo.InvariantCulture)} >>", jpeg)),
                (5, 0, StreamBytes(5, 0, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>", content))
            ],
            "/Root 1 0 R");
    }

    public static void WriteFlateImage(string path, string colorSpace, byte[] pixels, int width, int height, string extraDictionary = "")
    {
        byte[] flate;
        using (var packed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(pixels);
            }

            flate = packed.ToArray();
        }

        var content = Encoding.ASCII.GetBytes(new string('Q', 8000));
        var dictionary =
            $"<< /Type /XObject /Subtype /Image /Width {width.ToString(CultureInfo.InvariantCulture)} /Height {height.ToString(CultureInfo.InvariantCulture)} /ColorSpace {colorSpace} /BitsPerComponent 8 /Filter /FlateDecode /Length {flate.Length.ToString(CultureInfo.InvariantCulture)} {extraDictionary}>>";
        WriteDocument(
            path,
            [
                (1, 0, ObjectBytes(1, 0, "<< /Type /Catalog /Pages 2 0 R >>")),
                (2, 0, ObjectBytes(2, 0, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")),
                (3, 0, ObjectBytes(3, 0, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>")),
                (4, 0, StreamBytes(4, 0, dictionary, flate)),
                (5, 0, StreamBytes(5, 0, "<< /Length " + content.Length.ToString(CultureInfo.InvariantCulture) + " >>", content))
            ],
            "/Root 1 0 R");
    }

    private static byte[] ObjectBytes(int number, int generation, string dictionary)
        => Encoding.ASCII.GetBytes($"{number.ToString(CultureInfo.InvariantCulture)} {generation.ToString(CultureInfo.InvariantCulture)} obj\n{dictionary}\nendobj\n");

    private static byte[] StreamBytes(int number, int generation, string dictionary, byte[] payload)
    {
        var head = Encoding.ASCII.GetBytes(
            $"{number.ToString(CultureInfo.InvariantCulture)} {generation.ToString(CultureInfo.InvariantCulture)} obj\n{dictionary}\nstream\n");
        var tail = "\nendstream\nendobj\n"u8.ToArray();
        var all = new byte[head.Length + payload.Length + tail.Length];
        Buffer.BlockCopy(head, 0, all, 0, head.Length);
        Buffer.BlockCopy(payload, 0, all, head.Length, payload.Length);
        Buffer.BlockCopy(tail, 0, all, head.Length + payload.Length, tail.Length);
        return all;
    }

    private static byte[] DeflateZeros(int count)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var zeros = new byte[81920];
            var remaining = count;
            while (remaining > 0)
            {
                var take = Math.Min(zeros.Length, remaining);
                zlib.Write(zeros, 0, take);
                remaining -= take;
            }
        }

        return packed.ToArray();
    }

    private static void WriteDocument(
        string path,
        IReadOnlyList<(int Number, int Generation, byte[] Bytes)> objects,
        string trailerSuffix,
        Func<int, int>? overrideGeneration = null)
    {
        var parts = new List<byte[]>();
        var offsets = new SortedDictionary<int, (long Offset, int Generation)>();
        long cursor = 0;

        void Add(byte[] bytes)
        {
            parts.Add(bytes);
            cursor += bytes.Length;
        }

        Add("%PDF-1.4\n"u8.ToArray());
        foreach (var obj in objects)
        {
            var generation = overrideGeneration?.Invoke(obj.Number) ?? obj.Generation;
            offsets[obj.Number] = (cursor, generation);
            Add(obj.Bytes);
        }

        var size = offsets.Keys.Max() + 1;
        var xrefPos = cursor;
        var xref = new StringBuilder();
        xref.Append(CultureInfo.InvariantCulture, $"xref\n0 {size}\n");
        xref.Append("0000000000 65535 f \n");
        for (var number = 1; number < size; number++)
        {
            xref.Append(offsets.TryGetValue(number, out var located)
                ? $"{located.Offset.ToString("D10", CultureInfo.InvariantCulture)} {located.Generation.ToString("D5", CultureInfo.InvariantCulture)} n \n"
                : "0000000000 65535 f \n");
        }

        xref.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {size} {trailerSuffix} >>\nstartxref\n{xrefPos}\n%%EOF\n");
        Add(Encoding.ASCII.GetBytes(xref.ToString()));

        using var output = File.Create(path);
        foreach (var part in parts)
        {
            output.Write(part);
        }
    }
}
