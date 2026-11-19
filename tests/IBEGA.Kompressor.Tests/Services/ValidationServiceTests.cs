using PdfSharp.Pdf;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

/// <summary>
/// Tests para ValidationService.
/// Verifica hashing SHA-256, validación de tamaño, validación de cabeceras y generación de reportes.
/// </summary>
public sealed class ValidationServiceTests : IDisposable
{
    private readonly string _testDir;
    private readonly ValidationService _sut;

    public ValidationServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), $"IBEGA-Validation-Test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_testDir);
        _sut = new ValidationService();
    }

    // ── Hash Tests ──

    [Fact]
    public async Task ComputeHashAsync_ReturnsSameHashForSameContent()
    {
        // Arrange
        var file1 = CreateTestFile("test1.txt", "Hello, IBEGA!");
        var file2 = CreateTestFile("test2.txt", "Hello, IBEGA!");

        // Act
        var hash1 = await _sut.ComputeHashAsync(file1);
        var hash2 = await _sut.ComputeHashAsync(file2);

        // Assert
        Assert.Equal(hash1, hash2);
    }

    [Fact]
    public async Task ComputeHashAsync_ReturnsDifferentHashForDifferentContent()
    {
        var file1 = CreateTestFile("a.txt", "Content A");
        var file2 = CreateTestFile("b.txt", "Content B");

        var hash1 = await _sut.ComputeHashAsync(file1);
        var hash2 = await _sut.ComputeHashAsync(file2);

        Assert.NotEqual(hash1, hash2);
    }

    [Fact]
    public async Task ComputeHashAsync_ThrowsOnMissingFile()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => _sut.ComputeHashAsync(Path.Combine(_testDir, "nonexistent.txt")));
    }

    [Fact]
    public async Task ComputeHashAsync_ReturnsHexString()
    {
        var file = CreateTestFile("hex.txt", "test");
        var hash = await _sut.ComputeHashAsync(file);

        Assert.Matches("^[0-9a-f]{64}$", hash); // SHA-256 = 64 hex chars
    }

    // ── Size Validation Tests ──

    [Fact]
    public void ValidateSize_ReturnsTrueForNonEmptyFile()
    {
        var file = CreateTestFile("nonempty.txt", "content");
        Assert.True(_sut.ValidateSize(file));
    }

    [Fact]
    public void ValidateSize_ReturnsFalseForEmptyFile()
    {
        var file = CreateTestFile("empty.txt", "");
        Assert.False(_sut.ValidateSize(file));
    }

    [Fact]
    public void ValidateSize_ReturnsFalseForNonExistentFile()
    {
        Assert.False(_sut.ValidateSize(Path.Combine(_testDir, "missing.txt")));
    }

    // ── Header Validation Tests ──

    [Fact]
    public async Task ValidateHeadersAsync_ReturnsTrueForPdfHeaders()
    {
        var file = CreateTestFileWithBytes("test.pdf", [0x25, 0x50, 0x44, 0x46, 0x2D]);
        Assert.True(await _sut.ValidateHeadersAsync(file, FileCategory.Pdf));
    }

    [Fact]
    public async Task ValidateHeadersAsync_ReturnsTrueForJpegHeaders()
    {
        var file = CreateTestFileWithBytes("test.jpg", [0xFF, 0xD8, 0xFF, 0xE0]);
        Assert.True(await _sut.ValidateHeadersAsync(file, FileCategory.Image));
    }

    [Fact]
    public async Task ValidateHeadersAsync_ReturnsTrueForPngHeaders()
    {
        var file = CreateTestFileWithBytes("test.png", [0x89, 0x50, 0x4E, 0x47]);
        Assert.True(await _sut.ValidateHeadersAsync(file, FileCategory.Image));
    }

    [Fact]
    public async Task ValidateHeadersAsync_ReturnsTrueForIbkHeaders()
    {
        var file = CreateTestFileWithBytes("test.ibk", [0x49, 0x42, 0x4B, 0x31, 0x01]);
        Assert.True(await _sut.ValidateHeadersAsync(file, FileCategory.Archive));
    }

    [Fact]
    public async Task ValidateHeadersAsync_ReturnsFalseForWrongHeaders()
    {
        var file = CreateTestFileWithBytes("fake.pdf", [0xFF, 0xD8, 0xFF]); // JPEG headers in .pdf
        Assert.False(await _sut.ValidateHeadersAsync(file, FileCategory.Pdf));
    }

    [Fact]
    public async Task ValidateHeadersAsync_ReturnsTrueForUnknownCategory()
    {
        var file = CreateTestFile("unknown.xyz", "random content");
        Assert.True(await _sut.ValidateHeadersAsync(file, FileCategory.Unknown));
    }

    // ── Report Generation Tests ──

    [Fact]
    public async Task GenerateReportAsync_ValidFile_ReturnsValidReport()
    {
        var file = Path.Combine(_testDir, "valid.pdf");
        PdfFixtures.WriteMinimal(file);

        var report = await _sut.GenerateReportAsync(file, FileCategory.Pdf);

        Assert.True(report.IsValid, string.Join("; ", report.Issues));
        Assert.True(report.HasValidSize);
        Assert.True(report.HasValidHeaders);
        Assert.NotNull(report.Sha256Hash);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public async Task GenerateReportAsync_PdfMagicOnly_RejectsMissingStructure()
    {
        var file = CreateTestFileWithBytes("magic.pdf", "%PDF-1.4\n"u8.ToArray());

        var report = await _sut.GenerateReportAsync(file, FileCategory.Pdf);

        Assert.False(report.IsValid);
        Assert.True(report.HasValidHeaders);
        Assert.Contains(report.Issues, issue => issue.Contains("startxref", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GenerateReportAsync_PdfMissingTrailer_IsInvalid()
    {
        var file = Path.Combine(_testDir, "no-trailer.pdf");
        PdfFixtures.WriteMissingTrailer(file);

        var report = await _sut.GenerateReportAsync(file, FileCategory.Pdf);

        Assert.False(report.IsValid);
        Assert.Contains(report.Issues, issue => issue.Contains("xref", StringComparison.OrdinalIgnoreCase)
            || issue.Contains("trailer", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GenerateReportAsync_PdfDuplicateObjectHeader_IsInvalid()
    {
        var file = Path.Combine(_testDir, "duplicate.pdf");
        PdfFixtures.WriteDuplicateObjectHeader(file);

        var report = await _sut.GenerateReportAsync(file, FileCategory.Pdf);

        Assert.False(report.IsValid);
        Assert.Contains(report.Issues, issue => issue.Contains("duplicada", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TryValidate_PdfSharpDocument_AcceptsClassicXref()
    {
        var file = Path.Combine(_testDir, "pdfsharp.pdf");
        using (var document = new PdfDocument())
        {
            document.Info.Title = "Probe";
            document.Info.Author = "IBEGA";
            document.AddPage();
            document.Save(file);
        }

        var bytes = File.ReadAllBytes(file);
        Assert.True(PdfDocumentStructure.TryValidate(bytes, out var error), error);
    }

    [Fact]
    public async Task GenerateReportAsync_PdfGenerationMismatch_IsInvalid()
    {
        var file = Path.Combine(_testDir, "mismatch.pdf");
        PdfFixtures.WriteGenerationMismatch(file);

        var report = await _sut.GenerateReportAsync(file, FileCategory.Pdf);

        Assert.False(report.IsValid);
        Assert.Contains(report.Issues, issue => issue.Contains("xref", StringComparison.OrdinalIgnoreCase)
            || issue.Contains("cabecera", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GenerateReportAsync_EmptyFile_ReturnsInvalidReport()
    {
        var file = CreateTestFile("empty.pdf", "");

        var report = await _sut.GenerateReportAsync(file, FileCategory.Pdf);

        Assert.False(report.IsValid);
        Assert.Contains(report.Issues, i => i.Contains("vacío"));
    }

    [Fact]
    public async Task GenerateReportAsync_MissingFile_ReturnsInvalidReport()
    {
        var report = await _sut.GenerateReportAsync(
            Path.Combine(_testDir, "missing.pdf"), FileCategory.Pdf);

        Assert.False(report.IsValid);
        Assert.Contains(report.Issues, i => i.Contains("no existe"));
    }

    // ── Helpers ──

    private string CreateTestFile(string name, string content)
    {
        var path = Path.Combine(_testDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private string CreateTestFileWithBytes(string name, byte[] bytes)
    {
        var path = Path.Combine(_testDir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, recursive: true);
            }
        }
        catch { /* cleanup best-effort */ }
    }
}
