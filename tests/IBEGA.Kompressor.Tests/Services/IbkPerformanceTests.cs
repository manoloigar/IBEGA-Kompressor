using System.Security.Cryptography;
using System.Text;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class IbkPerformanceTests : IDisposable
{
    private readonly IbkContainerCompressionService _service = new();
    private readonly string _testDir;

    public IbkPerformanceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_IbkPerf_" + Guid.NewGuid().ToString("N"));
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
    public void ZstdWorkerCount_UsesProcessorsWithACap()
    {
        Assert.InRange(IbkContainerCompressionService.ZstdWorkerCount, 1, IbkContainerCompressionService.MaxZstdWorkers);
        Assert.Equal(
            Math.Clamp(Environment.ProcessorCount, 1, IbkContainerCompressionService.MaxZstdWorkers),
            IbkContainerCompressionService.ZstdWorkerCount);
    }

    [Fact]
    public void SelectEntryZstdLevel_StoresPrecompressedAtLevelOne()
    {
        Assert.Equal(1, IbkContainerCompressionService.SelectEntryZstdLevel(10, precompressed: true));
        Assert.Equal(19, IbkContainerCompressionService.SelectEntryZstdLevel(10, precompressed: false));
        Assert.Equal(6, IbkContainerCompressionService.SelectEntryZstdLevel(55, precompressed: false));
    }

    [Fact]
    public void LooksPrecompressed_MatchesExtensionAndEntropy()
    {
        Assert.True(IbkContainerCompressionService.LooksPrecompressed("paquete.nupkg", ReadOnlySpan<byte>.Empty));
        Assert.True(IbkContainerCompressionService.LooksPrecompressed("foto.JPG", ReadOnlySpan<byte>.Empty));
        Assert.True(IbkContainerCompressionService.LooksPrecompressed("clip.mkv", ReadOnlySpan<byte>.Empty));
        Assert.True(IbkContainerCompressionService.LooksPrecompressed("libro.docx", ReadOnlySpan<byte>.Empty));

        var random = RandomNumberGenerator.GetBytes(4096);
        Assert.True(IbkContainerCompressionService.LooksPrecompressed("datos.bin", random));

        var text = "hola ibega "u8.ToArray();
        var repeated = new byte[4096];
        for (var i = 0; i < repeated.Length; i++)
        {
            repeated[i] = text[i % text.Length];
        }

        Assert.False(IbkContainerCompressionService.LooksPrecompressed("nota.txt", repeated));
        Assert.False(IbkContainerCompressionService.LooksPrecompressed("corto.bin", random.AsSpan(0, 32)));
    }

    [Fact]
    public async Task CompressAndExtract_MultithreadedProfile_RoundTripsBytes()
    {
        var input = Path.Combine(_testDir, "largo.txt");
        var payload = string.Concat(Enumerable.Repeat("IBEGA Kompressor multithread ", 80_000));
        await File.WriteAllTextAsync(input, payload);
        var output = Path.Combine(_testDir, "largo.ibk");

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(new FileInfo(output).Length < result.OriginalSizeBytes);

        var extractDir = Path.Combine(_testDir, "out");
        await _service.ExtractAsync(output, extractDir, CompressionOptions.Default);
        Assert.Equal(payload, await File.ReadAllTextAsync(Path.Combine(extractDir, "largo.txt")));
    }

    [Fact]
    public async Task Compress_SinglePrecompressedFile_SkipsWithoutWriting()
    {
        var input = Path.Combine(_testDir, "paquete.nupkg");
        await File.WriteAllBytesAsync(input, RandomNumberGenerator.GetBytes(1024 * 1024));
        var output = Path.Combine(_testDir, "paquete.ibk");

        var started = DateTime.UtcNow;
        var result = await _service.CompressAsync([input], output, CompressionOptions.FromPower(CompressionPower.Maximum));
        var elapsed = DateTime.UtcNow - started;

        Assert.True(result.WasSkipped);
        Assert.Contains("Sin reducción", result.ErrorMessage);
        Assert.False(File.Exists(output));
        Assert.True(elapsed < TimeSpan.FromSeconds(5), $"El descarte tardó {elapsed}.");
    }

    [Fact]
    public async Task Compress_PrecompressedEntryBesideText_KeepsBothBytes()
    {
        var archive = Path.Combine(_testDir, "foto.jpg");
        var notes = Path.Combine(_testDir, "notas.txt");
        var jpeg = RandomNumberGenerator.GetBytes(256 * 1024);
        await File.WriteAllBytesAsync(archive, jpeg);
        var text = string.Concat(Enumerable.Repeat("texto comprimible ", 4_000));
        await File.WriteAllTextAsync(notes, text);
        var output = Path.Combine(_testDir, "mixto.ibk");

        var result = await _service.CompressAsync(
            [archive, notes],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(new FileInfo(output).Length < jpeg.Length + Encoding.UTF8.GetByteCount(text));

        var extractDir = Path.Combine(_testDir, "mixto-out");
        await _service.ExtractAsync(output, extractDir, CompressionOptions.Default);
        Assert.Equal(jpeg, await File.ReadAllBytesAsync(Path.Combine(extractDir, "foto.jpg")));
        Assert.Equal(text, await File.ReadAllTextAsync(Path.Combine(extractDir, "notas.txt")));
    }

    [Fact]
    public async Task Compress_EncryptedPrecompressedFile_StillWritesContainer()
    {
        var input = Path.Combine(_testDir, "secreto.zip");
        var bytes = RandomNumberGenerator.GetBytes(64 * 1024);
        await File.WriteAllBytesAsync(input, bytes);
        var output = Path.Combine(_testDir, "secreto.ibk");
        var options = CompressionOptions.FromPower(CompressionPower.Fast, "clave-zip");

        var result = await _service.CompressAsync([input], output, options);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(_service.RequiresPassword(output));

        var extractDir = Path.Combine(_testDir, "secreto-out");
        await _service.ExtractAsync(output, extractDir, options);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(extractDir, "secreto.zip")));
    }

    [Fact]
    public async Task CompressAndExtract_PreservesWriteTimesAndEmptyDirectories()
    {
        var folder = Path.Combine(_testDir, "docs");
        var empty = Path.Combine(folder, "vacio");
        Directory.CreateDirectory(empty);
        var file = Path.Combine(folder, "nota.txt");
        await File.WriteAllTextAsync(file, string.Concat(Enumerable.Repeat("fecha estable ", 4_000)));
        var fileTime = new DateTime(2020, 5, 4, 3, 2, 1, DateTimeKind.Utc);
        var dirTime = new DateTime(2019, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, fileTime);
        Directory.SetLastWriteTimeUtc(empty, dirTime);
        Directory.SetLastWriteTimeUtc(folder, dirTime);

        var output = Path.Combine(_testDir, "fechas.ibk");
        var result = await _service.CompressAsync([folder], output, CompressionOptions.FromPower(CompressionPower.Balanced));
        Assert.True(result.Success, result.ErrorMessage);

        var extractDir = Path.Combine(_testDir, "fechas-out");
        await _service.ExtractAsync(output, extractDir, CompressionOptions.Default);

        var extractedFile = Path.Combine(extractDir, "docs", "nota.txt");
        var extractedEmpty = Path.Combine(extractDir, "docs", "vacio");
        Assert.True(Directory.Exists(extractedEmpty));
        Assert.Empty(Directory.EnumerateFileSystemEntries(extractedEmpty));
        Assert.Equal(ToUnixSeconds(fileTime), ToUnixSeconds(File.GetLastWriteTimeUtc(extractedFile)));
        Assert.Equal(ToUnixSeconds(dirTime), ToUnixSeconds(Directory.GetLastWriteTimeUtc(extractedEmpty)));
        Assert.Equal(ToUnixSeconds(dirTime), ToUnixSeconds(Directory.GetLastWriteTimeUtc(Path.Combine(extractDir, "docs"))));
    }

    private static long ToUnixSeconds(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
