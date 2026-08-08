using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Contrato para módulos de compresión.
/// Cada tipo de archivo (PDF, imagen, ZIP, Office) tiene su propia implementación.
/// </summary>
public interface ICompressionService
{
    /// <summary>
    /// Categoría de archivo que este servicio puede comprimir.
    /// </summary>
    FileCategory SupportedCategory { get; }

    /// <summary>
    /// Comprime un archivo de entrada y escribe el resultado en la ruta de salida.
    /// </summary>
    /// <param name="inputPath">Ruta del archivo original (NO se modifica).</param>
    /// <param name="outputPath">Ruta donde escribir el archivo comprimido.</param>
    /// <param name="options">Opciones de compresión.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <param name="progress">Progreso de la operación (0.0 a 1.0).</param>
    /// <returns>Resultado de la compresión.</returns>
    Task<CompressionResult> CompressAsync(
        string inputPath,
        string outputPath,
        CompressionOptions options,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null);

    /// <summary>
    /// Verifica si este servicio puede procesar el archivo dado.
    /// </summary>
    bool CanProcess(string filePath);
}
