using System.Buffers.Binary;
using Windows.Graphics.Imaging;
using Windows.Storage;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class TiffCompressionServiceTests : IDisposable
{
    private readonly TiffCompressionService _service = new();
    private readonly string _testDir;

    public TiffCompressionServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_TiffTests_" + Guid.NewGuid().ToString("N"));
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
    [InlineData("scan.tif")]
    [InlineData("SCAN.TIFF")]
    public void CanProcess_TiffExtension_ReturnsTrue(string path)
    {
        Assert.True(_service.CanProcess(path));
    }

    [Fact]
    public void CanProcess_PngExtension_ReturnsFalse()
    {
        Assert.False(_service.CanProcess("photo.png"));
    }

    [Fact]
    public async Task CompressAsync_UncompressedTiff_WritesSmallerPng()
    {
        var input = Path.Combine(_testDir, "in.tiff");
        WriteUncompressedTiff(input, 72, 72);
        var output = Path.Combine(_testDir, "out.png");

        var result = await _service.CompressAsync([input], output, CompressionOptions.Default);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);

        var folder = await StorageFolder.GetFolderFromPathAsync(_testDir);
        var file = await folder.GetFileAsync("out.png");
        using var readStream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(readStream);
        Assert.Equal(72u, decoder.PixelWidth);
        Assert.Equal(72u, decoder.PixelHeight);
        Assert.Equal(BitmapDecoder.PngDecoderId, decoder.DecoderInformation.CodecId);
    }

    [Fact]
    public async Task CompressAsync_MultipleInputs_ReturnsFailure()
    {
        var result = await _service.CompressAsync(["a.tif", "b.tif"], "out.png", CompressionOptions.Default);
        Assert.False(result.Success);
    }

    private static void WriteUncompressedTiff(string path, int width, int height)
    {
        var rgb = new byte[width * height * 3];
        var i = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                rgb[i++] = (byte)(x * 3);
                rgb[i++] = (byte)(y * 5);
                rgb[i++] = (byte)((x + y) * 7);
            }
        }

        const int ifdOffset = 8;
        const int tagCount = 11;
        var ifdSize = 2 + (tagCount * 12) + 4;
        var bitsOffset = ifdOffset + ifdSize;
        var xResOffset = bitsOffset + 6;
        var yResOffset = xResOffset + 8;
        var stripOffset = yResOffset + 8;

        var file = new byte[stripOffset + rgb.Length];
        file[0] = (byte)'I';
        file[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2, 2), 42);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4, 4), ifdOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(ifdOffset, 2), tagCount);

        var entry = ifdOffset + 2;
        WriteTag(file, ref entry, 256, 3, 1, (uint)width);
        WriteTag(file, ref entry, 257, 3, 1, (uint)height);
        WriteTag(file, ref entry, 258, 3, 3, (uint)bitsOffset);
        WriteTag(file, ref entry, 259, 3, 1, 1);
        WriteTag(file, ref entry, 262, 3, 1, 2);
        WriteTag(file, ref entry, 273, 4, 1, (uint)stripOffset);
        WriteTag(file, ref entry, 277, 3, 1, 3);
        WriteTag(file, ref entry, 278, 3, 1, (uint)height);
        WriteTag(file, ref entry, 279, 4, 1, (uint)rgb.Length);
        WriteTag(file, ref entry, 282, 5, 1, (uint)xResOffset);
        WriteTag(file, ref entry, 283, 5, 1, (uint)yResOffset);

        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(bitsOffset, 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(bitsOffset + 2, 2), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(bitsOffset + 4, 2), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(xResOffset, 4), 72);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(xResOffset + 4, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(yResOffset, 4), 72);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(yResOffset + 4, 4), 1);
        Buffer.BlockCopy(rgb, 0, file, stripOffset, rgb.Length);
        File.WriteAllBytes(path, file);
    }

    private static void WriteTag(byte[] file, ref int offset, ushort tag, ushort type, uint count, uint value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(offset, 2), tag);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(offset + 2, 2), type);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(offset + 4, 4), count);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(offset + 8, 4), value);
        offset += 12;
    }
}
