using System.IO.Compression;
using System.Text;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

/// <summary>
/// Un trabajo con contraseña no puede quedar en el formato especializado (imagen, PDF, Office, ZIP):
/// esos motores no cifran. La salida tiene que ser un IBK cifrado, o un rechazo explícito.
/// </summary>
public sealed class PasswordEncryptionRoutingTests : IDisposable
{
    private const string Password = "clave-correcta";
    private const string WrongPassword = "clave-incorrecta";

    private readonly string _testDir;
    private readonly TempFileManager _tempFileManager;
    private readonly ValidationService _validationService;
    private readonly FileCategorizationService _categorizationService;
    private readonly IbkContainerCompressionService _ibk = new();

    public PasswordEncryptionRoutingTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_PasswordRouting_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
        _tempFileManager = new TempFileManager(Path.Combine(_testDir, "temp"));
        _validationService = new ValidationService();
        _categorizationService = new FileCategorizationService(_validationService);
    }

    public void Dispose()
    {
        _tempFileManager.Dispose();
        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, true);
        }
    }

    [Theory]
    [InlineData(".jpg")]
    [InlineData(".pdf")]
    [InlineData(".docx")]
    public async Task SingleFile_WithPassword_WritesEncryptedIbk_AndRejectsWrongPassword(string extension)
    {
        var marker = Encoding.UTF8.GetBytes("IBEGA-PLAINTEXT-MARKER-9f3c1a7e0b24d815");
        var inputPath = CreateSingleFile(extension, marker);
        var original = await File.ReadAllBytesAsync(inputPath);
        var requestedOutput = Path.Combine(_testDir, $"salida{extension}");
        var orchestrator = CreateOrchestrator(includeEncryptingContainer: true);
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = requestedOutput };

        var result = await orchestrator.ProcessAsync(
            job,
            CompressionOptions.FromQuality(55, Password));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.EndsWith(".ibk", job.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(requestedOutput, job.OutputPath);
        Assert.False(File.Exists(requestedOutput));
        Assert.True(_ibk.RequiresPassword(job.OutputPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(inputPath));

        var outputBytes = await File.ReadAllBytesAsync(job.OutputPath);
        Assert.Equal("IBK1"u8.ToArray(), outputBytes[..4]);
        Assert.True(outputBytes.AsSpan().IndexOf(marker) < 0);

        var extractDir = Path.Combine(_testDir, "ok" + extension);
        await _ibk.ExtractAsync(job.OutputPath, extractDir, CompressionOptions.FromQuality(55, Password));
        var extracted = Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories).Single();
        Assert.Equal(original, await File.ReadAllBytesAsync(extracted));

        var wrongDir = Path.Combine(_testDir, "wrong" + extension);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            _ibk.ExtractAsync(job.OutputPath, wrongDir, CompressionOptions.FromQuality(55, WrongPassword)));
        Assert.Contains("descifrar", ex.Message);
    }

    [Fact]
    public async Task MultipleFiles_WithPassword_PreferEncryptedIbkOverZip()
    {
        var jpg = CreateSingleFile(".jpg", Encoding.UTF8.GetBytes("marker-jpg-password-batch"));
        var pdf = CreateSingleFile(".pdf", Encoding.UTF8.GetBytes("marker-pdf-password-batch"));
        var requestedOutput = Path.Combine(_testDir, "lote.zip");
        var orchestrator = CreateOrchestrator(includeEncryptingContainer: true);
        var job = new CompressionJob { InputPaths = [jpg, pdf], OutputPath = requestedOutput };

        var result = await orchestrator.ProcessAsync(
            job,
            CompressionOptions.FromQuality(10, Password));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.EndsWith(".ibk", job.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(job.OutputPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        Assert.True(_ibk.RequiresPassword(job.OutputPath));

        var extractDir = Path.Combine(_testDir, "lote-ok");
        await _ibk.ExtractAsync(job.OutputPath, extractDir, CompressionOptions.FromQuality(10, Password));
        var names = Directory.GetFiles(extractDir).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        Assert.Equal(2, names.Length);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _ibk.ExtractAsync(
                job.OutputPath,
                Path.Combine(_testDir, "lote-wrong"),
                CompressionOptions.FromQuality(10, WrongPassword)));
    }

    [Fact]
    public async Task SingleFile_WithPassword_WithoutEncryptingEngine_RefusesAndWritesNothing()
    {
        var inputPath = CreateSingleFile(".jpg", Encoding.UTF8.GetBytes("no-debe-quedar-en-claro"));
        var original = await File.ReadAllBytesAsync(inputPath);
        var requestedOutput = Path.Combine(_testDir, "foto.jpg");
        var orchestrator = CreateOrchestrator(includeEncryptingContainer: false);
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = requestedOutput };

        var result = await orchestrator.ProcessAsync(
            job,
            CompressionOptions.FromQuality(55, Password));

        Assert.False(result.Success);
        Assert.False(result.WasSkipped);
        Assert.Equal(CompressionJobStatus.Failed, job.Status);
        Assert.Contains("No se escribió un archivo en claro", result.ErrorMessage);
        Assert.False(File.Exists(requestedOutput));
        Assert.False(File.Exists(Path.ChangeExtension(requestedOutput, ".zip")));
        Assert.False(File.Exists(Path.ChangeExtension(requestedOutput, ".ibk")));
        Assert.Equal(original, await File.ReadAllBytesAsync(inputPath));
    }

    [Fact]
    public async Task SingleJpeg_WithoutPassword_StaysOnSpecializedEngine()
    {
        var inputPath = CreateSingleFile(".jpg", Encoding.UTF8.GetBytes("sin-clave"));
        var requestedOutput = Path.Combine(_testDir, "plano.jpg");
        var orchestrator = CreateOrchestrator(includeEncryptingContainer: true);
        var job = new CompressionJob { InputPaths = [inputPath], OutputPath = requestedOutput };

        var result = await orchestrator.ProcessAsync(job, CompressionOptions.Default);

        Assert.False(result.Success);
        Assert.EndsWith(".jpg", job.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.False(job.OutputPath.EndsWith(".ibk", StringComparison.OrdinalIgnoreCase));
    }

    private CompressionOrchestrator CreateOrchestrator(bool includeEncryptingContainer)
    {
        var services = new List<ICompressionService>
        {
            new ZipCompressionService(),
            new JpegCompressionService(),
            new PdfCompressionService(),
            new OfficeCompressionService()
        };

        ICompressionService fallback = new ZipCompressionService();
        if (includeEncryptingContainer)
        {
            services.Add(_ibk);
            fallback = _ibk;
        }

        return new CompressionOrchestrator(
            _categorizationService,
            _validationService,
            _tempFileManager,
            services,
            fallback);
    }

    private string CreateSingleFile(string extension, byte[] marker)
    {
        var path = Path.Combine(_testDir, $"origen_{Guid.NewGuid():N}{extension}");
        if (string.Equals(extension, ".docx", StringComparison.OrdinalIgnoreCase))
        {
            WriteOfficePackage(path, marker);
            return path;
        }

        using var content = new MemoryStream();
        if (string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase))
        {
            content.Write(new byte[] { 0xFF, 0xD8, 0xFF });
        }
        else if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            content.Write("%PDF-1.7\n"u8);
        }

        for (var i = 0; i < 80; i++)
        {
            content.Write(marker);
        }

        File.WriteAllBytes(path, content.ToArray());
        return path;
    }

    private static void WriteOfficePackage(string path, byte[] marker)
    {
        using var fs = new FileStream(path, FileMode.Create);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteEntry(archive, "[Content_Types].xml", Encoding.UTF8.GetBytes(new string('C', 4096)));
        var document = Encoding.UTF8.GetBytes("<Root>")
            .Concat(marker)
            .Concat(Encoding.UTF8.GetBytes(new string('D', 4096)))
            .Concat(Encoding.UTF8.GetBytes("</Root>"))
            .ToArray();
        WriteEntry(archive, "word/document.xml", document);
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        using var stream = entry.Open();
        stream.Write(content);
    }
}
