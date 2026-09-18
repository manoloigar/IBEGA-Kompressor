using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Reencoda WebP a JPEG con la calidad pedida. Si no hay ahorro, descarta el candidato.
/// </summary>
public sealed class WebpCompressionService : ICompressionService, IOutputFormatRewrite
{
    public FileCategory SupportedCategory => FileCategory.Image;

    public string OutputExtension => ".jpg";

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
            var inputFile = await StorageFile.GetFileFromPathAsync(inputPath);
            var outputFolder = await StorageFolder.GetFolderFromPathAsync(outputDirectory);
            var outputFile = await outputFolder.CreateFileAsync(
                Path.GetFileName(outputPath),
                CreationCollisionOption.ReplaceExisting);

            using (var inputStream = await inputFile.OpenAsync(FileAccessMode.Read))
            using (var outputStream = await outputFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                outputStream.Size = 0;
                var decoder = await BitmapDecoder.CreateAsync(inputStream);
                cancellationToken.ThrowIfCancellationRequested();

                using var bitmap = await decoder.GetSoftwareBitmapAsync();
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
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputSize = new FileInfo(outputPath).Length;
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
