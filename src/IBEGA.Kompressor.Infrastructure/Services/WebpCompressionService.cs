using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Recodifica WebP con el codificador WIC, si existe. No convierte a JPEG
/// y, si no hay codificador o no hay ahorro, deja el archivo original.
/// </summary>
public sealed class WebpCompressionService : ICompressionService, IOutputFormatRewrite
{
    public FileCategory SupportedCategory => FileCategory.Image;

    public string OutputExtension => ".webp";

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
            return CompressionResult.Failure("El compresor WebP requiere un único archivo .webp.");
        }

        var inputPath = inputPaths[0];
        var inputInfo = new FileInfo(inputPath);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 0, 0, 0, 1));

            var outputDirectory = Path.GetDirectoryName(outputPath);
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                return CompressionResult.Failure("La ruta de salida WebP debe incluir un directorio.", inputInfo.Length);
            }

            Directory.CreateDirectory(outputDirectory);
            var sourceBytes = await File.ReadAllBytesAsync(inputPath, cancellationToken);
            var encoderId = WebpEncoderCatalog.TryGetEncoderId();
            if (encoderId == null)
            {
                TryDelete(outputPath);
                return KeepOriginal(
                    "No hay un codificador WebP en WIC; se conserva el archivo original y no se convierte a JPEG.",
                    inputInfo.Length);
            }

            var inputFile = await StorageFile.GetFileFromPathAsync(inputPath);
            var outputFolder = await StorageFolder.GetFolderFromPathAsync(outputDirectory);
            var outputFile = await outputFolder.CreateFileAsync(
                Path.GetFileName(outputPath),
                CreationCollisionOption.ReplaceExisting);

            var hasAlpha = false;
            var hasTransparentPixel = false;
            ushort orientation = 1;
            string? encoderUnavailable = null;
            using (var inputStream = await inputFile.OpenAsync(FileAccessMode.Read))
            using (var outputStream = await outputFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                outputStream.Size = 0;
                var decoder = await BitmapDecoder.CreateAsync(inputStream);
                cancellationToken.ThrowIfCancellationRequested();
                orientation = await BitmapOrientation.ReadAsync(decoder.BitmapProperties);
                (hasAlpha, hasTransparentPixel) = await ProbeAlphaAsync(decoder);

                using var bitmap = await decoder.GetSoftwareBitmapAsync();
                if (bitmap.BitmapAlphaMode != BitmapAlphaMode.Ignore)
                {
                    hasAlpha = true;
                }

                BitmapEncoder? encoder = null;
                try
                {
                    encoder = await CreateWebpEncoderAsync(encoderId.Value, outputStream, options, hasAlpha);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    encoderUnavailable = hasAlpha
                        ? "No hay un codificador WebP utilizable para una imagen con canal alfa. No se convierte a JPEG; se conserva el original."
                        : "No hay un codificador WebP utilizable; se conserva el archivo original y no se convierte a JPEG.";
                }

                if (encoder != null)
                {
                    encoder.SetSoftwareBitmap(bitmap);
                    var sourceHasExif = WebpRiff.HasChunk(sourceBytes, "EXIF"u8);
                    if (!(options.PreserveMetadata && sourceHasExif))
                    {
                        var stored = orientation <= 1 || await BitmapOrientation.TryWriteAsync(encoder, orientation);
                        if (!stored && orientation > 1)
                        {
                            BitmapOrientation.ApplyPixelTransform(encoder, orientation);
                            await BitmapOrientation.TryWriteAsync(encoder, 1);
                        }
                    }

                    await encoder.FlushAsync();
                }
            }

            if (encoderUnavailable != null)
            {
                TryDelete(outputPath);
                return KeepOriginal(encoderUnavailable, inputInfo.Length);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var outputBytes = await File.ReadAllBytesAsync(outputPath, cancellationToken);
            if (!IsWebp(outputBytes))
            {
                TryDelete(outputPath);
                return KeepOriginal(
                    "La recodificación no produjo un WebP. No se convierte a JPEG; se conserva el original.",
                    inputInfo.Length);
            }

            if (hasAlpha && !await OutputKeepsAlphaAsync(outputPath, hasTransparentPixel))
            {
                TryDelete(outputPath);
                return KeepOriginal(
                    "El resultado WebP perdió el canal alfa. No se convierte a JPEG; se conserva el original.",
                    inputInfo.Length);
            }

            if (WebpRiff.HasChunk(sourceBytes, "ICCP"u8) && !WebpRiff.HasChunk(outputBytes, "ICCP"u8))
            {
                TryDelete(outputPath);
                return KeepOriginal(
                    "No se pudo conservar el perfil ICC del WebP; se deja el original.",
                    inputInfo.Length);
            }

            if (options.PreserveMetadata
                && WebpRiff.HasChunk(sourceBytes, "EXIF"u8)
                && !WebpRiff.HasChunk(outputBytes, "EXIF"u8))
            {
                TryDelete(outputPath);
                return KeepOriginal(
                    "No se pudo conservar el EXIF del WebP; se deja el original.",
                    inputInfo.Length);
            }

            var outputSize = outputBytes.Length;
            if (outputSize <= 0 || outputSize >= inputInfo.Length)
            {
                TryDelete(outputPath);
                return CompressionResult.Skipped(
                    "El WebP no se redujo; se descartó el resultado para no aumentar su tamaño.",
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
            return CompressionResult.Failure("La compresión WebP fue cancelada por el usuario.", inputInfo.Length);
        }
        catch (Exception ex)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure($"Error durante la compresión WebP: {ex.Message}", inputInfo.Length);
        }
    }

    public bool CanProcess(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return string.Equals(extension, ".webp", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<BitmapEncoder> CreateWebpEncoderAsync(
        Guid encoderId,
        IRandomAccessStream outputStream,
        CompressionOptions options,
        bool hasAlpha)
    {
        if (!hasAlpha)
        {
            return await BitmapEncoder.CreateAsync(encoderId, outputStream, CreateEncodingOptions(options, lossless: false));
        }

        try
        {
            return await BitmapEncoder.CreateAsync(encoderId, outputStream, CreateEncodingOptions(options, lossless: true));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            outputStream.Size = 0;
            outputStream.Seek(0);
            return await BitmapEncoder.CreateAsync(encoderId, outputStream, CreateEncodingOptions(options, lossless: false));
        }
    }

    private static BitmapPropertySet CreateEncodingOptions(CompressionOptions options, bool lossless)
    {
        var encodingOptions = new BitmapPropertySet
        {
            ["ImageQuality"] = new BitmapTypedValue(
                Math.Clamp(options.Quality, 0, 100) / 100f,
                PropertyType.Single)
        };
        if (lossless)
        {
            encodingOptions.Add("Lossless", new BitmapTypedValue(true, PropertyType.Boolean));
        }

        return encodingOptions;
    }

    private static async Task<(bool HasAlpha, bool HasTransparentPixel)> ProbeAlphaAsync(BitmapDecoder decoder)
    {
        try
        {
            var pixels = await ReadStraightBgraAsync(decoder);
            var transparent = false;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] < 255)
                {
                    transparent = true;
                    break;
                }
            }

            return (transparent, transparent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, false);
        }
    }

    private static async Task<bool> OutputKeepsAlphaAsync(string path, bool sourceHadTransparentPixel)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            using var bitmap = await decoder.GetSoftwareBitmapAsync();
            if (bitmap.BitmapAlphaMode == BitmapAlphaMode.Ignore)
            {
                return false;
            }

            if (!sourceHadTransparentPixel)
            {
                return true;
            }

            var pixels = await ReadStraightBgraAsync(decoder);
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] < 255)
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task<byte[]> ReadStraightBgraAsync(BitmapDecoder decoder)
    {
        var data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage);
        return data.DetachPixelData();
    }

    private static bool IsWebp(ReadOnlySpan<byte> data) =>
        data.Length >= 12
        && data.StartsWith("RIFF"u8)
        && data.Slice(8, 4).SequenceEqual("WEBP"u8);

    private static CompressionResult KeepOriginal(string reason, long originalSize) =>
        CompressionResult.Skipped(reason, originalSize);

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

internal static class WebpEncoderCatalog
{
    public static Guid? TryGetEncoderId()
    {
        try
        {
            foreach (var info in BitmapEncoder.GetEncoderInformationEnumerator())
            {
                if (MentionsWebp(info.FileExtensions)
                    || MentionsWebp(info.MimeTypes)
                    || (info.FriendlyName?.Contains("webp", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    return info.CodecId;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }

        return null;
    }

    private static bool MentionsWebp(IReadOnlyList<string>? values)
    {
        if (values == null)
        {
            return false;
        }

        foreach (var value in values)
        {
            if (value.Contains("webp", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
