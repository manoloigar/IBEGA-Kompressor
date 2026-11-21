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

                var pages = await ReadPagesAsync(decoder, frameCount, cancellationToken);
                var encoded = TiffDeflateWriter.Write(pages);
                outputStream.Size = 0;
                outputStream.Seek(0);
                using var writer = new DataWriter(outputStream);
                writer.WriteBytes(encoded);
                await writer.StoreAsync();
                writer.DetachStream();
                outputStream.Size = (ulong)encoded.Length;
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

    private static async Task<TiffDeflateWriter.Page[]> ReadPagesAsync(
        BitmapDecoder decoder,
        uint frameCount,
        CancellationToken cancellationToken)
    {
        var pages = new TiffDeflateWriter.Page[frameCount];
        for (uint index = 0; index < frameCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = await decoder.GetFrameAsync(index);
            using var decoded = await frame.GetSoftwareBitmapAsync();
            using var bitmap = SoftwareBitmap.Convert(decoded, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            var byteCount = bitmap.PixelWidth * bitmap.PixelHeight * 4;
            var buffer = new global::Windows.Storage.Streams.Buffer((uint)byteCount);
            bitmap.CopyToBuffer(buffer);
            var bgra = new byte[buffer.Length];
            using (var reader = DataReader.FromBuffer(buffer))
            {
                reader.ReadBytes(bgra);
            }

            var rgb = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 3];
            for (int source = 0, target = 0; source + 3 < bgra.Length; source += 4)
            {
                rgb[target++] = bgra[source + 2];
                rgb[target++] = bgra[source + 1];
                rgb[target++] = bgra[source];
            }

            pages[index] = new TiffDeflateWriter.Page(bitmap.PixelWidth, bitmap.PixelHeight, rgb);
        }

        return pages;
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
