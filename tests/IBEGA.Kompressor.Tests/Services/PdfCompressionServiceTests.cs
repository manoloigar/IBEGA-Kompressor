using System.IO.Compression;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.Storage;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class PdfCompressionServiceTests : IDisposable
{
    private readonly PdfCompressionService _service = new();
    private readonly string _testDir;

    public PdfCompressionServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_PdfTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, true);
        }
    }

    [Fact]
    public void CanProcess_PdfExtension_ReturnsTrue()
    {
        Assert.True(_service.CanProcess("doc.PDF"));
    }

    [Fact]
    public void CanProcess_OtherExtension_ReturnsFalse()
    {
        Assert.False(_service.CanProcess("doc.docx"));
    }

    [Fact]
    public async Task CompressAsync_UncompressedPdf_ReducesSizeAndKeepsPdfHeader()
    {
        var input = Path.Combine(_testDir, "in.pdf");
        WriteUncompressedPdf(input);
        var output = Path.Combine(_testDir, "out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(
            result.CompressedSizeBytes * 2 < result.OriginalSizeBytes,
            $"Se esperaba una reducción clara, no {result.CompressedSizeBytes} desde {result.OriginalSizeBytes}.");
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_PdfWithJpegImage_ReducesSizeAndKeepsPdfHeader()
    {
        var jpegPath = await CreateJpegAsync("photo.jpg", 280, 280);
        var jpeg = await File.ReadAllBytesAsync(jpegPath);
        var input = Path.Combine(_testDir, "photo.pdf");
        WritePdfWithJpeg(input, jpeg, 280, 280);
        var output = Path.Combine(_testDir, "photo-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(
            result.CompressedSizeBytes < result.OriginalSizeBytes,
            $"Se esperaba reducir el JPEG embebido, no {result.CompressedSizeBytes} desde {result.OriginalSizeBytes}.");
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_JpegInsideObjectStream_ReducesSize()
    {
        var jpegPath = await CreateJpegAsync("inside.jpg", 280, 200);
        var jpeg = await File.ReadAllBytesAsync(jpegPath);
        var input = Path.Combine(_testDir, "objstm.pdf");
        WritePdfWithJpegInObjectStream(input, jpeg, 280, 200);
        var output = Path.Combine(_testDir, "objstm-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(
            result.CompressedSizeBytes < result.OriginalSizeBytes,
            $"Se esperaba reducir el JPEG dentro del object stream, no {result.CompressedSizeBytes} desde {result.OriginalSizeBytes}.");
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_ModernPdfWithXRefAndJpeg_StillReducesSize()
    {
        var jpegPath = await CreateJpegAsync("scan.jpg", 320, 240);
        var jpeg = await File.ReadAllBytesAsync(jpegPath);
        var input = Path.Combine(_testDir, "modern.pdf");
        WritePdfWithJpegAndXRefMarker(input, jpeg, 320, 240);
        var output = Path.Combine(_testDir, "modern-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Balanced));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_InvalidPdf_ReturnsFailureAndDeletesOutput()
    {
        var input = Path.Combine(_testDir, "bad.pdf");
        await File.WriteAllBytesAsync(input, "%PDF-1.7 not-a-real-document"u8.ToArray());
        var output = Path.Combine(_testDir, "bad-out.pdf");
        await File.WriteAllTextAsync(output, "dummy");

        var result = await _service.CompressAsync([input], output, CompressionOptions.Default);

        Assert.False(result.Success);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task CompressAsync_NestedDictionary_KeepsInnerDictionary()
    {
        var input = Path.Combine(_testDir, "nested.pdf");
        var payload = Encoding.ASCII.GetBytes(new string('Q', 4000));
        WriteStreamPdf(
            input,
            payload,
            "<< /DecodeParms << /Columns 4 >> /Length " + payload.Length + " >>");
        var output = Path.Combine(_testDir, "nested-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);
        await AssertPdfIsStructurallyValidAsync(output);
        var rewritten = await File.ReadAllTextAsync(output);
        Assert.DoesNotContain("/DecodeParms << /Columns 4 /Filter", rewritten);
        Assert.Contains("/DecodeParms << /Columns 4 >>", rewritten);
    }

    [Fact]
    public async Task CompressAsync_IndirectLengthAndEndObjInsideStream_KeepsBytesAfterMarker()
    {
        var marker = "TAIL-IBEGA-KEEP"u8.ToArray();
        var payload = new byte[6000];
        Array.Fill(payload, (byte)'Q');
        "endobj"u8.CopyTo(payload.AsSpan(120));
        marker.CopyTo(payload.AsSpan(payload.Length - marker.Length));
        var input = Path.Combine(_testDir, "indirect.pdf");
        WriteStreamPdf(input, payload, "<< /Length 6 0 R >>", indirectLength: payload.Length);
        var output = Path.Combine(_testDir, "indirect-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes * 2 < result.OriginalSizeBytes);
        await AssertPdfIsStructurallyValidAsync(output);
        Assert.True(InflateStreams(await File.ReadAllBytesAsync(output)).AsSpan().IndexOf(marker) >= 0);
    }

    [Fact]
    public async Task CompressAsync_EncryptedPdf_IsReportedAsNoImprovement()
    {
        var input = Path.Combine(_testDir, "encrypted.pdf");
        PdfFixtures.WriteEncrypted(input);
        var original = await File.ReadAllBytesAsync(input);
        var output = Path.Combine(_testDir, "encrypted-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.False(result.Success);
        Assert.True(result.WasSkipped);
        Assert.Equal("Sin mejora", result.ErrorMessage);
        Assert.Equal(original.Length, result.OriginalSizeBytes);
        Assert.False(File.Exists(output));
        Assert.Equal(original, await File.ReadAllBytesAsync(input));
    }

    [Fact]
    public async Task CompressAsync_PdfWithInfoAndId_PreservesTrailerEntries()
    {
        var input = Path.Combine(_testDir, "info.pdf");
        PdfFixtures.WriteWithInfoAndId(input);
        var output = Path.Combine(_testDir, "info-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);
        var rewritten = await File.ReadAllTextAsync(output);
        Assert.Contains("/Info 5 0 R", rewritten);
        Assert.Contains(PdfFixtures.SampleId, rewritten);
        Assert.Contains("(IBEGA Info)", rewritten);
        Assert.Contains("/Author (Kompressor)", rewritten);
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_NonZeroGeneration_WritesSingleHeaderAndMatchingXref()
    {
        var input = Path.Combine(_testDir, "generation.pdf");
        PdfFixtures.WriteNonZeroGeneration(input);
        var output = Path.Combine(_testDir, "generation-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);
        var rewritten = await File.ReadAllTextAsync(output);
        Assert.Contains("1 2 obj", rewritten);
        Assert.DoesNotContain("1 0 obj", rewritten);
        Assert.Contains("2 1 obj", rewritten);
        Assert.DoesNotContain("2 0 obj", rewritten);
        Assert.Contains("5 3 obj", rewritten);
        Assert.DoesNotContain("5 0 obj", rewritten);
        Assert.Contains("/Root 1 2 R", rewritten);
        Assert.Contains("/Info 5 3 R", rewritten);
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_DeflateAtStreamLimit_StillRewritesOtherStreams()
    {
        var input = Path.Combine(_testDir, "at-limit.pdf");
        PdfFixtures.WriteDeflateBomb(input, PdfUnfilteredStreamCompressor.MaxDecompressedStreamBytes);
        var original = await File.ReadAllBytesAsync(input);
        var output = Path.Combine(_testDir, "at-limit-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < original.Length);
        Assert.NotEqual(original, await File.ReadAllBytesAsync(output));
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_HighRatioDeflateStream_PassesThroughInsteadOfInflating()
    {
        var uncompressed = PdfUnfilteredStreamCompressor.MaxDecompressedStreamBytes + (1024 * 1024);
        var input = Path.Combine(_testDir, "bomb.pdf");
        PdfFixtures.WriteDeflateBomb(input, uncompressed);
        var original = await File.ReadAllBytesAsync(input);
        Assert.True(original.Length * 20 < uncompressed, "El fixture no es un deflate de alta relación.");
        var output = Path.Combine(_testDir, "bomb-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(original.Length, result.CompressedSizeBytes);
        Assert.Equal(original, await File.ReadAllBytesAsync(output));
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_CompactLengthSyntax_KeepsStreamsAndShrinks()
    {
        var input = Path.Combine(_testDir, "compact.pdf");
        PdfFixtures.WriteCompactLengthSyntax(input);
        var output = Path.Combine(_testDir, "compact-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes * 2 < result.OriginalSizeBytes);
        var rewritten = await File.ReadAllBytesAsync(output);
        Assert.True(rewritten.AsSpan().IndexOf("PDFsharp"u8) < 0);
        Assert.Contains(new string('Z', 40), Encoding.ASCII.GetString(InflateStreams(rewritten)));
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_BookmarksFormAndAttachment_ArePreserved()
    {
        var input = Path.Combine(_testDir, "estructura.pdf");
        PdfFixtures.WriteBookmarksFormAndAttachment(input);
        var output = Path.Combine(_testDir, "estructura-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Balanced));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);
        var rewritten = await File.ReadAllTextAsync(output);
        Assert.Contains("/Outlines", rewritten);
        Assert.Contains("(Marcador IBEGA)", rewritten);
        Assert.Contains("/AcroForm", rewritten);
        Assert.Contains("(Campo IBEGA)", rewritten);
        Assert.Contains("/EmbeddedFiles", rewritten);
        Assert.Contains("(notas.txt)", rewritten);
        Assert.Contains("/PageLabels", rewritten);
        Assert.Contains("(Microsoft Word)", rewritten);
        Assert.DoesNotContain("PDFsharp", rewritten);
        await AssertPdfIsStructurallyValidAsync(output);
    }

    [Fact]
    public async Task CompressAsync_TwentyPageReport_KeepsStructureAndBeatsPageRebuild()
    {
        var input = Path.Combine(_testDir, "veinte.pdf");
        PdfFixtures.WriteTwentyPageReport(input);
        var original = new FileInfo(input).Length;
        var rebuilt = RebuildWithPdfSharp(input);
        var output = Path.Combine(_testDir, "veinte-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Balanced));

        Assert.True(result.Success, result.ErrorMessage);
        var rewritten = await File.ReadAllTextAsync(output);
        Assert.Contains("/Outlines", rewritten);
        Assert.Contains("(Marcador IBEGA)", rewritten);
        Assert.Contains("/AcroForm", rewritten);
        Assert.Contains("/PageLabels", rewritten);
        Assert.DoesNotContain("PDFsharp", rewritten);
        await AssertPdfIsStructurallyValidAsync(output);
        Assert.True(
            result.CompressedSizeBytes < rebuilt,
            $"La reescritura quedó en {Percent(result.CompressedSizeBytes, original)} y el rebuild de páginas en {Percent(rebuilt, original)}.");
    }

    [Fact]
    public async Task CompressAsync_PdfSharpTwentyPageOutlines_AreNotStripped()
    {
        var input = Path.Combine(_testDir, "pdfsharp-veinte.pdf");
        WritePdfSharpTwentyPages(input);
        var output = Path.Combine(_testDir, "pdfsharp-veinte-out.pdf");
        var original = await File.ReadAllTextAsync(input);
        Assert.Contains("/Outlines", original);
        Assert.Contains("/Length", original);
        Assert.Contains(">>", original);

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Balanced));

        if (result.Success)
        {
            var rewritten = await File.ReadAllTextAsync(output);
            Assert.Contains("/Outlines", rewritten);
            Assert.Contains("FEFF004300610070006900740075006C006F00200031", rewritten);
            await AssertPdfIsStructurallyValidAsync(output);
        }
        else
        {
            Assert.True(result.WasSkipped, result.ErrorMessage);
            Assert.False(File.Exists(output));
        }
    }

    private static long RebuildWithPdfSharp(string inputPath)
    {
        var rebuilt = inputPath + ".solo-rebuild.pdf";
        using var input = File.OpenRead(inputPath);
        using var source = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        using var document = new PdfDocument();
        foreach (var page in source.Pages)
        {
            document.AddPage(page);
        }

        document.Save(rebuilt);
        return new FileInfo(rebuilt).Length;
    }

    private static void WritePdfSharpTwentyPages(string path)
    {
        using var document = new PdfDocument();
        document.Info.Title = "Veinte páginas";
        document.Info.Creator = "PDFsharp";
        for (var index = 0; index < 20; index++)
        {
            var page = document.AddPage();
            document.Outlines.Add($"Capitulo {index + 1}", page);
        }

        document.Save(path);
    }

    [Fact]
    public void LossyJpegQualities_MatchPowerMode()
    {
        Assert.Empty(PdfUnfilteredStreamCompressor.LossyJpegQualities(90));
        Assert.Empty(PdfUnfilteredStreamCompressor.LossyJpegQualities(80));
        Assert.False(PdfUnfilteredStreamCompressor.AllowsFlatePhotoToJpeg(90));

        var balanced = PdfUnfilteredStreamCompressor.LossyJpegQualities(55);
        Assert.Equal([80], balanced);
        Assert.All(balanced, quality => Assert.True(quality >= 80));
        Assert.False(PdfUnfilteredStreamCompressor.AllowsFlatePhotoToJpeg(55));

        var maximum = PdfUnfilteredStreamCompressor.LossyJpegQualities(10);
        Assert.Equal([10], maximum);
        Assert.DoesNotContain(40, maximum);
        Assert.DoesNotContain(22, maximum);
        Assert.True(PdfUnfilteredStreamCompressor.AllowsFlatePhotoToJpeg(10));
        Assert.True(PdfUnfilteredStreamCompressor.AllowsFlatePhotoToJpeg(25));
        Assert.False(PdfUnfilteredStreamCompressor.AllowsFlatePhotoToJpeg(26));
    }

    [Fact]
    public void LooksLikePhotograph_RejectsFlatDiagramsAndAcceptsNoise()
    {
        var flat = new byte[64 * 64];
        Array.Fill(flat, (byte)40);
        Assert.False(PdfUnfilteredStreamCompressor.LooksLikePhotograph(flat, 1));

        var photo = new byte[64 * 64];
        for (var index = 0; index < photo.Length; index++)
        {
            photo[index] = (byte)((index * 37) ^ (index >> 3));
        }

        Assert.True(PdfUnfilteredStreamCompressor.LooksLikePhotograph(photo, 1));
    }

    [Fact]
    public async Task CompressAsync_Fast_DoesNotRecodeJpeg()
    {
        var jpeg = MarkedJpeg();
        var input = Path.Combine(_testDir, "fast-jpeg.pdf");
        PdfFixtures.WriteMarkedJpeg(input, jpeg);
        var output = Path.Combine(_testDir, "fast-jpeg-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Fast));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);
        var rewritten = await File.ReadAllBytesAsync(output);
        Assert.True(rewritten.AsSpan().IndexOf("IBEGA-JPEG-MARK"u8) >= 0);
    }

    [Fact]
    public async Task CompressAsync_CmykAndMaskedImages_StayIntact()
    {
        var noisy = new byte[32 * 32 * 4];
        for (var index = 0; index < noisy.Length; index++)
        {
            noisy[index] = (byte)((index * 19) ^ (index >> 2));
        }

        var input = Path.Combine(_testDir, "cmyk.pdf");
        PdfFixtures.WriteFlateImage(input, "/DeviceCMYK", noisy, 32, 32);
        var output = Path.Combine(_testDir, "cmyk-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        var rewritten = await File.ReadAllTextAsync(output);
        Assert.Contains("/DeviceCMYK", rewritten);
        Assert.Contains("/FlateDecode", rewritten);
        Assert.DoesNotContain("/DCTDecode", rewritten);
        await AssertPdfIsStructurallyValidAsync(output);

        var masked = Path.Combine(_testDir, "mask.pdf");
        PdfFixtures.WriteFlateImage(masked, "/DeviceGray", noisy[..(32 * 32)], 32, 32, "/SMask 6 0 R ");
        var maskedOut = Path.Combine(_testDir, "mask-out.pdf");
        var maskedResult = await _service.CompressAsync(
            [masked],
            maskedOut,
            CompressionOptions.FromPower(CompressionPower.Maximum));
        Assert.True(maskedResult.Success, maskedResult.ErrorMessage);
        var maskedText = await File.ReadAllTextAsync(maskedOut);
        Assert.Contains("/SMask", maskedText);
        Assert.Contains("/FlateDecode", maskedText);
        Assert.DoesNotContain("/DCTDecode", maskedText);
    }

    [Fact]
    public async Task CompressAsync_GrayPhoto_DoesNotStayDeviceGrayWhenEncodedAsJpeg()
    {
        var pixels = new byte[64 * 64];
        for (var index = 0; index < pixels.Length; index++)
        {
            pixels[index] = (byte)(index % 251);
        }

        var input = Path.Combine(_testDir, "gray.pdf");
        PdfFixtures.WriteFlateImage(input, "/DeviceGray", pixels, 64, 64);
        var output = Path.Combine(_testDir, "gray-out.pdf");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        var rewritten = await File.ReadAllTextAsync(output);
        var encodedAsJpeg = rewritten.Contains("/DCTDecode", StringComparison.Ordinal);
        if (encodedAsJpeg)
        {
            Assert.Contains("/DeviceRGB", rewritten);
            Assert.DoesNotContain("/DeviceGray", rewritten);
        }
        else
        {
            Assert.Contains("/DeviceGray", rewritten);
            Assert.Contains("/FlateDecode", rewritten);
        }

        await AssertPdfIsStructurallyValidAsync(output);
    }

    private static byte[] MarkedJpeg()
    {
        var body = Convert.FromHexString(
            "FFD8FFE000104A46494600010101004800480000FFDB004300080606070605080707070909080A0C140D0C0B0B0C1912130F141D1A1F1E1D1A1C1C20242E2720222C231C1C2837292C30313434341F27393D38323C2E333432FFC0000B080001000101011100FFC40014100100000000000000000000000000000000FFDA00080001000100003F00FBFFD9");
        var comment = "IBEGA-JPEG-MARK"u8.ToArray();
        var segment = new byte[4 + comment.Length];
        segment[0] = 0xFF;
        segment[1] = 0xFE;
        segment[2] = (byte)((comment.Length + 2) >> 8);
        segment[3] = (byte)((comment.Length + 2) & 0xFF);
        comment.CopyTo(segment, 4);
        var jpeg = new byte[2 + segment.Length + body.Length - 2];
        jpeg[0] = 0xFF;
        jpeg[1] = 0xD8;
        segment.CopyTo(jpeg, 2);
        body.AsSpan(2).CopyTo(jpeg.AsSpan(2 + segment.Length));
        return jpeg;
    }

    private static string Percent(long size, long original)
        => original == 0 ? "0%" : $"{(100.0 * size / original):0.0}%";

    private static async Task AssertPdfIsStructurallyValidAsync(string path)
    {
        var report = await new ValidationService().GenerateReportAsync(path, FileCategory.Pdf);
        Assert.True(report.IsValid, string.Join("; ", report.Issues));
    }

    private static void WriteUncompressedPdf(string path)
    {
        var payload = "BT\n" + string.Concat(Enumerable.Repeat($"({new string('Q', 160)}) Tj\n", 400)) + "ET\n";
        var parts = new List<byte[]>();
        var offsets = new List<long>();
        long cursor = 0;

        void Add(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            parts.Add(bytes);
            cursor += bytes.Length;
        }

        void AddObj(string body)
        {
            offsets.Add(cursor);
            Add(body);
        }

        Add("%PDF-1.4\n");
        AddObj("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        AddObj("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        AddObj("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>\nendobj\n");
        AddObj($"4 0 obj\n<< /Length {payload.Length} >>\nstream\n{payload}endstream\nendobj\n");

        var xrefPos = cursor;
        var xref = new StringBuilder();
        xref.Append("xref\n0 5\n");
        xref.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            xref.Append($"{offset:D10} 00000 n \n");
        }

        Add(xref.ToString());
        Add($"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");

        using var output = File.Create(path);
        foreach (var part in parts)
        {
            output.Write(part);
        }
    }

    private async Task<string> CreateJpegAsync(string fileName, int width, int height)
    {
        var folder = await StorageFolder.GetFolderFromPathAsync(_testDir);
        var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
        using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i * 17);
        }

        bitmap.CopyFromBuffer(CryptographicBuffer.CreateFromByteArray(pixels));
        using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
        }

        return file.Path;
    }

    private static void WritePdfWithJpeg(string path, byte[] jpeg, int width, int height)
    {
        var content = $"q {width} 0 0 {height} 0 0 cm /Im0 Do Q\n";
        var parts = new List<byte[]>();
        var offsets = new List<long>();
        long cursor = 0;

        void Add(byte[] bytes)
        {
            parts.Add(bytes);
            cursor += bytes.Length;
        }

        void AddText(string text) => Add(Encoding.ASCII.GetBytes(text));

        AddText("%PDF-1.4\n");
        offsets.Add(cursor);
        AddText("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        offsets.Add(cursor);
        AddText("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        offsets.Add(cursor);
        AddText("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 400] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        offsets.Add(cursor);
        AddText($"4 0 obj\n<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
        Add(jpeg);
        AddText("\nendstream\nendobj\n");
        offsets.Add(cursor);
        AddText($"5 0 obj\n<< /Length {content.Length} >>\nstream\n{content}endstream\nendobj\n");

        var xrefPos = cursor;
        var xref = new StringBuilder();
        xref.Append("xref\n0 6\n");
        xref.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            xref.Append($"{offset:D10} 00000 n \n");
        }

        AddText(xref.ToString());
        AddText($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");

        using var output = File.Create(path);
        foreach (var part in parts)
        {
            output.Write(part);
        }
    }

    private static void WritePdfWithJpegAndXRefMarker(string path, byte[] jpeg, int width, int height)
    {
        var content = $"q {width} 0 0 {height} 0 0 cm /Im0 Do Q\n";
        var parts = new List<byte[]>();
        var offsets = new List<long>();
        long cursor = 0;

        void Add(byte[] bytes)
        {
            parts.Add(bytes);
            cursor += bytes.Length;
        }

        void AddText(string text) => Add(Encoding.ASCII.GetBytes(text));

        AddText("%PDF-1.5\n");
        offsets.Add(cursor);
        AddText("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        offsets.Add(cursor);
        AddText("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        offsets.Add(cursor);
        AddText("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 400] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        offsets.Add(cursor);
        AddText("6 0 obj\n");
        AddText(jpeg.Length.ToString());
        AddText("\nendobj\n");
        offsets.Add(cursor);
        AddText($"4 0 obj\n<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length 6 0 R >>\nstream\n");
        Add(jpeg);
        AddText("\nendstream\nendobj\n");
        offsets.Add(cursor);
        AddText($"5 0 obj\n<< /Length {content.Length} >>\nstream\n{content}endstream\nendobj\n");
        offsets.Add(cursor);
        AddText("7 0 obj\n<< /Type /XRef /Size 8 >>\nendobj\n");

        var xrefPos = cursor;
        var xref = new StringBuilder();
        xref.Append("xref\n0 8\n");
        xref.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            xref.Append($"{offset:D10} 00000 n \n");
        }

        AddText(xref.ToString());
        AddText($"trailer\n<< /Size 8 /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");

        using var output = File.Create(path);
        foreach (var part in parts)
        {
            output.Write(part);
        }
    }

    private static void WritePdfWithJpegInObjectStream(string path, byte[] jpeg, int width, int height)
    {
        var image = Encoding.ASCII.GetBytes(
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
        var imageEnd = Encoding.ASCII.GetBytes("\nendstream\n");
        var indexText = Encoding.ASCII.GetBytes("5 0\n");
        var payload = new byte[indexText.Length + image.Length + jpeg.Length + imageEnd.Length];
        Buffer.BlockCopy(indexText, 0, payload, 0, indexText.Length);
        Buffer.BlockCopy(image, 0, payload, indexText.Length, image.Length);
        Buffer.BlockCopy(jpeg, 0, payload, indexText.Length + image.Length, jpeg.Length);
        Buffer.BlockCopy(imageEnd, 0, payload, indexText.Length + image.Length + jpeg.Length, imageEnd.Length);

        // El object stream conserva el JPEG casi intacto. Deflate fuerte de este
        // patrón puede ganar a una recompressión JPEG y la prueba dejaría de
        // medir lo que importa: que el JPEG interno sí se reduzca.
        byte[] flate;
        using (var packed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(packed, CompressionLevel.NoCompression, leaveOpen: true))
            {
                zlib.Write(payload);
            }

            flate = packed.ToArray();
        }

        var content = $"q {width} 0 0 {height} 0 0 cm /Im0 Do Q\n";
        var parts = new List<byte[]>();
        var offsets = new List<long>();
        long cursor = 0;

        void Add(byte[] bytes)
        {
            parts.Add(bytes);
            cursor += bytes.Length;
        }

        void AddText(string text) => Add(Encoding.ASCII.GetBytes(text));

        AddText("%PDF-1.5\n");
        offsets.Add(cursor);
        AddText("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        offsets.Add(cursor);
        AddText("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        offsets.Add(cursor);
        AddText("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 400] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 6 0 R >>\nendobj\n");
        offsets.Add(cursor);
        AddText($"4 0 obj\n<< /Type /ObjStm /N 1 /First {indexText.Length} /Filter /FlateDecode /Length {flate.Length} >>\nstream\n");
        Add(flate);
        AddText("\nendstream\nendobj\n");
        offsets.Add(cursor);
        AddText($"6 0 obj\n<< /Length {content.Length} >>\nstream\n{content}endstream\nendobj\n");

        var xrefPos = cursor;
        var xref = new StringBuilder();
        xref.Append("xref\n0 7\n");
        xref.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            xref.Append($"{offset:D10} 00000 n \n");
        }

        xref.Append("0000000000 65535 f \n");
        AddText(xref.ToString());
        AddText($"trailer\n<< /Size 7 /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");

        using var output = File.Create(path);
        foreach (var part in parts)
        {
            output.Write(part);
        }
    }

    private static void WriteStreamPdf(string path, byte[] payload, string dictionary, int? indirectLength = null)
    {
        var parts = new List<byte[]>();
        var offsets = new SortedDictionary<int, long>();
        long cursor = 0;

        void Add(byte[] bytes)
        {
            parts.Add(bytes);
            cursor += bytes.Length;
        }

        void AddText(string text) => Add(Encoding.ASCII.GetBytes(text));

        void AddObject(int number, string text, byte[]? raw = null, string? suffix = null)
        {
            offsets[number] = cursor;
            AddText(text);
            if (raw != null)
            {
                Add(raw);
            }

            if (suffix != null)
            {
                AddText(suffix);
            }
        }

        AddText("%PDF-1.4\n");
        AddObject(1, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        AddObject(2, "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        AddObject(3, "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>\nendobj\n");
        AddObject(4, $"4 0 obj\n{dictionary}\nstream\n", payload, "\nendstream\nendobj\n");
        if (indirectLength.HasValue)
        {
            AddObject(6, $"6 0 obj\n{indirectLength.Value}\nendobj\n");
        }

        var size = offsets.Keys.Max() + 1;
        var xrefPos = cursor;
        var xref = new StringBuilder();
        xref.Append($"xref\n0 {size}\n");
        xref.Append("0000000000 65535 f \n");
        for (var number = 1; number < size; number++)
        {
            xref.Append(offsets.TryGetValue(number, out var offset)
                ? $"{offset:D10} 00000 n \n"
                : "0000000000 65535 f \n");
        }

        AddText(xref.ToString());
        AddText($"trailer\n<< /Size {size} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");

        using var output = File.Create(path);
        foreach (var part in parts)
        {
            output.Write(part);
        }
    }

    private static byte[] InflateStreams(byte[] pdf)
    {
        using var inflated = new MemoryStream();
        var cursor = 0;
        while (cursor < pdf.Length)
        {
            var at = pdf.AsSpan(cursor).IndexOf("stream"u8);
            if (at < 0)
            {
                break;
            }

            var data = cursor + at + "stream"u8.Length;
            if (data < pdf.Length && pdf[data] == (byte)'\r') data++;
            if (data < pdf.Length && pdf[data] == (byte)'\n') data++;
            var endRelative = pdf.AsSpan(data).IndexOf("endstream"u8);
            if (endRelative < 0)
            {
                break;
            }

            var raw = pdf[data..(data + endRelative)];
            while (raw.Length > 0 && raw[^1] is (byte)'\n' or (byte)'\r')
            {
                raw = raw[..^1];
            }

            if (!TryInflate(raw, zlib: true, inflated))
            {
                TryInflate(raw, zlib: false, inflated);
            }

            cursor = data + endRelative + "endstream"u8.Length;
        }

        return inflated.ToArray();
    }

    private static bool TryInflate(byte[] raw, bool zlib, MemoryStream inflated)
    {
        try
        {
            using var input = new MemoryStream(raw);
            using Stream decoder = zlib
                ? new ZLibStream(input, CompressionMode.Decompress)
                : new DeflateStream(input, CompressionMode.Decompress);
            var before = inflated.Length;
            decoder.CopyTo(inflated);
            return inflated.Length > before;
        }
        catch
        {
            return false;
        }
    }
}
