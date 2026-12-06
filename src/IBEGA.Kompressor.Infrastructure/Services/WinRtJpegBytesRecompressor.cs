using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace IBEGA.Kompressor.Infrastructure.Services;

internal static class WinRtJpegBytesRecompressor
{
    public static async Task<byte[]?> RecompressAsync(
        byte[] jpeg,
        int quality,
        CancellationToken cancellationToken)
    {
        if (jpeg.Length < 3 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return null;
        }

        try
        {
            using var input = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(input))
            {
                writer.WriteBytes(jpeg);
                await writer.StoreAsync().AsTask(cancellationToken).ConfigureAwait(true);
                writer.DetachStream();
            }

            input.Seek(0);
            cancellationToken.ThrowIfCancellationRequested();
            var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellationToken).ConfigureAwait(true);
            using var bitmap = await decoder.GetSoftwareBitmapAsync().AsTask(cancellationToken).ConfigureAwait(true);

            using var output = new InMemoryRandomAccessStream();
            var encodingOptions = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue(
                    Math.Clamp(quality, 0, 100) / 100f,
                    PropertyType.Single)
            };
            var encoder = await BitmapEncoder.CreateAsync(
                    BitmapEncoder.JpegEncoderId,
                    output,
                    encodingOptions)
                .AsTask(cancellationToken)
                .ConfigureAwait(true);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync().AsTask(cancellationToken).ConfigureAwait(true);

            output.Seek(0);
            var buffer = new byte[output.Size];
            using var reader = new DataReader(output);
            await reader.LoadAsync((uint)output.Size).AsTask(cancellationToken).ConfigureAwait(true);
            reader.ReadBytes(buffer);
            return buffer.Length > 0 && buffer.Length < jpeg.Length ? buffer : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<byte[]?> EncodeBgraAsync(
        byte[] bgra,
        int width,
        int height,
        int quality,
        CancellationToken cancellationToken)
    {
        if (width <= 0 || height <= 0 || bgra.Length != width * height * 4)
        {
            return null;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var writer = new DataWriter();
            writer.WriteBytes(bgra);
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                writer.DetachBuffer(),
                BitmapPixelFormat.Bgra8,
                width,
                height);
            using var output = new InMemoryRandomAccessStream();
            var encodingOptions = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue(
                    Math.Clamp(quality, 0, 100) / 100f,
                    PropertyType.Single)
            };
            var encoder = await BitmapEncoder.CreateAsync(
                    BitmapEncoder.JpegEncoderId,
                    output,
                    encodingOptions)
                .AsTask(cancellationToken)
                .ConfigureAwait(true);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync().AsTask(cancellationToken).ConfigureAwait(true);
            output.Seek(0);
            var buffer = new byte[output.Size];
            using var reader = new DataReader(output);
            await reader.LoadAsync((uint)output.Size).AsTask(cancellationToken).ConfigureAwait(true);
            reader.ReadBytes(buffer);
            return buffer.Length > 0 ? buffer : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
