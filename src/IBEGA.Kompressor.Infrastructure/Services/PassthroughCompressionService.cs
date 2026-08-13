using System.Diagnostics;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Servicio de compresión "passthrough" para pruebas del pipeline.
/// Copia el archivo sin comprimir. Será reemplazado por módulos reales.
/// </summary>
public sealed class PassthroughCompressionService : ICompressionService
{
    /// <inheritdoc />
    public FileCategory SupportedCategory => FileCategory.Unknown;

    /// <inheritdoc />
    public async Task<CompressionResult> CompressAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CompressionOptions options,
        CancellationToken cancellationToken = default,
        IProgress<CompressionProgress>? progress = null)
    {
        if (inputPaths == null || inputPaths.Count == 0)
            return CompressionResult.Failure("No se proporcionaron archivos de entrada.");
            
        var inputPath = inputPaths[0]; // Passthrough simple: solo procesa el primero
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var sw = Stopwatch.StartNew();

        try
        {
            if (!File.Exists(inputPath))
            {
                return CompressionResult.Failure($"El archivo de entrada no existe: {inputPath}");
            }

            var fileName = Path.GetFileName(inputPath);
            progress?.Report(new CompressionProgress(fileName, 0, 0.1, 0, 1));

            var inputInfo = new FileInfo(inputPath);

            // Passthrough: simplemente copiar el archivo
            await using (var source = File.OpenRead(inputPath))
            await using (var destination = File.Create(outputPath))
            {
                var buffer = new byte[81920]; // 80KB buffer
                long totalRead = 0;
                int bytesRead;

                while ((bytesRead = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    totalRead += bytesRead;

                    if (inputInfo.Length > 0)
                    {
                        var progressValue = 0.1 + (0.8 * totalRead / inputInfo.Length);
                        progress?.Report(new CompressionProgress(fileName, (double)totalRead / inputInfo.Length, progressValue, 0, 1));
                    }
                }
            }

            progress?.Report(new CompressionProgress(fileName, 1.0, 0.9, 1, 1));

            var outputInfo = new FileInfo(outputPath);

            sw.Stop();
            progress?.Report(new CompressionProgress("Completado", 1.0, 1.0, 1, 1));

            return CompressionResult.Successful(
                outputPath: outputPath,
                originalSize: inputInfo.Length,
                compressedSize: outputInfo.Length,
                originalHash: string.Empty,  // El orquestador calculará los hashes
                compressedHash: string.Empty,
                duration: sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return CompressionResult.Failure("La operación fue cancelada por el usuario.");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return CompressionResult.Failure($"Error durante la compresión: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public bool CanProcess(string filePath) => true;
}
