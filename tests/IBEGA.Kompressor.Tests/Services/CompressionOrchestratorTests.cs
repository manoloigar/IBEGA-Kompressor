using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

/// <summary>
/// Tests para CompressionOrchestrator.
/// Verifica el pipeline completo: categorizar → temp → comprimir → validar → entregar.
/// </summary>
public sealed class CompressionOrchestratorTests : IDisposable
{
    private readonly string _testDir;
    private readonly string _outputDir;
    private readonly TempFileManager _tempFileManager;
    private readonly ValidationService _validationService;
    private readonly FileCategorizationService _categorizationService;
    private readonly PassthroughCompressionService _passthroughService;
    private readonly CompressionOrchestrator _sut;

    public CompressionOrchestratorTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), $"IBEGA-Orchestrator-Test-{Guid.NewGuid()}");
        _outputDir = Path.Combine(_testDir, "output");
        Directory.CreateDirectory(_testDir);
        Directory.CreateDirectory(_outputDir);

        _tempFileManager = new TempFileManager(Path.Combine(_testDir, "temp"));
        _validationService = new ValidationService();
        _categorizationService = new FileCategorizationService(_validationService);
        _passthroughService = new PassthroughCompressionService();

        _sut = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            Array.Empty<ICompressionService>(),
            _passthroughService);
    }

    [Fact]
    public async Task ProcessAsync_ValidFile_CompletesSuccessfully()
    {
        // Arrange
        var inputPath = CreateTestFile("input.txt", "Hello, IBEGA Kompressor!");
        var outputPath = Path.Combine(_outputDir, "output_compressed.txt");
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = outputPath };

        // Act
        var result = await _sut.ProcessAsync(job);

        // Assert
        Assert.True(result.Success);
        Assert.True(File.Exists(outputPath));
        Assert.Equal(CompressionJobStatus.Completed, job.Status);
    }

    [Fact]
    public async Task ProcessAsync_OriginalFileNotModified()
    {
        // Arrange
        var content = "This content must remain unchanged!";
        var inputPath = CreateTestFile("original.txt", content);
        var originalHash = await _validationService.ComputeHashAsync(inputPath);
        var outputPath = Path.Combine(_outputDir, "original_compressed.txt");
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = outputPath };

        // Act
        await _sut.ProcessAsync(job);

        // Assert - el archivo original no fue modificado
        var afterHash = await _validationService.ComputeHashAsync(inputPath);
        Assert.Equal(originalHash, afterHash);
        Assert.Equal(content, await File.ReadAllTextAsync(inputPath));
    }

    [Fact]
    public async Task ProcessAsync_TemporaryFilesCleanedUp()
    {
        // Arrange
        var inputPath = CreateTestFile("temp_test.txt", "temp file test");
        var outputPath = Path.Combine(_outputDir, "temp_test_compressed.txt");
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = outputPath };

        // Act
        await _sut.ProcessAsync(job);

        // Assert - no hay archivos en el directorio temporal
        var tempFiles = Directory.GetFiles(_tempFileManager.TempDirectory);
        Assert.Empty(tempFiles);
    }

    [Fact]
    public async Task ProcessAsync_ResultHasCorrectHashes()
    {
        // Arrange
        var inputPath = CreateTestFile("hash_test.txt", "Hash verification content");
        var outputPath = Path.Combine(_outputDir, "hash_test_compressed.txt");
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = outputPath };

        // Act
        var result = await _sut.ProcessAsync(job);

        // Assert
        Assert.NotNull(result.OriginalHash);
        Assert.NotNull(result.CompressedHash);
        Assert.NotEmpty(result.OriginalHash!);
        Assert.NotEmpty(result.CompressedHash!);
    }

    [Fact]
    public async Task ProcessAsync_ResultHasCorrectSizes()
    {
        // Arrange
        var content = "Size verification content for IBEGA";
        var inputPath = CreateTestFile("size_test.txt", content);
        var outputPath = Path.Combine(_outputDir, "size_test_compressed.txt");
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = outputPath };

        // Act
        var result = await _sut.ProcessAsync(job);

        // Assert (passthrough = same size)
        Assert.Equal(result.OriginalSizeBytes, result.CompressedSizeBytes);
        Assert.True(result.OriginalSizeBytes > 0);
    }

    [Fact]
    public async Task ProcessAsync_NonExistentInputFile_ReturnsFailed()
    {
        // Arrange
        var job = new CompressionJob
        {
            InputPaths = [Path.Combine(_testDir, "nonexistent.txt")],
            OutputPath = Path.Combine(_outputDir, "output.txt")
        };

        // Act
        var result = await _sut.ProcessAsync(job);

        // Assert
        Assert.False(result.Success);
        Assert.Equal(CompressionJobStatus.Failed, job.Status);
    }

    [Fact]
    public async Task ProcessAsync_CancellationRequested_ReturnsCancelled()
    {
        // Arrange
        var inputPath = CreateTestFile("cancel_test.txt", "cancel me");
        var outputPath = Path.Combine(_outputDir, "cancel_compressed.txt");
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = outputPath };
        var cts = new CancellationTokenSource();
        cts.Cancel(); // Cancel immediately

        // Act
        var result = await _sut.ProcessAsync(job, cancellationToken: cts.Token);

        // Assert
        Assert.False(result.Success);
        Assert.Equal(CompressionJobStatus.Cancelled, job.Status);
    }

    [Fact]
    public async Task ProcessAsync_ReportsProgress()
    {
        // Arrange
        var inputPath = CreateTestFile("progress_test.txt", "progress content");
        var outputPath = Path.Combine(_outputDir, "progress_compressed.txt");
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = outputPath };
        var progressValues = new List<double>();
        var progress = new Progress<double>(p => progressValues.Add(p));

        // Act
        await _sut.ProcessAsync(job, progress: progress);

        // Assert - debería haber reportado progreso al menos algunas veces
        // (Progress<T> invoca callbacks de manera asíncrona, así que damos un momento)
        await Task.Delay(100);
        Assert.NotEmpty(progressValues);
    }

    [Fact]
    public async Task ProcessAsync_ParallelSameOutputName_DoesNotCollide()
    {
        var output = Path.Combine(_outputDir, "mismo_compressed.txt");
        var job1 = new CompressionJob
        {
            InputPaths = [CreateTestFile("uno.txt", "uno")],
            OutputPath = output
        };
        var job2 = new CompressionJob
        {
            InputPaths = [CreateTestFile("dos.txt", "dos")],
            OutputPath = output
        };

        var results = await Task.WhenAll(_sut.ProcessAsync(job1), _sut.ProcessAsync(job2));

        Assert.All(results, result => Assert.True(result.Success, result.ErrorMessage));
        Assert.NotEqual(job1.OutputPath, job2.OutputPath);
        Assert.Equal("uno", await File.ReadAllTextAsync(job1.OutputPath));
        Assert.Equal("dos", await File.ReadAllTextAsync(job2.OutputPath));
    }

    [Fact]
    public async Task ProcessAsync_CreatesOutputDirectory()
    {
        // Arrange
        var inputPath = CreateTestFile("dir_test.txt", "dir creation test");
        var nestedOutputDir = Path.Combine(_outputDir, "nested", "subdir");
        var outputPath = Path.Combine(nestedOutputDir, "output.txt");
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = outputPath };

        // Act
        await _sut.ProcessAsync(job);

        // Assert
        Assert.True(Directory.Exists(nestedOutputDir));
        Assert.True(File.Exists(outputPath));
    }

    // ── Helpers ──

    private string CreateTestFile(string name, string content)
    {
        var path = Path.Combine(_testDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        _tempFileManager.Dispose();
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
