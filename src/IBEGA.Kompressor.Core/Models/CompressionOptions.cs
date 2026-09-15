namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Opciones de compresión que se pasan a cada ICompressionService.
/// Cada módulo puede interpretar estas opciones según su tipo.
/// </summary>
public sealed class CompressionOptions
{
    /// <summary>
    /// Nivel de calidad (0-100). 
    /// 100 = máxima calidad (menor compresión), 0 = máxima compresión (menor calidad).
    /// No todos los módulos lo utilizan.
    /// </summary>
    public int Quality { get; init; } = 80;

    /// <summary>
    /// Si se debe preservar los metadatos del archivo (EXIF, propiedades, etc.).
    /// </summary>
    public bool PreserveMetadata { get; init; } = false;

    /// <summary>
    /// Opciones por defecto para una compresión balanceada.
    /// </summary>
    public static CompressionOptions Default => new();
}
