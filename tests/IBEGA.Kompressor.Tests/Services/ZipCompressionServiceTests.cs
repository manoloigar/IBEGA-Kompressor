using System.IO.Compression;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;
using Xunit;

namespace IBEGA.Kompressor.Tests.Services;

public class ZipCompressionServiceTests : IDisposable
{
    private readonly ZipCompressionService _service;
    private readonly string _testDir;
    private readonly string _outputDir;

    public ZipCompressionServiceTests()
    {
        _service = new ZipCompressionService();
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_Tests", Guid.NewGuid().ToString());
        _outputDir = Path.Combine(Path.GetTempPath(), "IBEGA_Tests_Out", Guid.NewGuid().ToString());

        Directory.CreateDirectory(_testDir);
        Directory.CreateDirectory(_outputDir);
    }

    [Fact]
    public async Task CompressAsync_SingleFile_CreatesValidZip()
    {
        // Arrange
        var filePath = Path.Combine(_testDir, "file1.txt");
        await File.WriteAllTextAsync(filePath, "Hello World");

        var outputPath = Path.Combine(_outputDir, "output.zip");

        // Act
        var result = await _service.CompressAsync(
            [filePath], 
            outputPath, 
            CompressionOptions.Default);

        // Assert
        Assert.True(result.Success);
        Assert.True(File.Exists(outputPath));

        using var archive = ZipFile.OpenRead(outputPath);
        Assert.Single(archive.Entries);
        Assert.Equal("file1.txt", archive.Entries[0].Name);
    }

    [Fact]
    public async Task CompressAsync_MultipleFiles_CreatesValidZip()
    {
        // Arrange
        var file1 = Path.Combine(_testDir, "file1.txt");
        var file2 = Path.Combine(_testDir, "file2.txt");
        await File.WriteAllTextAsync(file1, "File 1");
        await File.WriteAllTextAsync(file2, "File 2");

        var outputPath = Path.Combine(_outputDir, "output.zip");

        // Act
        var result = await _service.CompressAsync(
            [file1, file2], 
            outputPath, 
            CompressionOptions.Default);

        // Assert
        Assert.True(result.Success);

        using var archive = ZipFile.OpenRead(outputPath);
        Assert.Equal(2, archive.Entries.Count);
    }

    [Fact]
    public async Task CompressAsync_FilesWithSameName_PreservesBothFiles()
    {
        var firstDirectory = Path.Combine(_testDir, "first");
        var secondDirectory = Path.Combine(_testDir, "second");
        Directory.CreateDirectory(firstDirectory);
        Directory.CreateDirectory(secondDirectory);

        var firstFile = Path.Combine(firstDirectory, "invoice.txt");
        var secondFile = Path.Combine(secondDirectory, "invoice.txt");
        await File.WriteAllTextAsync(firstFile, "first invoice");
        await File.WriteAllTextAsync(secondFile, "second invoice");

        var outputPath = Path.Combine(_outputDir, "output.zip");

        var result = await _service.CompressAsync(
            [firstFile, secondFile],
            outputPath,
            CompressionOptions.Default);

        Assert.True(result.Success);

        using var archive = ZipFile.OpenRead(outputPath);
        Assert.Equal(2, archive.Entries.Count);
        Assert.Contains(archive.Entries, entry => entry.FullName == "invoice.txt");
        Assert.Contains(archive.Entries, entry => entry.FullName == "invoice_1.txt");
    }

    [Fact]
    public async Task CompressAsync_Directory_PreservesStructure()
    {
        // Arrange
        var rootDir = Path.Combine(_testDir, "root");
        var subDir = Path.Combine(rootDir, "sub");
        Directory.CreateDirectory(subDir);

        await File.WriteAllTextAsync(Path.Combine(rootDir, "root_file.txt"), "Root");
        await File.WriteAllTextAsync(Path.Combine(subDir, "sub_file.txt"), "Sub");

        var outputPath = Path.Combine(_outputDir, "output.zip");

        // Act
        var result = await _service.CompressAsync(
            [rootDir], 
            outputPath, 
            CompressionOptions.Default);

        // Assert
        Assert.True(result.Success);

        using var archive = ZipFile.OpenRead(outputPath);
        Assert.Equal(2, archive.Entries.Count);
        
        var entryNames = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("root/root_file.txt", entryNames);
        Assert.Contains("root/sub/sub_file.txt", entryNames);
    }

    [Fact]
    public async Task CompressAsync_EmptyInputPaths_ReturnsFailure()
    {
        // Act
        var result = await _service.CompressAsync(
            Array.Empty<string>(), 
            "out.zip", 
            CompressionOptions.Default);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("No se proporcionaron archivos", result.ErrorMessage);
    }

    [Fact]
    public async Task CompressAsync_NonExistentFile_ReturnsFailure()
    {
        // Act
        var result = await _service.CompressAsync(
            [Path.Combine(_testDir, "not_exists.txt")], 
            Path.Combine(_outputDir, "out.zip"), 
            CompressionOptions.Default);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("La ruta de entrada no existe", result.ErrorMessage);
    }

    [Fact]
    public async Task CompressAsync_Cancelled_ReturnsFailure()
    {
        // Arrange
        var filePath = Path.Combine(_testDir, "file1.txt");
        await File.WriteAllTextAsync(filePath, "Hello World");
        var outputPath = Path.Combine(_outputDir, "output.zip");

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Cancelar inmediatamente

        // Act
        var result = await _service.CompressAsync(
            [filePath], 
            outputPath, 
            CompressionOptions.Default,
            cts.Token);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("cancelada por el usuario", result.ErrorMessage);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_testDir)) Directory.Delete(_testDir, true); } catch { }
        try { if (Directory.Exists(_outputDir)) Directory.Delete(_outputDir, true); } catch { }
    }
}
