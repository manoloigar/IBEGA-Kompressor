using System.Buffers.Binary;
using Windows.Graphics.Imaging;
using Windows.Storage;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class BmpCompressionServiceTests : IDisposable
{
    private readonly BmpCompressionService _service = new();
    private readonly string _testDir;

    public BmpCompressionServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_BmpTests_" + Guid.NewGuid().ToString("N"));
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
    [InlineData("photo.bmp")]
    [InlineData("PHOTO.BMP")]
    public void CanProcess_BmpExtension_ReturnsTrue(string path)
    {
        Assert.True(_service.CanProcess(path));
    }

    [Fact]
    public void CanProcess_PngExtension_ReturnsFalse()
    {
        Assert.False(_service.CanProcess("photo.png"));
    }

    [Fact]
    public async Task CompressAsync_UncompressedBmp_WritesSmallerPng()
    {
        var input = Path.Combine(_testDir, "in.bmp");
        WriteUncompressedBmp(input, 64, 64);
        var output = Path.Combine(_testDir, "out.png");

        var result = await _service.CompressAsync([input], output, CompressionOptions.Default);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);
        var header = new byte[8];
        await using var stream = File.OpenRead(output);
        _ = await stream.ReadAsync(header);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, header);

        var folder = await StorageFolder.GetFolderFromPathAsync(_testDir);
        var file = await folder.GetFileAsync("out.png");
        using var readStream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(readStream);
        Assert.Equal(64u, decoder.PixelWidth);
        Assert.Equal(64u, decoder.PixelHeight);
        Assert.Equal(BitmapDecoder.PngDecoderId, decoder.DecoderInformation.CodecId);
    }

    [Fact]
    public async Task CompressAsync_MultipleInputs_ReturnsFailure()
    {
        var result = await _service.CompressAsync(["a.bmp", "b.bmp"], "out.png", CompressionOptions.Default);
        Assert.False(result.Success);
    }

    private static void WriteUncompressedBmp(string path, int width, int height)
    {
        var rowStride = ((width * 3 + 3) / 4) * 4;
        var pixelSize = rowStride * height;
        var fileSize = 14 + 40 + pixelSize;
        var file = new byte[fileSize];

        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2, 4), fileSize);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10, 4), 54);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22, 4), height);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(26, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(28, 2), 24);

        var offset = 54;
        for (var y = 0; y < height; y++)
        {
            var row = offset + (y * rowStride);
            for (var x = 0; x < width; x++)
            {
                var i = row + (x * 3);
                file[i] = (byte)(x * 3);
                file[i + 1] = (byte)(y * 5);
                file[i + 2] = (byte)((x + y) * 7);
            }
        }

        File.WriteAllBytes(path, file);
    }
}
