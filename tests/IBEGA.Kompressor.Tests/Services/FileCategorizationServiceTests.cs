using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

/// <summary>
/// Tests para FileCategorizationService.
/// Verifica detección por extensión y confirmación por magic bytes.
/// </summary>
public sealed class FileCategorizationServiceTests : IDisposable
{
    private readonly string _testDir;
    private readonly FileCategorizationService _sut;

    public FileCategorizationServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), $"IBEGA-Categorization-Test-{Guid.NewGuid()}");
        Directory.CreateDirectory(_testDir);
        var validationService = new ValidationService();
        _sut = new FileCategorizationService(validationService);
    }

    [Theory]
    [InlineData(".pdf", new byte[] { 0x25, 0x50, 0x44, 0x46 }, FileCategory.Pdf)]
    [InlineData(".jpg", new byte[] { 0xFF, 0xD8, 0xFF }, FileCategory.Image)]
    [InlineData(".jpeg", new byte[] { 0xFF, 0xD8, 0xFF }, FileCategory.Image)]
    [InlineData(".png", new byte[] { 0x89, 0x50, 0x4E, 0x47 }, FileCategory.Image)]
    [InlineData(".bmp", new byte[] { 0x42, 0x4D }, FileCategory.Image)]
    [InlineData(".webp", new byte[] { 0x52, 0x49, 0x46, 0x46 }, FileCategory.Image)]
    [InlineData(".tif", new byte[] { 0x49, 0x49, 0x2A, 0x00 }, FileCategory.Image)]
    [InlineData(".zip", new byte[] { 0x50, 0x4B, 0x03, 0x04 }, FileCategory.Archive)]
    [InlineData(".docx", new byte[] { 0x50, 0x4B, 0x03, 0x04 }, FileCategory.Office)]
    [InlineData(".xlsx", new byte[] { 0x50, 0x4B, 0x03, 0x04 }, FileCategory.Office)]
    [InlineData(".pptx", new byte[] { 0x50, 0x4B, 0x03, 0x04 }, FileCategory.Office)]
    public async Task CategorizeAsync_CorrectExtensionAndHeaders_ReturnsCorrectCategory(
        string extension, byte[] magicBytes, FileCategory expected)
    {
        var file = CreateTestFileWithBytes($"test{extension}", magicBytes);

        var result = await _sut.CategorizeAsync(file);

        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task CategorizeAsync_UnknownExtension_ReturnsUnknown()
    {
        var file = CreateTestFile("test.xyz", "random data");

        var result = await _sut.CategorizeAsync(file);

        Assert.Equal(FileCategory.Unknown, result);
    }

    [Fact]
    public async Task CategorizeAsync_WrongHeaders_ReturnsUnknown()
    {
        // Extension says PDF but headers say JPEG
        var file = CreateTestFileWithBytes("fake.pdf", [0xFF, 0xD8, 0xFF]);

        var result = await _sut.CategorizeAsync(file);

        Assert.Equal(FileCategory.Unknown, result);
    }

    [Fact]
    public async Task CategorizeAsync_MissingFile_ThrowsFileNotFoundException()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => _sut.CategorizeAsync(Path.Combine(_testDir, "missing.pdf")));
    }

    [Fact]
    public void IsCategorySupported_Unknown_ReturnsFalse()
    {
        Assert.False(_sut.IsCategorySupported(FileCategory.Unknown));
    }

    [Theory]
    [InlineData(FileCategory.Pdf)]
    [InlineData(FileCategory.Image)]
    [InlineData(FileCategory.Archive)]
    [InlineData(FileCategory.Office)]
    public void IsCategorySupported_KnownCategory_ReturnsTrue(FileCategory category)
    {
        Assert.True(_sut.IsCategorySupported(category));
    }

    [Fact]
    public void GetSupportedExtensions_Image_ReturnsExpectedExtensions()
    {
        var extensions = _sut.GetSupportedExtensions(FileCategory.Image);

        Assert.Contains(".jpg", extensions);
        Assert.Contains(".jpeg", extensions);
        Assert.Contains(".png", extensions);
        Assert.Contains(".webp", extensions);
        Assert.Contains(".bmp", extensions);
        Assert.Contains(".tif", extensions);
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
