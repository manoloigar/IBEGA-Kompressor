namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Servicio para gestionar la configuración de la aplicación.
/// Incluye la ruta de salida configurable por el usuario.
/// </summary>
public interface ISettingsService
{
    /// <summary>
    /// Ruta del directorio de salida donde se guardan los archivos comprimidos.
    /// Si es null, se solicitará al usuario antes de la primera operación.
    /// </summary>
    string? OutputDirectory { get; set; }

    /// <summary>
    /// Idioma actual de la interfaz ("es" o "en").
    /// </summary>
    string Language { get; set; }

    /// <summary>
    /// Calidad de compresión por defecto (0-100).
    /// </summary>
    int DefaultQuality { get; set; }

    /// <summary>
    /// Si es true, abre la carpeta de destino al terminar un lote con éxito.
    /// </summary>
    bool OpenOutputFolderWhenDone { get; set; }

    /// <summary>
    /// Aviso de la última carga. Es null si el archivo se leyó bien o todavía no existía.
    /// Si el JSON estaba dañado, indica que quedó una copia .bak y que se usan los valores predeterminados.
    /// </summary>
    string? LoadWarning { get; }

    /// <summary>
    /// Guarda la configuración actual a disco.
    /// </summary>
    Task SaveAsync();

    /// <summary>
    /// Carga la configuración desde disco.
    /// </summary>
    Task LoadAsync();
}
