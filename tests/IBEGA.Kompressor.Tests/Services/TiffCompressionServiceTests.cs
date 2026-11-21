using System.Buffers.Binary;
using System.IO.Compression;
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
    public async Task CompressAsync_UncompressedTiff_WritesSmallerTiff()
    {
        var input = Path.Combine(_testDir, "in.tiff");
        WriteUncompressedTiff(input, (128, 128, 180));
        var output = Path.Combine(_testDir, "out.tif");

        var result = await _service.CompressAsync([input], output, CompressionOptions.Default);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);

        var folder = await StorageFolder.GetFolderFromPathAsync(_testDir);
        var file = await folder.GetFileAsync("out.tif");
        using var readStream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(readStream);
        Assert.Equal(1u, decoder.FrameCount);
        Assert.Equal(128u, decoder.PixelWidth);
        Assert.Equal(128u, decoder.PixelHeight);
        Assert.Equal(BitmapDecoder.TiffDecoderId, decoder.DecoderInformation.CodecId);
    }

    [WindowsCiFact]
    [Trait("Platform", "Windows")]
    public async Task CompressAsync_MultipageTiff_KeepsEveryPage()
    {
        var input = Path.Combine(_testDir, "multi.tif");
        WriteUncompressedTiff(input, (64, 48, 20), (40, 80, 200));
        var output = Path.Combine(_testDir, "multi-out.tif");

        var result = await _service.CompressAsync([input], output, CompressionOptions.Default);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(result.CompressedSizeBytes < result.OriginalSizeBytes);

        var folder = await StorageFolder.GetFolderFromPathAsync(_testDir);
        var file = await folder.GetFileAsync("multi-out.tif");
        using var readStream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(readStream);
        Assert.Equal(BitmapDecoder.TiffDecoderId, decoder.DecoderInformation.CodecId);
        Assert.Equal(2u, decoder.FrameCount);

        var first = await decoder.GetFrameAsync(0);
        var second = await decoder.GetFrameAsync(1);
        Assert.Equal(64u, first.PixelWidth);
        Assert.Equal(48u, first.PixelHeight);
        Assert.Equal(40u, second.PixelWidth);
        Assert.Equal(80u, second.PixelHeight);
    }

    [Fact]
    public void DeflateWriter_RoundTripsEveryPageAndShrinks()
    {
        var first = new byte[32 * 24 * 3];
        Array.Fill(first, (byte)20);
        var second = new byte[16 * 40 * 3];
        Array.Fill(second, (byte)200);
        var file = TiffDeflateWriter.Write(
        [
            new TiffDeflateWriter.Page(32, 24, first),
            new TiffDeflateWriter.Page(16, 40, second)
        ]);

        Assert.True(file.Length < first.Length + second.Length);
        var pages = InflateDeflatePages(file);
        Assert.Equal([(32, 24), (16, 40)], pages.Select(page => (page.Width, page.Height)).ToArray());
        Assert.Equal(first, pages[0].Rgb);
        Assert.Equal(second, pages[1].Rgb);
    }

    [Fact]
    public void WriteUncompressedTiff_ChainsEveryPage()
    {
        var input = Path.Combine(_testDir, "chain.tif");
        WriteUncompressedTiff(input, (8, 8, 1), (9, 4, 2), (3, 5, 3));

        var pages = ReadIfdChain(File.ReadAllBytes(input));

        Assert.Equal([(8, 8, (byte)1), (9, 4, (byte)2), (3, 5, (byte)3)], pages);
    }

    [Fact]
    public async Task CompressAsync_MultipleInputs_ReturnsFailure()
    {
        var result = await _service.CompressAsync(["a.tif", "b.tif"], "out.png", CompressionOptions.Default);
        Assert.False(result.Success);
    }

    private static void WriteUncompressedTiff(string path, params (int Width, int Height, byte Fill)[] pages)
    {
        const int tagCount = 11;
        var ifdBytes = 2 + (tagCount * 12) + 4;
        var cursor = 8;
        var layout = new (int Ifd, int Bits, int XRes, int YRes, int Strip, int StripLength, int Width, int Height, byte Fill)[pages.Length];
        for (var i = 0; i < pages.Length; i++)
        {
            var (width, height, fill) = pages[i];
            var ifd = cursor;
            cursor += ifdBytes;
            var bits = cursor;
            cursor += 6;
            var xRes = cursor;
            cursor += 8;
            var yRes = cursor;
            cursor += 8;
            var strip = cursor;
            var stripLength = width * height * 3;
            cursor += stripLength;
            layout[i] = (ifd, bits, xRes, yRes, strip, stripLength, width, height, fill);
        }

        var file = new byte[cursor];
        file[0] = (byte)'I';
        file[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2, 2), 42);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4, 4), layout[0].Ifd);

        for (var i = 0; i < layout.Length; i++)
        {
            var page = layout[i];
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(page.Ifd, 2), tagCount);
            var entry = page.Ifd + 2;
            WriteTag(file, ref entry, 256, 3, 1, (uint)page.Width);
            WriteTag(file, ref entry, 257, 3, 1, (uint)page.Height);
            WriteTag(file, ref entry, 258, 3, 3, (uint)page.Bits);
            WriteTag(file, ref entry, 259, 3, 1, 1);
            WriteTag(file, ref entry, 262, 3, 1, 2);
            WriteTag(file, ref entry, 273, 4, 1, (uint)page.Strip);
            WriteTag(file, ref entry, 277, 3, 1, 3);
            WriteTag(file, ref entry, 278, 3, 1, (uint)page.Height);
            WriteTag(file, ref entry, 279, 4, 1, (uint)page.StripLength);
            WriteTag(file, ref entry, 282, 5, 1, (uint)page.XRes);
            WriteTag(file, ref entry, 283, 5, 1, (uint)page.YRes);
            var next = i + 1 < layout.Length ? layout[i + 1].Ifd : 0;
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(entry, 4), next);

            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(page.Bits, 2), 8);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(page.Bits + 2, 2), 8);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(page.Bits + 4, 2), 8);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(page.XRes, 4), 72);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(page.XRes + 4, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(page.YRes, 4), 72);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(page.YRes + 4, 4), 1);
            file.AsSpan(page.Strip, page.StripLength).Fill(page.Fill);
        }

        File.WriteAllBytes(path, file);
    }

    private static List<(int Width, int Height, byte Fill)> ReadIfdChain(byte[] file)
    {
        var pages = new List<(int Width, int Height, byte Fill)>();
        var offset = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4, 4));
        while (offset != 0)
        {
            var count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(offset, 2));
            var entry = offset + 2;
            uint width = 0;
            uint height = 0;
            uint strip = 0;
            for (var i = 0; i < count; i++)
            {
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(entry, 2));
                var value = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(entry + 8, 4));
                if (tag == 256) width = value;
                if (tag == 257) height = value;
                if (tag == 273) strip = value;
                entry += 12;
            }

            var next = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(entry, 4));
            pages.Add(((int)(width & 0xFFFF), (int)(height & 0xFFFF), file[strip]));
            offset = next;
        }

        return pages;
    }

    private static List<(int Width, int Height, byte[] Rgb)> InflateDeflatePages(byte[] file)
    {
        var pages = new List<(int Width, int Height, byte[] Rgb)>();
        var offset = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4, 4));
        while (offset != 0)
        {
            var count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(offset, 2));
            var entry = offset + 2;
            uint width = 0;
            uint height = 0;
            uint strip = 0;
            uint stripLength = 0;
            ushort compression = 0;
            for (var i = 0; i < count; i++)
            {
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(entry, 2));
                var value = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(entry + 8, 4));
                if (tag == 256) width = value & 0xFFFF;
                if (tag == 257) height = value & 0xFFFF;
                if (tag == 259) compression = (ushort)value;
                if (tag == 273) strip = value;
                if (tag == 279) stripLength = value;
                entry += 12;
            }

            Assert.Equal((ushort)8, compression);
            using var input = new MemoryStream(file, (int)strip, (int)stripLength, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            var rgb = new byte[width * height * 3];
            var read = zlib.ReadAtLeast(rgb, rgb.Length, throwOnEndOfStream: true);
            Assert.Equal(rgb.Length, read);
            pages.Add(((int)width, (int)height, rgb));
            offset = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(entry, 4));
        }

        return pages;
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
