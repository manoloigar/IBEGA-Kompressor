namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Categorías de archivo soportadas por IBEGA Kompressor.
/// Cada categoría tiene un ICompressionService dedicado.
/// </summary>
public enum FileCategory
{
    /// <summary>Tipo de archivo no reconocido o no soportado.</summary>
    Unknown = 0,

    /// <summary>Archivos PDF (.pdf).</summary>
    Pdf,

    /// <summary>Imágenes: JPEG, PNG, WebP, BMP, TIFF.</summary>
    Image,

    /// <summary>Archivos comprimidos: ZIP, 7z, RAR.</summary>
    Archive,

    /// <summary>Documentos Office: DOCX, XLSX, PPTX.</summary>
    Office
}
