using System.Buffers.Binary;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Copia segmentos JPEG (EXIF/XMP y el perfil ICC en APP2) sin reabrir los píxeles.
/// </summary>
internal static class JpegSegmentEditor
{
    private static ReadOnlySpan<byte> ExifHeader => "Exif\0\0"u8;
    private static ReadOnlySpan<byte> IccHeader => "ICC_PROFILE\0"u8;

    public static bool HasExif(ReadOnlySpan<byte> jpeg)
    {
        if (!TryParseHeader(jpeg, out var segments, out _))
        {
            return false;
        }

        return segments.Any(IsExif);
    }

    public static byte[]? ExtractExifPayload(ReadOnlySpan<byte> jpeg)
    {
        if (!TryParseHeader(jpeg, out var segments, out _))
        {
            return null;
        }

        foreach (var segment in segments)
        {
            if (IsExif(segment))
            {
                return segment.Raw.AsSpan(4).ToArray();
            }
        }

        return null;
    }

    public static byte[]? ExtractIccProfile(ReadOnlySpan<byte> jpeg)
    {
        if (!TryParseHeader(jpeg, out var segments, out _))
        {
            return null;
        }

        var chunks = new SortedDictionary<int, byte[]>();
        var expected = 0;
        foreach (var segment in segments.Where(IsIcc))
        {
            var payload = segment.Raw.AsSpan(4);
            if (payload.Length < 14)
            {
                continue;
            }

            var sequence = payload[12];
            var count = payload[13];
            if (sequence < 1 || count < 1)
            {
                continue;
            }

            expected = count;
            chunks[sequence] = payload[14..].ToArray();
        }

        if (chunks.Count == 0
            || chunks.Count != expected
            || chunks.Keys.First() != 1
            || chunks.Keys.Last() != expected)
        {
            return null;
        }

        var profile = new byte[chunks.Values.Sum(static chunk => chunk.Length)];
        var offset = 0;
        foreach (var chunk in chunks.Values)
        {
            chunk.CopyTo(profile.AsSpan(offset));
            offset += chunk.Length;
        }

        return profile;
    }

    /// <summary>
    /// Conserva EXIF, XMP y el perfil ICC del JPEG de origen sobre la imagen ya recodificada.
    /// </summary>
    public static void ApplyPreservedMetadata(ReadOnlySpan<byte> source, string destinationPath)
    {
        var encoded = File.ReadAllBytes(destinationPath);
        var merged = Merge(source, encoded, copyDescriptiveMetadata: true);
        if (!merged.AsSpan().SequenceEqual(encoded))
        {
            File.WriteAllBytes(destinationPath, merged);
        }
    }

    /// <summary>
    /// Deja el EXIF recién escrito (orientación) y vuelve a insertar solo el perfil ICC.
    /// </summary>
    public static void ApplyIccOnly(ReadOnlySpan<byte> source, string destinationPath)
    {
        var profile = ExtractIccProfile(source);
        if (profile == null)
        {
            return;
        }

        var encoded = File.ReadAllBytes(destinationPath);
        var merged = InsertIccProfile(encoded, profile);
        if (!merged.AsSpan().SequenceEqual(encoded))
        {
            File.WriteAllBytes(destinationPath, merged);
        }
    }

    public static byte[] InsertIccProfile(ReadOnlySpan<byte> jpeg, ReadOnlySpan<byte> profile)
    {
        if (profile.IsEmpty)
        {
            throw new ArgumentException("El perfil ICC está vacío.", nameof(profile));
        }

        var iccSegments = BuildIccSegments(profile);
        return Rewrite(jpeg, copySourceApp1: false, sourceSegments: [], iccSegments);
    }

    public static byte[] CreateOrientationExif(ushort orientation)
    {
        if (orientation == 0)
        {
            orientation = 1;
        }

        var tiff = new byte[26];
        tiff[0] = (byte)'I';
        tiff[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(2, 2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4, 4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(8, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(10, 2), 274);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(12, 2), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(14, 4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(18, 2), orientation);

        var payload = new byte[6 + tiff.Length];
        ExifHeader.CopyTo(payload);
        tiff.CopyTo(payload.AsSpan(6));
        return payload;
    }

    public static byte[] WithExifAndIcc(ReadOnlySpan<byte> encoded, ReadOnlySpan<byte> exifPayload, ReadOnlySpan<byte> iccProfile)
    {
        using var carrier = new MemoryStream();
        carrier.Write([0xFF, 0xD8]);
        carrier.Write(CreateMarker(0xE1, exifPayload));
        if (!iccProfile.IsEmpty)
        {
            foreach (var segment in BuildIccSegments(iccProfile))
            {
                carrier.Write(segment);
            }
        }

        carrier.Write([0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00, 0xFF, 0xD9]);
        return Merge(carrier.ToArray(), encoded, copyDescriptiveMetadata: true);
    }

    public static byte[] Merge(ReadOnlySpan<byte> source, ReadOnlySpan<byte> encoded, bool copyDescriptiveMetadata)
    {
        if (!TryParseHeader(source, out var sourceSegments, out _))
        {
            throw new InvalidDataException("El JPEG de origen no tiene una cabecera válida.");
        }

        var sourceHasApp1 = sourceSegments.Any(static segment => segment.Marker == 0xE1);
        var sourceIcc = sourceSegments.Where(IsIcc).Select(static segment => segment.Raw).ToList();
        if (copyDescriptiveMetadata)
        {
            if (!sourceHasApp1 && sourceIcc.Count == 0)
            {
                return encoded.ToArray();
            }
        }
        else if (sourceIcc.Count == 0)
        {
            return encoded.ToArray();
        }

        IReadOnlyList<byte[]>? app1 = null;
        if (copyDescriptiveMetadata && sourceHasApp1)
        {
            app1 = sourceSegments.Where(static segment => segment.Marker == 0xE1).Select(static segment => segment.Raw).ToList();
        }

        return Rewrite(encoded, copySourceApp1: app1 != null, sourceSegments: app1 ?? [], iccSegments: sourceIcc);
    }

    private static byte[] Rewrite(
        ReadOnlySpan<byte> encoded,
        bool copySourceApp1,
        IReadOnlyList<byte[]> sourceSegments,
        IReadOnlyList<byte[]> iccSegments)
    {
        if (!TryParseHeader(encoded, out var encodedSegments, out var scanOffset) || scanOffset < 0)
        {
            throw new InvalidDataException("El JPEG recodificado no tiene una cabecera válida.");
        }

        using var output = new MemoryStream();
        output.Write([0xFF, 0xD8]);

        foreach (var segment in encodedSegments.Where(static segment => segment.Marker == 0xE0))
        {
            output.Write(segment.Raw);
        }

        if (copySourceApp1)
        {
            foreach (var raw in sourceSegments)
            {
                output.Write(raw);
            }
        }
        else
        {
            foreach (var segment in encodedSegments.Where(static segment => segment.Marker == 0xE1))
            {
                output.Write(segment.Raw);
            }
        }

        var icc = iccSegments.Count > 0
            ? iccSegments
            : encodedSegments.Where(IsIcc).Select(static segment => segment.Raw).ToList();
        foreach (var raw in icc)
        {
            output.Write(raw);
        }

        foreach (var segment in encodedSegments)
        {
            if (segment.Marker is 0xE0 or 0xE1 || IsIcc(segment))
            {
                continue;
            }

            output.Write(segment.Raw);
        }

        output.Write(encoded[scanOffset..]);
        return output.ToArray();
    }

    private static byte[] CreateMarker(byte marker, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > ushort.MaxValue - 2)
        {
            throw new InvalidDataException("El segmento JPEG no cabe en un marcador.");
        }

        var raw = new byte[4 + payload.Length];
        raw[0] = 0xFF;
        raw[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(2, 2), (ushort)(payload.Length + 2));
        payload.CopyTo(raw.AsSpan(4));
        return raw;
    }

    private static List<byte[]> BuildIccSegments(ReadOnlySpan<byte> profile)
    {
        const int dataPerMarker = 65519;
        var count = (profile.Length + dataPerMarker - 1) / dataPerMarker;
        if (count > byte.MaxValue)
        {
            throw new InvalidDataException("El perfil ICC no cabe en marcadores APP2.");
        }

        var segments = new List<byte[]>(count);
        var offset = 0;
        for (var sequence = 1; sequence <= count; sequence++)
        {
            var dataLength = Math.Min(dataPerMarker, profile.Length - offset);
            var markerLength = 16 + dataLength;
            var raw = new byte[2 + markerLength];
            raw[0] = 0xFF;
            raw[1] = 0xE2;
            BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(2, 2), (ushort)markerLength);
            IccHeader.CopyTo(raw.AsSpan(4));
            raw[16] = (byte)sequence;
            raw[17] = (byte)count;
            profile.Slice(offset, dataLength).CopyTo(raw.AsSpan(18));
            segments.Add(raw);
            offset += dataLength;
        }

        return segments;
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> jpeg, out List<Segment> segments, out int scanOffset)
    {
        segments = [];
        scanOffset = -1;
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return false;
        }

        var index = 2;
        while (index < jpeg.Length)
        {
            if (jpeg[index] != 0xFF)
            {
                return false;
            }

            var markerStart = index;
            index++;
            while (index < jpeg.Length && jpeg[index] == 0xFF)
            {
                markerStart = index;
                index++;
            }

            if (index >= jpeg.Length)
            {
                return false;
            }

            var marker = jpeg[index++];
            if (marker is 0xDA or 0xD9)
            {
                scanOffset = markerStart;
                return marker == 0xDA;
            }

            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7)
            {
                continue;
            }

            if (index + 1 >= jpeg.Length)
            {
                return false;
            }

            var length = (jpeg[index] << 8) | jpeg[index + 1];
            if (length < 2 || index + length > jpeg.Length)
            {
                return false;
            }

            var rawLength = 2 + length;
            segments.Add(new Segment(marker, jpeg.Slice(markerStart, rawLength).ToArray()));
            index += length;
        }

        return false;
    }

    private static bool IsExif(Segment segment) =>
        segment.Marker == 0xE1 && segment.Raw.Length >= 10 && segment.Raw.AsSpan(4, 6).SequenceEqual(ExifHeader);

    private static bool IsIcc(Segment segment) =>
        segment.Marker == 0xE2 && segment.Raw.Length >= 16 && segment.Raw.AsSpan(4, 12).SequenceEqual(IccHeader);

    private readonly record struct Segment(byte Marker, byte[] Raw);
}
