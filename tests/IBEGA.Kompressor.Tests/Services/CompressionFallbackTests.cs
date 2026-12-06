using System.IO.Compression;
using System.Security.Cryptography;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;
using IBEGA.Kompressor.Infrastructure.Services;
using Moq;

namespace IBEGA.Kompressor.Tests.Services;

public class CompressionFallbackTests : IDisposable
{
    private readonly string _testDir;
    private readonly TempFileManager _tempFileManager;
    private readonly FileCategorizationService _categorizationService;
    private readonly ValidationService _validationService;
    private readonly ZipCompressionService _zipCompressionService;

    public CompressionFallbackTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_FallbackTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);

        _tempFileManager = new TempFileManager();
        _validationService = new ValidationService();
        _categorizationService = new FileCategorizationService(_validationService);
        _zipCompressionService = new ZipCompressionService();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, true);
        }
    }

    private string CreateTestFile(string extension, byte[] content)
    {
        var path = Path.Combine(_testDir, $"testfile{extension}");
        File.WriteAllBytes(path, content);
        return path;
    }

    private string GetFileHash(string path)
    {
        using var md5 = MD5.Create();
        using var stream = File.OpenRead(path);
        return BitConverter.ToString(md5.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    [Fact]
    public async Task ProcessAsync_IbkFallback_WritesIbkAndKeepsOriginalBytes()
    {
        var pdfContent = "%PDF-1.7\ncontenido de prueba repetido "u8.ToArray()
            .Concat(Enumerable.Repeat((byte)65, 2048)).ToArray();
        var pdfPath = CreateTestFile(".pdf", pdfContent);
        var originalHash = GetFileHash(pdfPath);

        var ibk = new IbkContainerCompressionService();
        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { ibk },
            ibk);

        var job = new CompressionJob
        {
            InputPaths = [pdfPath],
            OutputPath = Path.Combine(_testDir, "documento.pdf")
        };

        var result = await orchestrator.ProcessAsync(job, CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.EndsWith(".ibk", job.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalHash, GetFileHash(pdfPath));

        var extractDir = Path.Combine(_testDir, "ibk_extracted");
        await ibk.ExtractAsync(job.OutputPath, extractDir, CompressionOptions.Default);
        var extracted = Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories).Single();
        Assert.Equal(originalHash, GetFileHash(extracted));
    }

    [Fact]
    public async Task ProcessAsync_FallbackToZip_GeneratesZipAndKeepsOriginalData()
    {
        // 1. Arrange
        var jpgContent = new byte[] { 0xFF, 0xD8, 0xFF, 1, 2, 3, 4, 5, 6, 7 };
        var pdfContent = "%PDF-1.7\ncontenido de prueba"u8.ToArray();
        var jpgPath = CreateTestFile(".jpg", jpgContent);
        var pdfPath = CreateTestFile(".pdf", pdfContent);

        var originalJpgHash = GetFileHash(jpgPath);
        var originalPdfHash = GetFileHash(pdfPath);

        // Crear Orchestrator con ZipCompressionService como fallback
        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { _zipCompressionService },
            _zipCompressionService);

        var jpgOutput = Path.Combine(_testDir, "foto.jpg"); // Original requested output name
        var pdfOutput = Path.Combine(_testDir, "documento.pdf");

        var jpgJob = new CompressionJob { InputPaths = new[] { jpgPath }, OutputPath = jpgOutput };
        var pdfJob = new CompressionJob { InputPaths = new[] { pdfPath }, OutputPath = pdfOutput };

        // 2. Act
        var resultJpg = await orchestrator.ProcessAsync(jpgJob);
        var resultPdf = await orchestrator.ProcessAsync(pdfJob);

        // 3. Assert - Seleccionar JPG/PDF genera .zip
        Assert.True(resultJpg.Success);
        Assert.True(resultPdf.Success);

        // Comprobar que la extensión final es .zip aunque se solicitara .jpg/.pdf
        Assert.EndsWith(".zip", jpgJob.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".zip", pdfJob.OutputPath, StringComparison.OrdinalIgnoreCase);

        // 4. Assert - Abrir cada ZIP y extraer el original
        var extractedJpgPath = Path.Combine(_testDir, "extracted.jpg");
        ZipFile.ExtractToDirectory(jpgJob.OutputPath, Path.Combine(_testDir, "extracted_jpg"));
        var extractedJpgFile = Directory.GetFiles(Path.Combine(_testDir, "extracted_jpg")).First();
        
        var extractedPdfPath = Path.Combine(_testDir, "extracted.pdf");
        ZipFile.ExtractToDirectory(pdfJob.OutputPath, Path.Combine(_testDir, "extracted_pdf"));
        var extractedPdfFile = Directory.GetFiles(Path.Combine(_testDir, "extracted_pdf")).First();

        // 5. Assert - Comparar hash del archivo extraído contra el original
        var extractedJpgHash = GetFileHash(extractedJpgFile);
        var extractedPdfHash = GetFileHash(extractedPdfFile);

        Assert.Equal(originalJpgHash, extractedJpgHash);
        Assert.Equal(originalPdfHash, extractedPdfHash);

        // 6. Assert - Confirmar que el original no cambió
        Assert.Equal(originalJpgHash, GetFileHash(jpgPath));
        Assert.Equal(originalPdfHash, GetFileHash(pdfPath));
    }

    [Fact]
    public async Task ProcessAsync_Cancellation_DeletesZip()
    {
        // Un ZIP de ceros termina en menos de 5 ms en el runner de Windows,
        // así que CancelAfter perdía la carrera y el trabajo quedaba completado.
        var jpgPath = CreateTestFile(".jpg", [0x01, 0x02, 0x03]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cts = new CancellationTokenSource();
        var compressor = new Mock<ICompressionService>();
        compressor.Setup(x => x.SupportedCategory).Returns(FileCategory.Archive);
        compressor.Setup(x => x.CanProcess(It.IsAny<string>())).Returns(true);
        compressor.Setup(x => x.CompressAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CompressionOptions>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<CompressionProgress>>()))
            .Returns(async (
                IReadOnlyList<string> _,
                string compressedPath,
                CompressionOptions _,
                CancellationToken token,
                IProgress<CompressionProgress>? _) =>
            {
                await File.WriteAllBytesAsync(compressedPath, [1, 2, 3, 4], token);
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return CompressionResult.Successful(compressedPath, 3, 3, string.Empty, string.Empty, TimeSpan.Zero);
            });

        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { compressor.Object },
            compressor.Object);

        var output = Path.Combine(_testDir, "canceled_output.jpg");
        var job = new CompressionJob { InputPaths = [jpgPath], OutputPath = output };

        var running = orchestrator.ProcessAsync(job, cancellationToken: cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        var result = await running;

        Assert.False(result.Success);
        Assert.Equal(CompressionJobStatus.Cancelled, job.Status);

        var possibleZipOutput = Path.ChangeExtension(output, ".zip");
        Assert.False(File.Exists(possibleZipOutput));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task ProcessAsync_SpecificCompressorHasPriorityOverFallback()
    {
        // 1. Arrange
        var jpgPath = CreateTestFile(".jpg", new byte[] { 0xFF, 0xD8, 0xFF, 1, 2, 3 });

        // Crear un mock de un compresor de imágenes específico
        var mockImageCompressor = new Mock<ICompressionService>();
        mockImageCompressor.Setup(x => x.SupportedCategory).Returns(FileCategory.Image);
        mockImageCompressor.Setup(x => x.CanProcess(It.IsAny<string>())).Returns(true);
        mockImageCompressor.Setup(x => x.CompressAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<CompressionOptions>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<CompressionProgress>>()))
            .ReturnsAsync((IReadOnlyList<string> inputs, string output, CompressionOptions opt, CancellationToken ct, IProgress<CompressionProgress> p) => 
            {
                File.WriteAllBytes(output, new byte[] { 0xFF, 0xD8, 0xFF, 9, 9, 9 }); // Simula una imagen JPEG válida
                return CompressionResult.Successful(output, 3, 3, "orig", "comp", TimeSpan.Zero);
            });

        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { mockImageCompressor.Object, _zipCompressionService },
            _zipCompressionService);

        var output = Path.Combine(_testDir, "foto.jpg");
        var job = new CompressionJob { InputPaths = new[] { jpgPath }, OutputPath = output };

        // 2. Act
        var result = await orchestrator.ProcessAsync(job);

        // 3. Assert
        Assert.True(result.Success);
        
        // Como existe un compresor específico para imágenes, el resultado final DEBE mantener la extensión original solicitada
        // y NO cambiarse a .zip.
        Assert.EndsWith(".jpg", job.OutputPath, StringComparison.OrdinalIgnoreCase);
        
        // Verificar que se llamó al servicio especializado y no al fallback
        var outputBytes = File.ReadAllBytes(job.OutputPath);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 9, 9, 9 }, outputBytes);
    }

    [Fact]
    public async Task ProcessAsync_SkippedResult_SetsSkippedStatusAndCreatesNoOutput()
    {
        var jpgPath = CreateTestFile(".jpg", new byte[] { 0xFF, 0xD8, 0xFF, 1, 2, 3 });
        var outputPath = Path.Combine(_testDir, "foto.jpg");
        var mockImageCompressor = new Mock<ICompressionService>();
        mockImageCompressor.Setup(x => x.SupportedCategory).Returns(FileCategory.Image);
        mockImageCompressor.Setup(x => x.CanProcess(It.IsAny<string>())).Returns(true);
        mockImageCompressor
            .Setup(x => x.CompressAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CompressionOptions>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<CompressionProgress>>()))
            .ReturnsAsync(CompressionResult.Skipped("Sin ahorro", 6));

        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { mockImageCompressor.Object, _zipCompressionService },
            _zipCompressionService);
        var job = new CompressionJob { InputPaths = [jpgPath], OutputPath = outputPath };

        var result = await orchestrator.ProcessAsync(job);

        Assert.False(result.Success);
        Assert.True(result.WasSkipped);
        Assert.Equal(CompressionJobStatus.Skipped, job.Status);
        Assert.False(File.Exists(outputPath));
    }

    [Fact]
    public async Task ProcessAsync_RealServicesSelection_JpegUsesServiceAndPngUsesZipFallback()
    {
        // 1. Arrange
        var jpgPath = CreateTestFile(".jpg", new byte[] { 0xFF, 0xD8, 0xFF, 1, 2, 3 });
        var pngPath = CreateTestFile(".png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        var jpgOutput = Path.Combine(_testDir, "out.jpg");
        var pngOutput = Path.Combine(_testDir, "out.png");

        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { new JpegCompressionService(), _zipCompressionService },
            _zipCompressionService);

        var jpgJob = new CompressionJob { InputPaths = [jpgPath], OutputPath = jpgOutput };
        var pngJob = new CompressionJob { InputPaths = [pngPath], OutputPath = pngOutput };

        // 2. Act
        var jpgResult = await orchestrator.ProcessAsync(jpgJob);
        var pngResult = await orchestrator.ProcessAsync(pngJob);

        // 3. Assert - PNG fallbacks to ZIP, so it will succeed and add .zip extension
        Assert.True(pngResult.Success);
        Assert.EndsWith(".zip", pngJob.OutputPath, StringComparison.OrdinalIgnoreCase);

        // JPG uses JpegCompressionService. Since it's a fake JPEG, it will fail,
        // but it PROVES it didn't use ZIP because it doesn't have .zip extension
        Assert.False(jpgResult.Success);
        Assert.EndsWith(".jpg", jpgJob.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(jpgJob.OutputPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ProcessAsync_RealServicesSelection_PngAndPdfKeepOriginalExtension()
    {
        var pngPath = CreateTestFile(".png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var pdfPath = CreateTestFile(".pdf", "%PDF-1.7 not-valid"u8.ToArray());
        var ibk = new IbkContainerCompressionService();
        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { new PngCompressionService(), new PdfCompressionService(), ibk },
            ibk);

        var pngJob = new CompressionJob { InputPaths = [pngPath], OutputPath = Path.Combine(_testDir, "out.png") };
        var pdfJob = new CompressionJob { InputPaths = [pdfPath], OutputPath = Path.Combine(_testDir, "out.pdf") };

        var pngResult = await orchestrator.ProcessAsync(pngJob);
        var pdfResult = await orchestrator.ProcessAsync(pdfJob);

        Assert.False(pngResult.Success);
        Assert.EndsWith(".png", pngJob.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(pngJob.OutputPath.EndsWith(".ibk", StringComparison.OrdinalIgnoreCase));

        Assert.False(pdfResult.Success);
        Assert.EndsWith(".pdf", pdfJob.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(pdfJob.OutputPath.EndsWith(".ibk", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ProcessAsync_RealServicesSelection_OfficeUsesServiceAndNotZipFallback()
    {
        // 1. Arrange
        var docxPath = CreateTestFile(".docx", new byte[] { 0x50, 0x4B, 0x03, 0x04, 0, 0, 0, 0, 0, 0 }); // fake zip
        var docxOutput = Path.Combine(_testDir, "doc.docx");

        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { new OfficeCompressionService(), _zipCompressionService },
            _zipCompressionService);

        var docxJob = new CompressionJob { InputPaths = [docxPath], OutputPath = docxOutput };

        // 2. Act
        var docxResult = await orchestrator.ProcessAsync(docxJob);

        // 3. Assert - DOCX uses OfficeCompressionService. Since it's a fake ZIP, it will fail,
        // but it PROVES it didn't use ZIP fallback because it doesn't have .zip extension
        Assert.False(docxResult.Success);
        Assert.EndsWith(".docx", docxJob.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(docxJob.OutputPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ProcessAsync_RealServicesSelection_BmpUsesPngOutputAndNotIbkFallback()
    {
        var bmpPath = CreateTestFile(".bmp", [0x42, 0x4D, 0x00, 0x00]);
        var ibk = new IbkContainerCompressionService();
        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { new BmpCompressionService(), ibk },
            ibk);

        var job = new CompressionJob
        {
            InputPaths = [bmpPath],
            OutputPath = Path.Combine(_testDir, "photo_compressed.bmp")
        };

        var result = await orchestrator.ProcessAsync(job);

        Assert.False(result.Success);
        Assert.EndsWith(".png", job.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(job.OutputPath.EndsWith(".ibk", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ProcessAsync_RealServicesSelection_WebpStaysWebpAndNotIbkFallback()
    {
        var webpPath = CreateTestFile(".webp", [0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0]);
        var ibk = new IbkContainerCompressionService();
        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { new WebpCompressionService(), ibk },
            ibk);

        var job = new CompressionJob
        {
            InputPaths = [webpPath],
            OutputPath = Path.Combine(_testDir, "photo_compressed.webp")
        };

        var result = await orchestrator.ProcessAsync(job);

        Assert.False(result.Success);
        Assert.EndsWith(".webp", job.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(job.OutputPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));
        Assert.False(job.OutputPath.EndsWith(".ibk", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ProcessAsync_RealServicesSelection_TiffStaysTiffAndNotIbkFallback()
    {
        var tiffPath = CreateTestFile(".tif", [0x49, 0x49, 0x2A, 0x00]);
        var ibk = new IbkContainerCompressionService();
        var orchestrator = new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            new ICompressionService[] { new TiffCompressionService(), ibk },
            ibk);

        var job = new CompressionJob
        {
            InputPaths = [tiffPath],
            OutputPath = Path.Combine(_testDir, "scan_compressed.tif")
        };

        var result = await orchestrator.ProcessAsync(job);

        Assert.False(result.Success);
        Assert.EndsWith(".tif", job.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(job.OutputPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase));
        Assert.False(job.OutputPath.EndsWith(".ibk", StringComparison.OrdinalIgnoreCase));
    }
}
