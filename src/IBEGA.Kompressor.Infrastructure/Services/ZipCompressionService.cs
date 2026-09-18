using System.Diagnostics;
using System.IO.Compression;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Servicio de compresión nativa en formato ZIP.
/// Permite empaquetar múltiples archivos y carpetas.
/// </summary>
public sealed class ZipCompressionService : IArchiveContainerService
{
    /// <inheritdoc />
    public FileCategory SupportedCategory => FileCategory.Archive;

    /// <inheritdoc />
    public string ArchiveExtension => ".zip";

    /// <inheritdoc />
    public async Task<CompressionResult> CompressAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CompressionOptions options,
        CancellationToken cancellationToken = default,
        IProgress<CompressionProgress>? progress = null)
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
            var entryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var path in inputPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (File.Exists(path))
                {
                    var fileInfo = new FileInfo(path);
                    var entryName = ResolveCollision(fileInfo.Name, entryNames);
                    totalBytesToProcess += fileInfo.Length;
                    filesToZip.Add((path, entryName));
                    entryNames.Add(entryName);
                }
                else if (Directory.Exists(path))
                {
                    var dirInfo = new DirectoryInfo(path);
                    var basePath = dirInfo.Parent?.FullName ?? dirInfo.FullName;
                    
                    EnumerateDirectory(dirInfo, basePath, filesToZip, entryNames, ref totalBytesToProcess);
                }
                else
                {
                    return CompressionResult.Failure($"La ruta de entrada no existe: {path}");
                }
            }

            if (filesToZip.Count == 0)
                return CompressionResult.Failure("No hay archivos válidos para comprimir.");

            int totalFiles = filesToZip.Count;
            int processedCount = 0;

            progress?.Report(new CompressionProgress(string.Empty, 0, 0.05, processedCount, totalFiles));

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
                    long currentFileBytesProcessed = 0;
                    long fileLength = new FileInfo(file.FilePath).Length;

                    while ((bytesRead = await fileStream.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        await entryStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                        bytesProcessed += bytesRead;
                        currentFileBytesProcessed += bytesRead;

                        if (totalBytesToProcess > 0)
                        {
                            var overallProgress = 0.05 + (0.90 * bytesProcessed / totalBytesToProcess);
                            var currentFileProgress = fileLength > 0 ? (double)currentFileBytesProcessed / fileLength : 1.0;
                            
                            progress?.Report(new CompressionProgress(
                                file.ZipEntryName,
                                currentFileProgress,
                                overallProgress,
                                processedCount,
                                totalFiles));
                        }
                    }

                    processedCount++;
                    // Reportar después de cada archivo
                    var finalOverall = totalBytesToProcess > 0 ? 0.05 + (0.90 * bytesProcessed / totalBytesToProcess) : 0.95;
                    progress?.Report(new CompressionProgress(
                        file.ZipEntryName,
                        1.0,
                        finalOverall,
                        processedCount,
                        totalFiles));
                }
            }

            progress?.Report(new CompressionProgress("Completando...", 1.0, 0.95, processedCount, totalFiles));
            var outputInfo = new FileInfo(outputPath);
            sw.Stop();
            progress?.Report(new CompressionProgress("Completado", 1.0, 1.0, processedCount, totalFiles));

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
    public bool CanExtract(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
        {
            return false;
        }

        var extension = Path.GetExtension(archivePath);
        return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public bool RequiresPassword(string archivePath) => false;

    /// <inheritdoc />
    public async Task ExtractAsync(
        string archivePath,
        string destinationDirectory,
        CompressionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destinationDirectory);
        await Task.Run(() => ZipFile.ExtractToDirectory(archivePath, destinationDirectory), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public bool CanProcess(string filePath) => true; // Puede empaquetar cualquier archivo en un ZIP

    private static void EnumerateDirectory(
        DirectoryInfo dirInfo, 
        string basePath, 
        List<(string, string)> filesToZip, 
        HashSet<string> entryNames,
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

                relativePath = ResolveCollision(relativePath, entryNames);
                filesToZip.Add((file.FullName, relativePath));
                entryNames.Add(relativePath);
            }

            foreach (var subDir in dirInfo.GetDirectories())
            {
                EnumerateDirectory(subDir, basePath, filesToZip, entryNames, ref totalBytes);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Ignorar sin permisos para no abortar todo
        }
    }

    private static string ResolveCollision(string entryName, HashSet<string> existingNames)
    {
        if (!existingNames.Contains(entryName)) return entryName;
        
        var ext = Path.GetExtension(entryName);
        var nameWithoutExt = entryName.Substring(0, entryName.Length - ext.Length);
        
        int counter = 1;
        string candidate;
        do
        {
            candidate = $"{nameWithoutExt}_{counter}{ext}";
            counter++;
        }
        while (existingNames.Contains(candidate));
        
        Debug.WriteLine($"ZipCompressionService: Colisión resuelta. '{entryName}' renombrado a '{candidate}'.");
        return candidate;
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
