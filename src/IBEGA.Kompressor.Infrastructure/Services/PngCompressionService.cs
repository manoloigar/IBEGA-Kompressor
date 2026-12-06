using Windows.Graphics.Imaging;
using Windows.Storage;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Reencoda PNG con los códecs de Windows. Si no hay ahorro, descarta el candidato.
/// </summary>
public sealed class PngCompressionService : ICompressionService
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
        _ = options;
        if (inputPaths.Count != 1 || !CanProcess(inputPaths[0]))
        {
            return CompressionResult.Failure("El compresor PNG requiere un único archivo .png.");
        }

        var inputPath = inputPaths[0];
        var inputInfo = new FileInfo(inputPath);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 0, 0, 0, 1));

            var inputFile = await StorageFile.GetFileFromPathAsync(inputPath);
            var outputDirectory = Path.GetDirectoryName(outputPath);
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                return CompressionResult.Failure("La ruta de salida PNG debe incluir un directorio.", inputInfo.Length);
            }

            Directory.CreateDirectory(outputDirectory);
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
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outputStream);
                encoder.SetSoftwareBitmap(bitmap);
                await encoder.FlushAsync();
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputSize = new FileInfo(outputPath).Length;
            if (outputSize >= inputInfo.Length)
            {
                File.Delete(outputPath);
                return CompressionResult.Skipped(
                    "El PNG no se redujo; se descartó el resultado para no aumentar su tamaño.",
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
            return CompressionResult.Failure("La compresión PNG fue cancelada por el usuario.", inputInfo.Length);
        }
        catch (Exception ex)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure($"Error durante la compresión PNG: {ex.Message}", inputInfo.Length);
        }
    }

    public bool CanProcess(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase);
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
