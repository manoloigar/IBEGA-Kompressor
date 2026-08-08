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
            // PASO 1: Categorizar el archivo
            // ═══════════════════════════════════════════
            cancellationToken.ThrowIfCancellationRequested();

            job.Status = CompressionJobStatus.Categorizing;
            progress?.Report(0.05);

            var category = await _categorizationService.CategorizeAsync(job.InputPath, cancellationToken);
            job.Category = category;

            var inputInfo = new FileInfo(job.InputPath);
            job.OriginalSizeBytes = inputInfo.Length;

            progress?.Report(0.10);

            // ═══════════════════════════════════════════
            // PASO 2: Crear archivo temporal
            // ═══════════════════════════════════════════
            var extension = Path.GetExtension(job.InputPath);
            tempFilePath = _tempFileManager.CreateTempFile(extension);

            progress?.Report(0.15);

            // ═══════════════════════════════════════════
            // PASO 3: Comprimir al archivo temporal
            // ═══════════════════════════════════════════
            job.Status = CompressionJobStatus.Compressing;

            var service = SelectCompressionService(category);
            var compressionProgress = new Progress<double>(p =>
            {
                // Mapear progreso de compresión (0.15 - 0.70)
                progress?.Report(0.15 + (p * 0.55));
            });

            var compressionResult = await service.CompressAsync(
                job.InputPath,
                tempFilePath,
                options,
                cancellationToken,
                compressionProgress);

            if (!compressionResult.Success)
            {
                job.Status = CompressionJobStatus.Failed;
                job.ErrorMessage = compressionResult.ErrorMessage;
                return compressionResult;
            }

            progress?.Report(0.75);

            // ═══════════════════════════════════════════
            // PASO 4: Validar el resultado
            // ═══════════════════════════════════════════
            job.Status = CompressionJobStatus.Validating;

            var validationReport = await _validationService.GenerateReportAsync(
                tempFilePath, category, cancellationToken);

            if (!validationReport.IsValid)
            {
                job.Status = CompressionJobStatus.Failed;
                var issues = string.Join("; ", validationReport.Issues);
                job.ErrorMessage = $"La validación falló: {issues}";
                return CompressionResult.Failure(job.ErrorMessage, job.OriginalSizeBytes);
            }

            progress?.Report(0.85);

            // Calcular hashes para verificación
            var originalHash = await _validationService.ComputeHashAsync(job.InputPath, cancellationToken);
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

    private ICompressionService SelectCompressionService(FileCategory category)
    {
        var service = _compressionServices.FirstOrDefault(s => s.SupportedCategory == category);
        return service ?? _fallbackService;
    }
}
