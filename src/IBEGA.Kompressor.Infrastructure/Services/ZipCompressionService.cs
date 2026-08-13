using System.Diagnostics;
using System.IO.Compression;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Servicio de compresión nativa en formato ZIP.
/// Permite empaquetar múltiples archivos y carpetas.
/// </summary>
public sealed class ZipCompressionService : ICompressionService
{
    /// <inheritdoc />
    public FileCategory SupportedCategory => FileCategory.Archive;

    /// <inheritdoc />
    public async Task<CompressionResult> CompressAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CompressionOptions options,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (inputPaths.Count == 0)
            return CompressionResult.Failure("No se proporcionaron archivos de entrada.");

        var sw = Stopwatch.StartNew();

        try
        {
            var compressionLevel = MapQualityToCompressionLevel(options.Quality);
            long totalBytesToProcess = 0;
            long bytesProcessed = 0;

            // Calcular tamaño total para reporte de progreso
            var filesToZip = new List<(string FilePath, string ZipEntryName)>();

            foreach (var path in inputPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (File.Exists(path))
                {
                    var fileInfo = new FileInfo(path);
                    totalBytesToProcess += fileInfo.Length;
                    filesToZip.Add((path, fileInfo.Name));
                }
                else if (Directory.Exists(path))
                {
                    var dirInfo = new DirectoryInfo(path);
                    var basePath = dirInfo.Parent?.FullName ?? dirInfo.FullName;
                    
                    EnumerateDirectory(dirInfo, basePath, filesToZip, ref totalBytesToProcess);
                }
                else
                {
                    return CompressionResult.Failure($"La ruta de entrada no existe: {path}");
                }
            }

            if (filesToZip.Count == 0)
                return CompressionResult.Failure("No hay archivos válidos para comprimir.");

            progress?.Report(0.05);

            // Crear el ZIP
            await using (var zipStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, true))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                foreach (var file in filesToZip)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var entry = archive.CreateEntry(file.ZipEntryName, compressionLevel);

                    await using var entryStream = entry.Open();
                    await using var fileStream = new FileStream(file.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);

                    var buffer = new byte[81920];
                    int bytesRead;

                    while ((bytesRead = await fileStream.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        await entryStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                        bytesProcessed += bytesRead;

                        if (totalBytesToProcess > 0)
                        {
                            // Progreso de compresión (0.05 a 0.95)
                            var progressValue = 0.05 + (0.90 * bytesProcessed / totalBytesToProcess);
                            progress?.Report(progressValue);
                        }
                    }
                }
            }

            progress?.Report(0.95);
            var outputInfo = new FileInfo(outputPath);
            sw.Stop();
            progress?.Report(1.0);

            return CompressionResult.Successful(
                outputPath: outputPath,
                originalSize: totalBytesToProcess,
                compressedSize: outputInfo.Length,
                originalHash: string.Empty, // El orquestador ya no requiere el original aquí si no hay, pero devuelve vacío
                compressedHash: string.Empty,
                duration: sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return CompressionResult.Failure("La operación de compresión ZIP fue cancelada por el usuario.");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return CompressionResult.Failure($"Error durante la compresión ZIP: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public bool CanProcess(string filePath) => true; // Puede empaquetar cualquier archivo en un ZIP

    private static void EnumerateDirectory(
        DirectoryInfo dirInfo, 
        string basePath, 
        List<(string, string)> filesToZip, 
        ref long totalBytes)
    {
        try
        {
            foreach (var file in dirInfo.GetFiles())
            {
                totalBytes += file.Length;
                
                // Obtener ruta relativa segura para el ZIP
                var relativePath = Path.GetRelativePath(basePath, file.FullName);
                // Asegurar formato ZIP (siempre slash forward y sin paths ../)
                relativePath = relativePath.Replace('\\', '/');
                if (relativePath.StartsWith("../") || relativePath.Contains("/../"))
                {
                    throw new InvalidOperationException($"Ruta insegura detectada: {relativePath}");
                }

                filesToZip.Add((file.FullName, relativePath));
            }

            foreach (var subDir in dirInfo.GetDirectories())
            {
                EnumerateDirectory(subDir, basePath, filesToZip, ref totalBytes);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Ignorar sin permisos para no abortar todo
        }
    }

    private static CompressionLevel MapQualityToCompressionLevel(int quality)
    {
        return quality switch
        {
            >= 80 => CompressionLevel.Optimal,
            >= 30 => CompressionLevel.Fastest,
            _ => CompressionLevel.SmallestSize
        };
    }
}
