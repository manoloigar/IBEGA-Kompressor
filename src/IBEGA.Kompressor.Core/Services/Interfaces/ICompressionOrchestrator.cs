using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Orquesta el pipeline completo de compresión:
/// Categorizar → Crear temporal → Comprimir → Validar → Entregar
/// </summary>
public interface ICompressionOrchestrator
{
    /// <summary>
    /// Ejecuta el pipeline completo de compresión para un trabajo.
    /// </summary>
    /// <param name="job">Trabajo de compresión a procesar.</param>
    /// <param name="options">Opciones de compresión.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <param name="progress">Progreso de la operación (0.0 a 1.0).</param>
    /// <returns>Resultado de la compresión con validación.</returns>
    Task<CompressionResult> ProcessAsync(
        CompressionJob job,
        CompressionOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null);

    /// <summary>
    /// Verifica si hay un servicio de compresión disponible para la categoría dada.
    /// </summary>
    bool HasServiceForCategory(FileCategory category);
}
