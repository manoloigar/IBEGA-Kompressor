using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Recodifica un TIFF, con todas sus páginas, usando Deflate (ZIP) o LZW.
/// Si no se pueden conservar todas las páginas, rechaza el archivo.
/// </summary>
public sealed class TiffCompressionService : ICompressionService, IOutputFormatRewrite
{
    private static readonly TiffCompressionMode[] CompressionModes =
    [
        TiffCompressionMode.Zip,
        TiffCompressionMode.Lzw
    ];

    public FileCategory SupportedCategory => FileCategory.Image;

    public string OutputExtension => ".tif";

    public async Task<CompressionResult> CompressAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CompressionOptions options,
        CancellationToken cancellationToken = default,
        IProgress<CompressionProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        _ = options;

        if (inputPaths.Count != 1 || !CanProcess(inputPaths[0]))
        {
            return CompressionResult.Failure("El compresor TIFF requiere un único archivo .tif o .tiff.");
        }

        var inputPath = inputPaths[0];
        var inputInfo = new FileInfo(inputPath);
        uint frameCount = 0;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 0, 0, 0, 1));

            var outputDirectory = Path.GetDirectoryName(outputPath);
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                return CompressionResult.Failure("La ruta de salida TIFF debe incluir un directorio.", inputInfo.Length);
            }

            Directory.CreateDirectory(outputDirectory);
            var inputFile = await StorageFile.GetFileFromPathAsync(inputPath);
            var outputFolder = await StorageFolder.GetFolderFromPathAsync(outputDirectory);
            var outputFile = await outputFolder.CreateFileAsync(
                Path.GetFileName(outputPath),
                CreationCollisionOption.ReplaceExisting);

            using (var inputStream = await inputFile.OpenAsync(FileAccessMode.Read))
            using (var outputStream = await outputFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                var decoder = await BitmapDecoder.CreateAsync(inputStream);
                frameCount = decoder.FrameCount;
                cancellationToken.ThrowIfCancellationRequested();
                if (frameCount == 0)
                {
                    throw new InvalidDataException("El TIFF no contiene páginas.");
                }

                await EncodeAllFramesAsync(decoder, outputStream, frameCount, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var verifiedFrames = await CountFramesAsync(outputPath);
            if (verifiedFrames != frameCount)
            {
                TryDelete(outputPath);
                return CompressionResult.Failure(
                    $"El TIFF tiene {frameCount} páginas y el resultado conservó {verifiedFrames}. Se rechazó el archivo para no perder páginas.",
                    inputInfo.Length);
            }

            var outputSize = new FileInfo(outputPath).Length;
            if (outputSize <= 0 || outputSize >= inputInfo.Length)
            {
                TryDelete(outputPath);
                return CompressionResult.Skipped(
                    "El TIFF no se redujo; se descartó el resultado para no aumentar su tamaño.",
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
            return CompressionResult.Failure("La compresión TIFF fue cancelada por el usuario.", inputInfo.Length);
        }
        catch (Exception ex)
        {
            TryDelete(outputPath);
            if (frameCount > 1)
            {
                return CompressionResult.Failure(
                    $"El TIFF tiene {frameCount} páginas y no se pudo conservar todas ({ex.Message}). Se rechazó el archivo para no perder páginas.",
                    inputInfo.Length);
            }

            return CompressionResult.Failure($"Error durante la compresión TIFF: {ex.Message}", inputInfo.Length);
        }
    }

    public bool CanProcess(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase)
               || string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task EncodeAllFramesAsync(
        BitmapDecoder decoder,
        IRandomAccessStream outputStream,
        uint frameCount,
        CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        foreach (var mode in CompressionModes)
        {
            try
            {
                outputStream.Size = 0;
                outputStream.Seek(0);
                await EncodeAsync(decoder, outputStream, frameCount, mode, cancellationToken);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new InvalidOperationException("No se pudo recodificar el TIFF.");
    }

    private static async Task EncodeAsync(
        BitmapDecoder decoder,
        IRandomAccessStream outputStream,
        uint frameCount,
        TiffCompressionMode mode,
        CancellationToken cancellationToken)
    {
        var encodingOptions = new BitmapPropertySet
        {
            ["TiffCompressionMethod"] = new BitmapTypedValue((byte)mode, PropertyType.UInt8)
        };

        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.TiffEncoderId, outputStream, encodingOptions);
        for (uint index = 0; index < frameCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = await decoder.GetFrameAsync(index);
            using var decoded = await frame.GetSoftwareBitmapAsync();
            using var bitmap = SoftwareBitmap.Convert(decoded, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            encoder.SetSoftwareBitmap(bitmap);
            if (index + 1 < frameCount)
            {
                await encoder.GoToNextFrameAsync(encodingOptions);
            }
        }

        await encoder.FlushAsync();
    }

    private static async Task<uint> CountFramesAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        return decoder.FrameCount;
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
