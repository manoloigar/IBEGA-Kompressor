using System.Text;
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
        var header = new byte[4];
        await using var stream = File.OpenRead(output);
        _ = await stream.ReadAsync(header);
        Assert.Equal("%PDF"u8.ToArray(), header);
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
}
