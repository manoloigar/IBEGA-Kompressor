using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

/// <summary>
/// Tests para TempFileManager.
/// Verifica creación, tracking, limpieza y eliminación de archivos temporales.
/// </summary>
public sealed class TempFileManagerTests : IDisposable
{
    private readonly string _testTempDir;
    private readonly TempFileManager _sut;

    public TempFileManagerTests()
    {
        _testTempDir = Path.Combine(Path.GetTempPath(), $"IBEGA-Test-{Guid.NewGuid()}");
        _sut = new TempFileManager(_testTempDir);
    }

    [Fact]
    public void CreateTempFile_CreatesFileWithCorrectExtension()
    {
        // Act
        var path = _sut.CreateTempFile(".pdf");

        // Assert
        Assert.True(File.Exists(path));
        Assert.Equal(".pdf", Path.GetExtension(path));
        Assert.StartsWith(_testTempDir, path);
    }

    [Fact]
    public void CreateTempFile_NormalizesExtensionWithoutDot()
    {
        // Act
        var path = _sut.CreateTempFile("jpg");

        // Assert
        Assert.Equal(".jpg", Path.GetExtension(path));
    }

    [Fact]
    public void CreateTempFile_CreatesUniqueFiles()
    {
        // Act
        var path1 = _sut.CreateTempFile(".txt");
        var path2 = _sut.CreateTempFile(".txt");

        // Assert
        Assert.NotEqual(path1, path2);
    }

    [Fact]
    public void CreateTempFile_ThrowsOnEmptyExtension()
    {
        Assert.Throws<ArgumentException>(() => _sut.CreateTempFile(""));
    }

    [Fact]
    public void DeleteTempFile_DeletesExistingFile()
    {
        // Arrange
        var path = _sut.CreateTempFile(".tmp");
        Assert.True(File.Exists(path));

        // Act
        var result = _sut.DeleteTempFile(path);

        // Assert
        Assert.True(result);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void DeleteTempFile_ReturnsTrueForNonExistentFile()
    {
        // Act
        var result = _sut.DeleteTempFile(Path.Combine(_testTempDir, "nonexistent.tmp"));

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void CleanupOrphans_RemovesAllFiles()
    {
        // Arrange
        _sut.CreateTempFile(".tmp");
        _sut.CreateTempFile(".tmp");
        _sut.CreateTempFile(".pdf");

        // Act
        var count = _sut.CleanupOrphans();

        // Assert
        Assert.Equal(3, count);
        Assert.Empty(Directory.GetFiles(_testTempDir));
    }

    [Fact]
    public void Dispose_CleansUpTrackedFiles()
    {
        // Arrange
        var path1 = _sut.CreateTempFile(".tmp");
        var path2 = _sut.CreateTempFile(".pdf");

        // Act
        _sut.Dispose();

        // Assert
        Assert.False(File.Exists(path1));
        Assert.False(File.Exists(path2));
    }

    [Fact]
    public void TempDirectory_ReturnsConfiguredPath()
    {
        Assert.Equal(_testTempDir, _sut.TempDirectory);
    }

    public void Dispose()
    {
        _sut.Dispose();
        try
        {
            if (Directory.Exists(_testTempDir))
            {
                Directory.Delete(_testTempDir, recursive: true);
            }
        }
        catch { /* cleanup best-effort */ }
    }
}
