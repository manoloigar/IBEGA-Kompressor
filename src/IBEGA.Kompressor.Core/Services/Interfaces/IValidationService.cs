using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Valida la integridad de archivos antes y después de la compresión.
/// Garantiza que los resultados no están corruptos.
/// </summary>
public interface IValidationService
{
    /// <summary>
    /// Calcula el hash SHA-256 de un archivo.
    /// </summary>
    /// <param name="filePath">Ruta del archivo.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Hash SHA-256 en formato hexadecimal.</returns>
    Task<string> ComputeHashAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Valida que un archivo no está vacío y tiene un tamaño razonable.
    /// </summary>
    bool ValidateSize(string filePath);

    /// <summary>
    /// Valida que las cabeceras del archivo corresponden al tipo esperado.
    /// </summary>
    /// <param name="filePath">Ruta del archivo.</param>
    /// <param name="expectedCategory">Categoría esperada.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task<bool> ValidateHeadersAsync(string filePath, FileCategory expectedCategory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Genera un reporte completo de validación para un archivo.
    /// </summary>
    /// <param name="filePath">Ruta del archivo a validar.</param>
    /// <param name="expectedCategory">Categoría esperada.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task<ValidationReport> GenerateReportAsync(string filePath, FileCategory expectedCategory, CancellationToken cancellationToken = default);
}
