using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Detecta la categoría de un archivo basándose en su extensión y magic bytes.
/// </summary>
public interface IFileCategorizationService
{
    /// <summary>
    /// Categoriza un archivo por su ruta.
    /// Primero verifica la extensión, luego los magic bytes para confirmación.
    /// </summary>
    /// <param name="filePath">Ruta completa del archivo.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Categoría del archivo.</returns>
    Task<FileCategory> CategorizeAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifica si una categoría específica está soportada para compresión.
    /// </summary>
    bool IsCategorySupported(FileCategory category);

    /// <summary>
    /// Obtiene las extensiones de archivo soportadas para una categoría.
    /// </summary>
    IReadOnlyList<string> GetSupportedExtensions(FileCategory category);
}
