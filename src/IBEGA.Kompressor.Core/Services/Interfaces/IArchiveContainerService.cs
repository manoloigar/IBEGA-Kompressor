using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Contenedor de archivo (ZIP de compatibilidad o IBK de producto).
/// El orquestador usa la extensión declarada en lugar de hardcodear .zip.
/// </summary>
public interface IArchiveContainerService : ICompressionService
{
    /// <summary>Extensión de salida incluyendo el punto, por ejemplo <c>.ibk</c>.</summary>
    string ArchiveExtension { get; }

    /// <summary>True si el archivo es un contenedor de este servicio.</summary>
    bool CanExtract(string archivePath);

    /// <summary>True si el contenedor está cifrado y hace falta contraseña.</summary>
    bool RequiresPassword(string archivePath);

    /// <summary>Extrae un contenedor creado por este servicio.</summary>
    Task ExtractAsync(
        string archivePath,
        string destinationDirectory,
        CompressionOptions options,
        CancellationToken cancellationToken = default);
}
