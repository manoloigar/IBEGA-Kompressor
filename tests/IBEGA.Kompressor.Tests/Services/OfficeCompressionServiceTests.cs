using System.IO.Compression;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public class OfficeCompressionServiceTests : IDisposable
{
    private readonly OfficeCompressionService _service = new();
    private readonly string _testDir;

    public OfficeCompressionServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_OfficeTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, true);
        }
    }

    private string CreateMinimalOfficeFile(string extension, bool withMacro = false, bool encrypted = false, CompressionLevel level = CompressionLevel.NoCompression)
    {
        var path = Path.Combine(_testDir, $"test_{Guid.NewGuid():N}{extension}");
        using (var fs = new FileStream(path, FileMode.Create))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            // Entradas básicas obligatorias para OOXML
            var contentTypesEntry = archive.CreateEntry("[Content_Types].xml", level);
            using (var stream = contentTypesEntry.Open())
            using (var writer = new StreamWriter(stream))
            {
                // Un poco de relleno para que la compresión "óptima" logre reducirlo si usamos NoCompression
                var dummyContent = string.Concat(Enumerable.Repeat("<Type>DummyData</Type>", 100));
                writer.Write($"<Types>{dummyContent}</Types>");
            }

            string mainDocPath = extension.ToLowerInvariant() switch
            {
                ".docx" => "word/document.xml",
                ".xlsx" => "xl/workbook.xml",
                ".pptx" => "ppt/presentation.xml",
                _ => "word/document.xml"
            };

            var mainDocEntry = archive.CreateEntry(mainDocPath, level);
            using (var stream = mainDocEntry.Open())
            using (var writer = new StreamWriter(stream))
            {
                writer.Write("<Root>Document Data</Root>");
            }

            if (withMacro)
            {
                var macroEntry = archive.CreateEntry("vbaProject.bin", level);
                using (var stream = macroEntry.Open())
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write("MACRO BINARY");
                }
            }

            if (encrypted)
            {
                var encryptEntry = archive.CreateEntry("EncryptionInfo", level);
                using (var stream = encryptEntry.Open())
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write("ENCRYPTED");
                }
            }
        }
        return path;
    }

    [Fact]
    public void SupportedCategory_IsOffice()
    {
        Assert.Equal(FileCategory.Office, _service.SupportedCategory);
    }

    [Theory]
    [InlineData(".docx")]
    [InlineData(".xlsx")]
    [InlineData(".pptx")]
    [InlineData(".DOCX")]
    public void CanProcess_ValidExtensions_ReturnsTrue(string extension)
    {
        Assert.True(_service.CanProcess($"file{extension}"));
    }

    [Theory]
    [InlineData(".pdf")]
    [InlineData(".jpg")]
    [InlineData(".zip")]
    public void CanProcess_InvalidExtensions_ReturnsFalse(string extension)
    {
        Assert.False(_service.CanProcess($"file{extension}"));
    }

    [Fact]
    public async Task CompressAsync_ValidOfficeFile_ReducesSizeAndPreservesInternalContent()
    {
        // 1. Arrange: Crear un archivo con "NoCompression" para que la recompresión "Optimal" funcione y reduzca tamaño
        var inputPath = CreateMinimalOfficeFile(".docx", level: CompressionLevel.NoCompression);
        var outputPath = Path.Combine(_testDir, "out.docx");

        // 2. Act
        var result = await _service.CompressAsync([inputPath], outputPath, CompressionOptions.Default);

        // 3. Assert - Resultado exitoso y tamaño menor
        Assert.True(result.Success, "La compresión debió ser exitosa.");
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes, "El tamaño no se redujo.");
        Assert.True(File.Exists(outputPath), "El archivo de salida debe existir.");

        // Verificar que el contenido interno se preservó (ambas entradas originales existen)
        using var fs = new FileStream(outputPath, FileMode.Open, FileAccess.Read);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
        Assert.NotNull(archive.GetEntry("[Content_Types].xml"));
        Assert.NotNull(archive.GetEntry("word/document.xml"));
    }

    [Fact]
    public async Task CompressAsync_ResultNotSmaller_ReturnsSkippedAndDeletesOutput()
    {
        // 1. Arrange: Crear un archivo con compresión óptima para que recomprimirlo no logre reducir tamaño
        var inputPath = CreateMinimalOfficeFile(".xlsx", level: CompressionLevel.SmallestSize);
        var outputPath = Path.Combine(_testDir, "out_skipped.xlsx");
        File.WriteAllText(outputPath, "dummy_temp"); // Simular temp existente

        // 2. Act
        var result = await _service.CompressAsync([inputPath], outputPath, CompressionOptions.Default);

        // 3. Assert
        Assert.False(result.Success, "No debe ser success si no se redujo el tamaño.");
        Assert.True(result.WasSkipped, "Debe estar en estado Skipped.");
        Assert.False(File.Exists(outputPath), "El archivo de salida temporal debió eliminarse.");
    }

    [Fact]
    public async Task CompressAsync_WithMacro_ReturnsFailureAndDeletesOutput()
    {
        var inputPath = CreateMinimalOfficeFile(".pptx", withMacro: true);
        var outputPath = Path.Combine(_testDir, "out_macro.pptx");
        File.WriteAllText(outputPath, "dummy");

        var result = await _service.CompressAsync([inputPath], outputPath, CompressionOptions.Default);

        Assert.False(result.Success);
        Assert.False(result.WasSkipped);
        Assert.Contains("macros", result.ErrorMessage);
        Assert.False(File.Exists(outputPath));
    }

    [Fact]
    public async Task CompressAsync_WithEncryption_ReturnsFailureAndDeletesOutput()
    {
        var inputPath = CreateMinimalOfficeFile(".docx", encrypted: true);
        var outputPath = Path.Combine(_testDir, "out_enc.docx");
        File.WriteAllText(outputPath, "dummy");

        var result = await _service.CompressAsync([inputPath], outputPath, CompressionOptions.Default);

        Assert.False(result.Success);
        Assert.Contains("cifrados o firmados", result.ErrorMessage);
        Assert.False(File.Exists(outputPath));
    }
}
