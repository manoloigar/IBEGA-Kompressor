namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Representa una tarea de compresión individual.
/// Contiene toda la información necesaria para procesar un archivo.
/// </summary>
public sealed class CompressionJob
{
    /// <summary>Identificador único del trabajo.</summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Ruta completa del archivo original (nunca se modifica).</summary>
    public required string InputPath { get; init; }

    /// <summary>Ruta completa donde se guardará el resultado.</summary>
    public required string OutputPath { get; init; }

    /// <summary>Categoría detectada del archivo.</summary>
    public FileCategory Category { get; set; } = FileCategory.Unknown;

    /// <summary>Nombre del archivo original (solo nombre, sin ruta).</summary>
    public string FileName => Path.GetFileName(InputPath);

    /// <summary>Tamaño del archivo original en bytes.</summary>
    public long OriginalSizeBytes { get; set; }

    /// <summary>Momento en que se creó el trabajo.</summary>
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;

    /// <summary>Estado actual del trabajo.</summary>
    public CompressionJobStatus Status { get; set; } = CompressionJobStatus.Pending;

    /// <summary>Mensaje de error si el trabajo falló.</summary>
    public string? ErrorMessage { get; set; }
}

/// <summary>
/// Estados posibles de un trabajo de compresión.
/// </summary>
public enum CompressionJobStatus
{
    /// <summary>Pendiente de procesar.</summary>
    Pending,

    /// <summary>Categorizando el archivo.</summary>
    Categorizing,

    /// <summary>Comprimiendo (en progreso).</summary>
    Compressing,

    /// <summary>Validando el resultado.</summary>
    Validating,

    /// <summary>Completado exitosamente.</summary>
    Completed,

    /// <summary>Falló durante el proceso.</summary>
    Failed,

    /// <summary>Cancelado por el usuario.</summary>
    Cancelled
}
