using System.Buffers.Binary;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Lectura mínima de chunks RIFF/WEBP (ICCP, EXIF) para no dar por buena una recodificación que los pierde.
/// </summary>
internal static class WebpRiff
{
    public static bool HasChunk(ReadOnlySpan<byte> data, ReadOnlySpan<byte> fourCc)
    {
        if (fourCc.Length != 4 || !IsWebp(data))
        {
            return false;
        }

        var index = 12;
        while (index + 8 <= data.Length)
        {
            var id = data.Slice(index, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(index + 4, 4));
            if (size > int.MaxValue - 8)
            {
                return false;
            }

            var step = 8 + (int)size;
            if ((size & 1) == 1)
            {
                step++;
            }

            if (step < 8 || index > data.Length - step)
            {
                return false;
            }

            if (id.SequenceEqual(fourCc))
            {
                return true;
            }

            index += step;
        }

        return false;
    }

    private static bool IsWebp(ReadOnlySpan<byte> data) =>
        data.Length >= 12
        && data.StartsWith("RIFF"u8)
        && data.Slice(8, 4).SequenceEqual("WEBP"u8);
}
