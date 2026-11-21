using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using Windows.Storage;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Compresor JPEG local basado en los códecs nativos de Windows.
/// Conserva el perfil ICC y la orientación. El resto del EXIF sigue a
/// <see cref="CompressionOptions.PreserveMetadata"/>.
/// Nunca conserva un candidato cuyo tamaño sea igual o mayor al original.
/// </summary>
public sealed class JpegCompressionService : ICompressionService
{
    public FileCategory SupportedCategory => FileCategory.Image;

    public async Task<CompressionResult> CompressAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CompressionOptions options,
        CancellationToken cancellationToken = default,
        IProgress<CompressionProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (inputPaths.Count != 1 || !CanProcess(inputPaths[0]))
        {
            return CompressionResult.Failure("El compresor JPEG requiere un único archivo .jpg o .jpeg.");
        }

        var inputPath = inputPaths[0];
        var inputInfo = new FileInfo(inputPath);
        const long memorySafeBytes = 48L * 1024 * 1024;
        if (inputInfo.Length > memorySafeBytes)
        {
            return CompressionResult.Failure(
                "El JPEG supera 48 MB; reencodarlo en memoria no es fiable.",
                inputInfo.Length);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 0, 0, 0, 1));

            var inputFile = await StorageFile.GetFileFromPathAsync(inputPath);
            var outputDirectory = Path.GetDirectoryName(outputPath);
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                return CompressionResult.Failure("La ruta de salida JPEG debe incluir un directorio.", inputInfo.Length);
            }

            Directory.CreateDirectory(outputDirectory);
            var outputFolder = await StorageFolder.GetFolderFromPathAsync(outputDirectory);
            var outputFile = await outputFolder.CreateFileAsync(
                Path.GetFileName(outputPath),
                CreationCollisionOption.ReplaceExisting);

            var sourceBytes = await File.ReadAllBytesAsync(inputPath, cancellationToken);
            var keepSourceMetadata = options.PreserveMetadata && JpegSegmentEditor.HasExif(sourceBytes);
            var orientationToSplice = (ushort)1;

            using (var inputStream = await inputFile.OpenAsync(FileAccessMode.Read))
            using (var outputStream = await outputFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                outputStream.Size = 0;
                var decoder = await BitmapDecoder.CreateAsync(inputStream);
                cancellationToken.ThrowIfCancellationRequested();
                var orientation = await BitmapOrientation.ReadAsync(decoder.BitmapProperties);

                using var bitmap = await CopyPixelsIgnoringOrientationAsync(decoder);
                var encodingOptions = new BitmapPropertySet
                {
                    ["ImageQuality"] = new BitmapTypedValue(
                        Math.Clamp(options.Quality, 0, 100) / 100f,
                        PropertyType.Single)
                };

                var encoder = await BitmapEncoder.CreateAsync(
                    BitmapEncoder.JpegEncoderId,
                    outputStream,
                    encodingOptions);
                encoder.SetSoftwareBitmap(bitmap);
                await encoder.FlushAsync();
                orientationToSplice = keepSourceMetadata ? (ushort)1 : orientation;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (keepSourceMetadata)
            {
                JpegSegmentEditor.ApplyPreservedMetadata(sourceBytes, outputPath);
            }
            else if (orientationToSplice > 1)
            {
                var oriented = JpegSegmentEditor.WithExifAndIcc(
                    await File.ReadAllBytesAsync(outputPath, cancellationToken),
                    JpegSegmentEditor.CreateOrientationExif(orientationToSplice),
                    ReadOnlySpan<byte>.Empty);
                await File.WriteAllBytesAsync(outputPath, oriented, cancellationToken);
                JpegSegmentEditor.ApplyIccOnly(sourceBytes, outputPath);
            }
            else
            {
                JpegSegmentEditor.ApplyIccOnly(sourceBytes, outputPath);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var outputSize = new FileInfo(outputPath).Length;
            if (outputSize >= inputInfo.Length)
            {
                TryDelete(outputPath);
                return CompressionResult.Skipped(
                    "El JPEG no se redujo; se descartó el resultado para no aumentar su tamaño.",
                    inputInfo.Length);
            }

            progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 1, 1, 1, 1));
            return CompressionResult.Successful(
                outputPath,
                inputInfo.Length,
                outputSize,
                string.Empty,
                string.Empty,
                TimeSpan.Zero);
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure("La compresión JPEG fue cancelada por el usuario.", inputInfo.Length);
        }
        catch (Exception ex)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure($"Error durante la compresión JPEG: {ex.Message}", inputInfo.Length);
        }
    }

    private static async Task<SoftwareBitmap> CopyPixelsIgnoringOrientationAsync(BitmapDecoder decoder)
    {
        var data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage);
        var pixels = data.DetachPixelData();
        var width = decoder.PixelWidth;
        var height = decoder.PixelHeight;
        if ((long)pixels.Length != (long)width * height * 4)
        {
            width = decoder.OrientedPixelWidth;
            height = decoder.OrientedPixelHeight;
        }

        return SoftwareBitmap.CreateCopyFromBuffer(
            CryptographicBuffer.CreateFromByteArray(pixels),
            BitmapPixelFormat.Bgra8,
            (int)width,
            (int)height,
            BitmapAlphaMode.Ignore);
    }

    public bool CanProcess(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
               || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best-effort
        }
    }
}
