namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Gestiona archivos temporales de forma segura.
/// Garantiza que los temporales se limpien siempre, incluso ante errores.
/// </summary>
public interface ITempFileManager : IDisposable
{
    /// <summary>
    /// Crea un archivo temporal con la extensión especificada.
    /// El archivo se crea en una carpeta dedicada con nombre GUID.
    /// </summary>
    /// <param name="extension">Extensión del archivo (ej: ".pdf", ".jpg").</param>
    /// <returns>Ruta completa del archivo temporal creado.</returns>
    string CreateTempFile(string extension);

    /// <summary>
    /// Elimina un archivo temporal de forma segura (no lanza excepciones).
    /// </summary>
    /// <param name="tempFilePath">Ruta del archivo temporal.</param>
    /// <returns>True si se eliminó correctamente.</returns>
    bool DeleteTempFile(string tempFilePath);

    /// <summary>
    /// Limpia todos los archivos temporales huérfanos.
    /// Se ejecuta al inicio de la aplicación.
    /// </summary>
    /// <returns>Número de archivos eliminados.</returns>
    int CleanupOrphans();

    /// <summary>
    /// Obtiene la ruta del directorio temporal de IBEGA Kompressor.
    /// </summary>
    string TempDirectory { get; }

    /// <summary>
    /// Registra un archivo temporal para seguimiento.
    /// Se eliminará automáticamente al llamar Dispose.
    /// </summary>
    void TrackTempFile(string tempFilePath);
}
