using System.Buffers.Binary;
using System.IO.Compression;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Escribe un TIFF de varias páginas con Deflate (compresión 8). WIC no acepta
/// de forma fiable la opción TiffCompressionMethod de su codificador.
/// </summary>
internal static class TiffDeflateWriter
{
    public readonly record struct Page(int Width, int Height, byte[] Rgb);

    public static byte[] Write(IReadOnlyList<Page> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0)
        {
            throw new InvalidDataException("El TIFF no contiene páginas.");
        }

        const int tagCount = 13;
        var ifdBytes = 2 + (tagCount * 12) + 4;
        var compressed = new byte[pages.Count][];
        var cursor = 8;
        var layout = new int[pages.Count][];
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            if (page.Width <= 0 || page.Height <= 0 || page.Rgb.Length != page.Width * page.Height * 3)
            {
                throw new InvalidDataException("Una página TIFF no tiene el tamaño RGB esperado.");
            }

            compressed[i] = Compress(page.Rgb);
            var ifd = cursor;
            cursor += ifdBytes;
            var bits = cursor;
            cursor += 6;
            var xRes = cursor;
            cursor += 8;
            var yRes = cursor;
            cursor += 8;
            var strip = cursor;
            cursor += compressed[i].Length;
            layout[i] = [ifd, bits, xRes, yRes, strip];
        }

        var file = new byte[cursor];
        file[0] = (byte)'I';
        file[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2, 2), 42);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4, 4), layout[0][0]);

        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var ifd = layout[i][0];
            var bits = layout[i][1];
            var xRes = layout[i][2];
            var yRes = layout[i][3];
            var strip = layout[i][4];
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(ifd, 2), tagCount);
            var entry = ifd + 2;
            WriteTag(file, ref entry, 256, 3, 1, (uint)page.Width);
            WriteTag(file, ref entry, 257, 3, 1, (uint)page.Height);
            WriteTag(file, ref entry, 258, 3, 3, (uint)bits);
            WriteTag(file, ref entry, 259, 3, 1, 8);
            WriteTag(file, ref entry, 262, 3, 1, 2);
            WriteTag(file, ref entry, 273, 4, 1, (uint)strip);
            WriteTag(file, ref entry, 277, 3, 1, 3);
            WriteTag(file, ref entry, 278, 3, 1, (uint)page.Height);
            WriteTag(file, ref entry, 279, 4, 1, (uint)compressed[i].Length);
            WriteTag(file, ref entry, 282, 5, 1, (uint)xRes);
            WriteTag(file, ref entry, 283, 5, 1, (uint)yRes);
            WriteTag(file, ref entry, 284, 3, 1, 1);
            WriteTag(file, ref entry, 317, 3, 1, 1);
            var next = i + 1 < pages.Count ? layout[i + 1][0] : 0;
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(entry, 4), next);

            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(bits, 2), 8);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(bits + 2, 2), 8);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(bits + 4, 2), 8);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(xRes, 4), 72);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(xRes + 4, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(yRes, 4), 72);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(yRes + 4, 4), 1);
            compressed[i].CopyTo(file.AsSpan(strip));
        }

        return file;
    }

    private static byte[] Compress(byte[] rgb)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(rgb);
        }

        return output.ToArray();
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
