using System.Buffers.Binary;
using System.IO.Compression;
using Windows.Graphics.Imaging;
using Windows.Storage;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class PngCompressionServiceTests : IDisposable
{
    private readonly PngCompressionService _service = new();
    private readonly string _testDir;

    public PngCompressionServiceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_PngTests_" + Guid.NewGuid().ToString("N"));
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
    [InlineData("photo.png")]
    [InlineData("PHOTO.PNG")]
    public void CanProcess_PngExtension_ReturnsTrue(string path)
    {
        Assert.True(_service.CanProcess(path));
    }

    [Fact]
    public void CanProcess_JpegExtension_ReturnsFalse()
    {
        Assert.False(_service.CanProcess("photo.jpg"));
    }

    [Fact]
    public async Task CompressAsync_UncompressedPng_ReducesSizeAndKeepsPngHeader()
    {
        var input = Path.Combine(_testDir, "in.png");
        WriteUncompressedPng(input, 48, 48);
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
        Assert.Equal(48u, decoder.PixelWidth);
        Assert.Equal(48u, decoder.PixelHeight);
    }

    [Fact]
    public async Task CompressAsync_MultipleInputs_ReturnsFailure()
    {
        var result = await _service.CompressAsync(["a.png", "b.png"], "out.png", CompressionOptions.Default);
        Assert.False(result.Success);
    }

    private static void WriteUncompressedPng(string path, int width, int height)
    {
        var raw = new byte[height * (1 + width * 3)];
        var i = 0;
        for (var y = 0; y < height; y++)
        {
            raw[i++] = 0;
            for (var x = 0; x < width; x++)
            {
                raw[i++] = (byte)(x * 3);
                raw[i++] = (byte)(y * 5);
                raw[i++] = (byte)((x + y) * 7);
            }
        }

        using var idatRaw = new MemoryStream();
        using (var deflate = new DeflateStream(idatRaw, CompressionLevel.NoCompression, leaveOpen: true))
        {
            deflate.Write(raw);
        }

        var deflateBytes = idatRaw.ToArray();
        var zlib = new byte[2 + deflateBytes.Length + 4];
        zlib[0] = 0x78;
        zlib[1] = 0x01;
        Buffer.BlockCopy(deflateBytes, 0, zlib, 2, deflateBytes.Length);
        BinaryPrimitives.WriteUInt32BigEndian(zlib.AsSpan(2 + deflateBytes.Length), Adler32(raw));

        using var output = File.Create(path);
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(output, "IHDR", Ihdr(width, height));
        WriteChunk(output, "IDAT", zlib);
        WriteChunk(output, "IEND", []);
    }

    private static byte[] Ihdr(int width, int height)
    {
        var data = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4, 4), height);
        data[8] = 8;
        data[9] = 2;
        return data;
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        stream.Write(length);
        stream.Write(typeBytes);
        stream.Write(data);
        var crcInput = new byte[typeBytes.Length + data.Length];
        Buffer.BlockCopy(typeBytes, 0, crcInput, 0, typeBytes.Length);
        Buffer.BlockCopy(data, 0, crcInput, typeBytes.Length, data.Length);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, Crc32(crcInput));
        stream.Write(crcBytes);
    }

    private static uint Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        foreach (var value in data)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }

        return (b << 16) | a;
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return crc ^ 0xFFFFFFFF;
    }
}
