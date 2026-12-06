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
    /// True si este motor cifra la salida cuando <see cref="CompressionOptions.Password"/> tiene valor.
    /// Los formatos que no pueden cifrarse dejan el valor por defecto y el orquestador los sustituye
    /// por un contenedor que sí cifra, o rechaza el trabajo.
    /// </summary>
    bool CanEncrypt => false;

    /// <summary>
    /// Comprime un archivo de entrada y escribe el resultado en la ruta de salida.
    /// </summary>
    /// <param name="inputPaths">Rutas de los archivos originales (NO se modifican).</param>
    /// <param name="outputPath">Ruta donde escribir el archivo comprimido.</param>
    /// <param name="options">Opciones de compresión.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <param name="progress">Progreso de la operación (0.0 a 1.0).</param>
    /// <returns>Resultado de la compresión.</returns>
    Task<CompressionResult> CompressAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CompressionOptions options,
        CancellationToken cancellationToken = default,
        IProgress<CompressionProgress>? progress = null);

    /// <summary>
    /// Verifica si este servicio puede procesar el archivo dado.
    /// </summary>
    bool CanProcess(string filePath);
}
