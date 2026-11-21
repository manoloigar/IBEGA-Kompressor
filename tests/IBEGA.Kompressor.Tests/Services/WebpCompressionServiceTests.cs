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
        var kept = result.Success ? output : input;
        Assert.True(await HasTransparentPixelAsync(kept));
        if (result.Success)
        {
            var bytes = await File.ReadAllBytesAsync(output);
            Assert.Equal((byte)'R', bytes[0]);
            Assert.Equal((byte)'I', bytes[1]);
            Assert.Equal((byte)'F', bytes[2]);
            Assert.Equal((byte)'F', bytes[3]);
            Assert.True(bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8));
        }
        else
        {
            Assert.False(File.Exists(output));
        }
    }

    private static async Task<bool> HasTransparentPixelAsync(string path)
    {
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
        var file = await folder.GetFileAsync(Path.GetFileName(path));
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var pixels = (await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage)).DetachPixelData();
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] < 128)
            {
                return true;
            }
        }

        return false;
    }
}
