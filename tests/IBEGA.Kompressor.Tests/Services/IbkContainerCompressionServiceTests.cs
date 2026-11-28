using System.Security.Cryptography;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class IbkContainerCompressionServiceTests : IDisposable
{
    private readonly IbkContainerCompressionService _service = new();
    private readonly string _testDir;

    public IbkContainerCompressionServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_IbkTests_" + Guid.NewGuid().ToString("N"));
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
    public void SupportedCategory_IsArchive_WithIbkExtension()
    {
        Assert.Equal(FileCategory.Archive, _service.SupportedCategory);
        Assert.Equal(".ibk", _service.ArchiveExtension);
    }

    [Fact]
    public async Task CompressAndExtract_RoundTripsMultipleFiles()
    {
        var a = Path.Combine(_testDir, "a.txt");
        var b = Path.Combine(_testDir, "b.txt");
        await File.WriteAllTextAsync(a, string.Concat(Enumerable.Repeat("hola ibega ", 400)));
        await File.WriteAllTextAsync(b, string.Concat(Enumerable.Repeat("kompressor ", 400)));
        var output = Path.Combine(_testDir, "out.ibk");

        var result = await _service.CompressAsync([a, b], output, CompressionOptions.FromPower(CompressionPower.Maximum));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(output));
        Assert.True(new FileInfo(output).Length < result.OriginalSizeBytes);

        var extractDir = Path.Combine(_testDir, "extracted");
        await _service.ExtractAsync(output, extractDir, CompressionOptions.Default);

        Assert.Equal(await File.ReadAllTextAsync(a), await File.ReadAllTextAsync(Path.Combine(extractDir, "a.txt")));
        Assert.Equal(await File.ReadAllTextAsync(b), await File.ReadAllTextAsync(Path.Combine(extractDir, "b.txt")));
    }

    [Fact]
    public async Task Compress_WithPassword_RequiresPasswordToExtract()
    {
        var input = Path.Combine(_testDir, "secret.txt");
        await File.WriteAllTextAsync(input, string.Concat(Enumerable.Repeat("dato confidencial ", 200)));
        var output = Path.Combine(_testDir, "secret.ibk");
        var options = CompressionOptions.FromPower(CompressionPower.Balanced, "clave-muy-secreta");

        var result = await _service.CompressAsync([input], output, options);
        Assert.True(result.Success, result.ErrorMessage);

        var header = new byte[4];
        await using (var stream = File.OpenRead(output))
        {
            _ = await stream.ReadAsync(header);
        }

        Assert.Equal("IBK1"u8.ToArray(), header);

        var extractDir = Path.Combine(_testDir, "decrypted");
        await _service.ExtractAsync(output, extractDir, options);
        Assert.Equal(await File.ReadAllTextAsync(input), await File.ReadAllTextAsync(Path.Combine(extractDir, "secret.txt")));

        var wrongDir = Path.Combine(_testDir, "wrong");
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            _service.ExtractAsync(output, wrongDir, CompressionOptions.FromQuality(55, "otra-clave")));
        Assert.Contains("descifrar", ex.Message);
    }

    [Fact]
    public async Task Compress_Folder_PreservesRelativePaths()
    {
        var folder = Path.Combine(_testDir, "docs");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        var payload = new string('A', 4096);
        await File.WriteAllTextAsync(Path.Combine(folder, "root.txt"), payload);
        await File.WriteAllTextAsync(Path.Combine(folder, "sub", "nested.txt"), payload);
        var output = Path.Combine(_testDir, "folder.ibk");

        var result = await _service.CompressAsync([folder], output, CompressionOptions.Default);
        Assert.True(result.Success, result.ErrorMessage);

        var extractDir = Path.Combine(_testDir, "folder-out");
        await _service.ExtractAsync(output, extractDir, CompressionOptions.Default);
        Assert.True(File.Exists(Path.Combine(extractDir, "docs", "root.txt")));
        Assert.True(File.Exists(Path.Combine(extractDir, "docs", "sub", "nested.txt")));
    }

    [Theory]
    [InlineData(90, 3)]
    [InlineData(55, 6)]
    [InlineData(40, 15)]
    [InlineData(10, 19)]
    public void MapQualityToZstdLevel_MatchesPowerProfiles(int quality, int expectedLevel)
    {
        Assert.Equal(expectedLevel, IbkContainerCompressionService.MapQualityToZstdLevel(quality));
    }

    [Fact]
    public async Task Compress_WithPassword_KeepsEncryptedOutputWhenNotSmaller()
    {
        var input = Path.Combine(_testDir, "tiny-secret.bin");
        var output = Path.Combine(_testDir, "tiny-secret.ibk");
        await File.WriteAllBytesAsync(input, RandomNumberGenerator.GetBytes(64));

        var result = await _service.CompressAsync(
            [input],
            output,
            CompressionOptions.FromPower(CompressionPower.Maximum, "clave-grande"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(output));
        Assert.True(_service.RequiresPassword(output));
        Assert.True(new FileInfo(output).Length >= result.OriginalSizeBytes);
    }

    [Fact]
    public async Task Compress_IncompressibleBytes_DoesNotKeepALargerFile()
    {
        var input = Path.Combine(_testDir, "random.bin");
        var output = Path.Combine(_testDir, "random.ibk");
        await File.WriteAllBytesAsync(input, RandomNumberGenerator.GetBytes(256 * 1024));

        var result = await _service.CompressAsync([input], output, CompressionOptions.FromPower(CompressionPower.Maximum));

        if (result.WasSkipped)
        {
            Assert.False(File.Exists(output));
            Assert.Contains("Sin reducción", result.ErrorMessage);
            return;
        }

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(new FileInfo(output).Length < result.OriginalSizeBytes);
    }

    [Fact]
    public async Task CanExtract_AndRequiresPassword_DetectEncryptedHeader()
    {
        var input = Path.Combine(_testDir, "note.txt");
        await File.WriteAllTextAsync(input, string.Concat(Enumerable.Repeat("texto ", 80)));
        var plain = Path.Combine(_testDir, "plain.ibk");
        var secret = Path.Combine(_testDir, "secret.ibk");

        Assert.True((await _service.CompressAsync([input], plain, CompressionOptions.Default)).Success);
        Assert.True((await _service.CompressAsync(
            [input],
            secret,
            CompressionOptions.FromPower(CompressionPower.Fast, "clave"))).Success);

        Assert.True(_service.CanExtract(plain));
        Assert.False(_service.RequiresPassword(plain));
        Assert.True(_service.CanExtract(secret));
        Assert.True(_service.RequiresPassword(secret));
        Assert.False(_service.CanExtract(input));
    }
}

public sealed class CompressionOptionsTests
{
    [Fact]
    public void FromPower_MapsQualityAndPassword()
    {
        var options = CompressionOptions.FromPower(CompressionPower.Maximum, "abc");
        Assert.Equal(10, options.Quality);
        Assert.True(options.Encrypt);
        Assert.Equal("abc", options.Password);
    }

    [Fact]
    public void Default_IsBalancedAndUnencrypted()
    {
        Assert.Equal(55, CompressionOptions.Default.Quality);
        Assert.False(CompressionOptions.Default.Encrypt);
    }
}
