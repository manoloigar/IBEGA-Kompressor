using System.Diagnostics;
using IBEGA.Kompressor.Core.Exceptions;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Orquesta el pipeline completo de compresión seguro:
/// 1. Categorizar → 2. Crear temporal → 3. Comprimir a temporal → 4. Validar → 5. Mover a destino
/// </summary>
public sealed class CompressionOrchestrator : ICompressionOrchestrator
{
    private readonly IFileCategorizationService _categorizationService;
    private readonly IValidationService _validationService;
    private readonly ITempFileManager _tempFileManager;
    private readonly IEnumerable<ICompressionService> _compressionServices;
    private readonly ICompressionService _fallbackService;

    public CompressionOrchestrator(
        IFileCategorizationService categorizationService,
        IValidationService validationService,
        ITempFileManager tempFileManager,
        IEnumerable<ICompressionService> compressionServices,
        ICompressionService fallbackService)
    {
        _categorizationService = categorizationService;
        _validationService = validationService;
        _tempFileManager = tempFileManager;
        _compressionServices = compressionServices;
        _fallbackService = fallbackService;
    }

    /// <inheritdoc />
    public async Task<CompressionResult> ProcessAsync(
        CompressionJob job,
        CompressionOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        options ??= CompressionOptions.Default;

        var sw = Stopwatch.StartNew();
        string? tempFilePath = null;

        try
        {
            // ═══════════════════════════════════════════
            // PASO 1: Categorizar el trabajo
            // ═══════════════════════════════════════════
            cancellationToken.ThrowIfCancellationRequested();

            job.Status = CompressionJobStatus.Categorizing;
            progress?.Report(0.05);

            if (job.InputPaths == null || job.InputPaths.Count == 0)
            {
                throw new ValidationException("No se proporcionaron archivos de entrada.", string.Empty);
            }

            var firstPath = job.InputPaths[0];
            
            // Si es un archivo individual, categorizamos. Si hay múltiples o es carpeta, asumimos Archive (para que caiga en ZIP)
            if (job.InputPaths.Count == 1 && File.Exists(firstPath))
            {
                job.Category = await _categorizationService.CategorizeAsync(firstPath, cancellationToken);
            }
            else
            {
                job.Category = FileCategory.Archive; 
            }

            // Calcular tamaño total
            long totalSize = 0;
            foreach (var path in job.InputPaths)
            {
                if (File.Exists(path))
                {
                    totalSize += new FileInfo(path).Length;
                }
                else if (Directory.Exists(path))
                {
                    totalSize += GetDirectorySize(new DirectoryInfo(path));
                }
            }
            job.OriginalSizeBytes = totalSize;

            progress?.Report(0.10);

            // ═══════════════════════════════════════════
            // PASO 2: Elegir motor y crear archivo temporal
            // ═══════════════════════════════════════════
            // Imagen, PDF y Office no cifran su formato. Con contraseña se usa el
            // contenedor IBK; si no hay motor capaz de cifrar, no se escribe en claro.
            var service = SelectCompressionService(job.Category, firstPath, options);
            if (options.Encrypt && !service.CanEncrypt)
            {
                job.Status = CompressionJobStatus.Failed;
                job.ErrorMessage =
                    "Hay una contraseña, pero ningún motor puede cifrar este trabajo. No se escribió un archivo en claro.";
                return CompressionResult.Failure(job.ErrorMessage, job.OriginalSizeBytes);
            }

            var extension = ResolveOutputExtension(service, job, firstPath);
            tempFilePath = _tempFileManager.CreateTempFile(extension);

            progress?.Report(0.15);

            // ═══════════════════════════════════════════
            // PASO 3: Comprimir al archivo temporal
            // ═══════════════════════════════════════════
            job.Status = CompressionJobStatus.Compressing;

            AlignJobOutputExtension(job, service);
            job.OutputPath = GetAvailableOutputPath(job.OutputPath);
            var compressionProgress = new Progress<CompressionProgress>(p =>
            {
                // Mapear progreso de compresión (0.15 - 0.70)
                progress?.Report(0.15 + (p.OverallProgress * 0.55));
                
                // Actualizar info del archivo actual
                job.CurrentFileProcessing = p.CurrentFile;
                job.CurrentFileProgress = p.CurrentFileProgress;
            });

            var compressionResult = await service.CompressAsync(
                job.InputPaths,
                tempFilePath,
                options,
                cancellationToken,
                compressionProgress);

            if (!compressionResult.Success)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (compressionResult.WasSkipped)
                {
                    job.Status = CompressionJobStatus.Skipped;
                    job.ErrorMessage = compressionResult.ErrorMessage;
                    return compressionResult;
                }
                job.Status = CompressionJobStatus.Failed;
                job.ErrorMessage = compressionResult.ErrorMessage;
                return compressionResult;
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(0.75);

            // ═══════════════════════════════════════════
            // PASO 4: Validar el resultado
            // ═══════════════════════════════════════════
            job.Status = CompressionJobStatus.Validating;

            var validationReport = await _validationService.GenerateReportAsync(
                tempFilePath, service.SupportedCategory, cancellationToken);

            if (!validationReport.IsValid)
            {
                job.Status = CompressionJobStatus.Failed;
                var issues = string.Join("; ", validationReport.Issues);
                job.ErrorMessage = $"La validación falló: {issues}";
                return CompressionResult.Failure(job.ErrorMessage, job.OriginalSizeBytes);
            }

            progress?.Report(0.85);

            // Calcular hashes para verificación (el original solo si es archivo único)
            string originalHash = string.Empty;
            if (job.InputPaths.Count == 1 && File.Exists(firstPath))
            {
                originalHash = await _validationService.ComputeHashAsync(firstPath, cancellationToken);
            }
            
            var compressedHash = await _validationService.ComputeHashAsync(tempFilePath, cancellationToken);

            progress?.Report(0.90);

            // ═══════════════════════════════════════════
            // PASO 5: Mover temporal a ubicación destino
            // ═══════════════════════════════════════════
            // Asegurar que el directorio destino existe
            var outputDir = Path.GetDirectoryName(job.OutputPath);
            if (!string.IsNullOrEmpty(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Copiar (no mover, por si el temporal y destino están en volúmenes distintos)
            File.Copy(tempFilePath, job.OutputPath, overwrite: false);

            // Verificar que la copia se completó correctamente
            var finalHash = await _validationService.ComputeHashAsync(job.OutputPath, cancellationToken);
            if (finalHash != compressedHash)
            {
                // La copia se corrompió - eliminar y reportar error
                File.Delete(job.OutputPath);
                throw new ValidationException(
                    "El archivo final no coincide con el temporal (hash diferente).",
                    job.OutputPath);
            }

            sw.Stop();
            progress?.Report(1.0);

            var finalInfo = new FileInfo(job.OutputPath);

            job.Status = CompressionJobStatus.Completed;

            return CompressionResult.Successful(
                outputPath: job.OutputPath,
                originalSize: job.OriginalSizeBytes,
                compressedSize: finalInfo.Length,
                originalHash: originalHash,
                compressedHash: finalHash,
                duration: sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            job.Status = CompressionJobStatus.Cancelled;
            job.ErrorMessage = "Operación cancelada por el usuario.";
            return CompressionResult.Failure(job.ErrorMessage, job.OriginalSizeBytes);
        }
        catch (ValidationException ex)
        {
            job.Status = CompressionJobStatus.Failed;
            job.ErrorMessage = ex.Message;
            return CompressionResult.Failure(ex.Message, job.OriginalSizeBytes);
        }
        catch (Exception ex)
        {
            job.Status = CompressionJobStatus.Failed;
            job.ErrorMessage = $"Error inesperado: {ex.Message}";
            return CompressionResult.Failure(job.ErrorMessage, job.OriginalSizeBytes);
        }
        finally
        {
            // SIEMPRE limpiar el archivo temporal
            if (tempFilePath != null)
            {
                _tempFileManager.DeleteTempFile(tempFilePath);
            }
        }
    }

    /// <inheritdoc />
    public bool HasServiceForCategory(FileCategory category)
    {
        return _compressionServices.Any(s => s.SupportedCategory == category)
               || _fallbackService.CanProcess(string.Empty);
    }

    private ICompressionService SelectCompressionService(
        FileCategory category,
        string inputPath,
        CompressionOptions options)
    {
        if (options.Encrypt)
        {
            var encrypting = _compressionServices.FirstOrDefault(s => s.CanEncrypt && s.CanProcess(inputPath));
            if (encrypting == null
                && _fallbackService.CanEncrypt
                && _fallbackService.CanProcess(inputPath))
            {
                encrypting = _fallbackService;
            }

            if (encrypting != null)
            {
                return encrypting;
            }
        }

        var service = _compressionServices.FirstOrDefault(s =>
            s.SupportedCategory == category && s.CanProcess(inputPath));
        return service ?? _fallbackService;
    }

    private static string ResolveOutputExtension(ICompressionService service, CompressionJob job, string firstPath)
    {
        if (service is IArchiveContainerService archiveService)
        {
            return archiveService.ArchiveExtension;
        }

        if (service is IOutputFormatRewrite rewrite)
        {
            return rewrite.OutputExtension;
        }

        return job.InputPaths.Count == 1 && File.Exists(firstPath)
            ? Path.GetExtension(firstPath)
            : ".ibk";
    }

    private static void AlignJobOutputExtension(CompressionJob job, ICompressionService service)
    {
        if (service is IArchiveContainerService container
            && !job.OutputPath.EndsWith(container.ArchiveExtension, StringComparison.OrdinalIgnoreCase))
        {
            job.OutputPath = Path.ChangeExtension(job.OutputPath, container.ArchiveExtension);
            return;
        }

        if (service is IOutputFormatRewrite rewrite
            && !job.OutputPath.EndsWith(rewrite.OutputExtension, StringComparison.OrdinalIgnoreCase))
        {
            job.OutputPath = Path.ChangeExtension(job.OutputPath, rewrite.OutputExtension);
        }
    }

    private static long GetDirectorySize(DirectoryInfo d)
    {
        long size = 0;
        try
        {
            // Sumar archivos
            var fis = d.GetFiles();
            foreach (var fi in fis)
            {
                size += fi.Length;
            }
            // Sumar subdirectorios
            var dis = d.GetDirectories();
            foreach (var di in dis)
            {
                size += GetDirectorySize(di);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Ignorar archivos/carpetas sin permisos
        }
        return size;
    }

    private static string GetAvailableOutputPath(string outputPath)
    {
        if (!File.Exists(outputPath)) return outputPath;

        var directory = Path.GetDirectoryName(outputPath) ?? string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(outputPath);
        var extension = Path.GetExtension(outputPath);
        var counter = 1;
        string candidate;

        do
        {
            candidate = Path.Combine(directory, $"{fileName}_{counter}{extension}");
            counter++;
        }
        while (File.Exists(candidate));

        return candidate;
    }
}
