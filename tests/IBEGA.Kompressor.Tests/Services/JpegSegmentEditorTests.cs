using System.Buffers.Binary;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class JpegSegmentEditorTests
{
    [Fact]
    public void CreateOrientationExif_StoresOrientationSix()
    {
        var payload = JpegSegmentEditor.CreateOrientationExif(6);
        var encoded = SampleJpeg("Exif\0\0OLD"u8.ToArray());
        var merged = JpegSegmentEditor.WithExifAndIcc(encoded, payload, ReadOnlySpan<byte>.Empty);

        Assert.Equal(payload, JpegSegmentEditor.ExtractExifPayload(merged));
        Assert.Equal((ushort)6, BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(6 + 18, 2)));
    }

    [Fact]
    public void InsertIccProfile_RoundTripsSingleAndSplitProfiles()
    {
        var encoded = SampleJpeg("Exif\0\0STUB"u8.ToArray());
        var small = SampleProfile(128);
        var large = SampleProfile(70_000);

        var withSmall = JpegSegmentEditor.InsertIccProfile(encoded, small);
        var withLarge = JpegSegmentEditor.InsertIccProfile(encoded, large);

        Assert.Equal(small, JpegSegmentEditor.ExtractIccProfile(withSmall));
        Assert.Equal(large, JpegSegmentEditor.ExtractIccProfile(withLarge));
        Assert.Equal("Exif\0\0STUB"u8.ToArray(), JpegSegmentEditor.ExtractExifPayload(withLarge));
        Assert.True(withLarge.AsSpan()[^8..].SequenceEqual(ScanTail));
    }

    [Fact]
    public void Merge_CopiesExifAndIccAndCanKeepOnlyTheIcc()
    {
        var bare = SampleJpeg("Exif\0\0UNUSED"u8.ToArray());
        var source = JpegSegmentEditor.WithExifAndIcc(bare, "Exif\0\0GPSMARK-41"u8.ToArray(), SampleProfile(64));
        var encoded = SampleJpeg("Exif\0\0ORIENT"u8.ToArray());

        var preserved = JpegSegmentEditor.Merge(source, encoded, copyDescriptiveMetadata: true);
        var iccOnly = JpegSegmentEditor.Merge(source, encoded, copyDescriptiveMetadata: false);

        Assert.Equal("Exif\0\0GPSMARK-41"u8.ToArray(), JpegSegmentEditor.ExtractExifPayload(preserved));
        Assert.Equal(SampleProfile(64), JpegSegmentEditor.ExtractIccProfile(preserved));
        var strippedExif = JpegSegmentEditor.ExtractExifPayload(iccOnly);
        Assert.Equal("Exif\0\0ORIENT"u8.ToArray(), strippedExif);
        Assert.Equal(SampleProfile(64), JpegSegmentEditor.ExtractIccProfile(iccOnly));
        Assert.NotNull(strippedExif);
        Assert.Equal(-1, strippedExif.AsSpan().IndexOf("GPSMARK"u8));
        Assert.True(preserved.AsSpan()[^8..].SequenceEqual(ScanTail));
    }

    private static ReadOnlySpan<byte> ScanTail => [0x00, 0x11, 0x22, 0xFF, 0x00, 0x33, 0xFF, 0xD9];

    private static byte[] SampleJpeg(byte[] exifPayload)
    {
        using var stream = new MemoryStream();
        stream.Write([0xFF, 0xD8]);
        stream.Write(Marker(0xE0, "JFIF\0\x01\x01\0\0\x01\0\x01\0\0"u8));
        stream.Write(Marker(0xE1, exifPayload));
        stream.Write([0xFF, 0xDB, 0x00, 0x03, 0x00]);
        stream.Write([0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00]);
        stream.Write(ScanTail);
        return stream.ToArray();
    }

    private static byte[] Marker(byte marker, ReadOnlySpan<byte> payload)
    {
        var raw = new byte[4 + payload.Length];
        raw[0] = 0xFF;
        raw[1] = marker;
        raw[2] = (byte)((payload.Length + 2) >> 8);
        raw[3] = (byte)(payload.Length + 2);
        payload.CopyTo(raw.AsSpan(4));
        return raw;
    }

    private static byte[] SampleProfile(int length)
    {
        var profile = new byte[length];
        profile[0] = (byte)(length >> 24);
        profile[1] = (byte)(length >> 16);
        profile[2] = (byte)(length >> 8);
        profile[3] = (byte)length;
        profile[36] = (byte)'a';
        profile[37] = (byte)'c';
        profile[38] = (byte)'s';
        profile[39] = (byte)'p';
        profile[^1] = 0xA5;
        return profile;
    }
}
