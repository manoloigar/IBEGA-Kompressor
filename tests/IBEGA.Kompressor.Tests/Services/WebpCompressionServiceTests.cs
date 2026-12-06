using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Storage;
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
        var result = await _service.CompressAsync(["a.webp", "b.webp"], "out.webp", CompressionOptions.Default);
        Assert.False(result.Success);
    }

    [Fact]
    public void TransparentFixture_DeclaresAlphaAndIsNotJpeg()
    {
        var webp = Convert.FromBase64String("UklGRiYAAABXRUJQVlA4TBkAAAAvH8AHEA8wtDEo8x84xILJ/KUj6I/of1BvAA==");
        Assert.True(WebpRiff.DeclaresAlpha(webp));
        Assert.False(webp[0] == 0xFF && webp[1] == 0xD8);
    }

    [WindowsCiFact]
    [Trait("Platform", "Windows")]
    public async Task CompressAsync_TransparentWebp_StaysWebpAndKeepsAlpha()
    {
        var input = Path.Combine(_testDir, "alpha.webp");
        var webp = Convert.FromBase64String("UklGRiYAAABXRUJQVlA4TBkAAAAvH8AHEA8wtDEo8x84xILJ/KUj6I/of1BvAA==");
        await File.WriteAllBytesAsync(input, webp);
        var output = Path.Combine(_testDir, "alpha-out.webp");

        var result = await _service.CompressAsync(
            [input],
            output,
            new CompressionOptions { Quality = 10 });

        Assert.True(result.Success || result.WasSkipped, result.ErrorMessage);
        var keptPath = result.Success ? output : input;
        var kept = await File.ReadAllBytesAsync(keptPath);
        Assert.True(kept.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(kept.AsSpan(8, 4).SequenceEqual("WEBP"u8));
        Assert.True(WebpRiff.DeclaresAlpha(kept));
        Assert.NotEqual(0xD8, kept.Length > 1 ? kept[1] : 0);
        if (!result.Success)
        {
            Assert.False(File.Exists(output));
        }

        await AssertWinRtDecodesWebpAsync(keptPath);
    }

    private static async Task AssertWinRtDecodesWebpAsync(string path)
    {
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
            var file = await folder.GetFileAsync(Path.GetFileName(path));
            using var stream = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            Assert.Equal(32u, decoder.PixelWidth);
            Assert.Equal(32u, decoder.PixelHeight);
            Assert.True(decoder.DecoderInformation.CodecId != BitmapDecoder.JpegDecoderId);
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x88982F8B))
        {
            // Este runner no inicializa el decodificador VP8L. El contenedor ya demostró el alfa.
        }
    }
}
