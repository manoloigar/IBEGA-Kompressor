using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class WebpCompressionServiceTests : IDisposable
{
    private readonly WebpCompressionService _service = new();
    private readonly string _testDir;

    public WebpCompressionServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_WebpTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, true);
        }
    }

    [Theory]
    [InlineData("photo.webp")]
    [InlineData("PHOTO.WEBP")]
    public void CanProcess_WebpExtension_ReturnsTrue(string path)
    {
        Assert.True(_service.CanProcess(path));
    }

    [Fact]
    public void CanProcess_JpegExtension_ReturnsFalse()
    {
        Assert.False(_service.CanProcess("photo.jpg"));
    }

    [Fact]
    public async Task CompressAsync_InvalidWebp_ReturnsFailureAndDeletesOutput()
    {
        var input = Path.Combine(_testDir, "bad.webp");
        await File.WriteAllBytesAsync(input, "RIFF...."u8.ToArray());
        var output = Path.Combine(_testDir, "bad-out.jpg");
        await File.WriteAllTextAsync(output, "dummy");

        var result = await _service.CompressAsync([input], output, CompressionOptions.Default);

        Assert.False(result.Success);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task CompressAsync_MultipleInputs_ReturnsFailure()
    {
        var result = await _service.CompressAsync(["a.webp", "b.webp"], "out.jpg", CompressionOptions.Default);
        Assert.False(result.Success);
    }
}
