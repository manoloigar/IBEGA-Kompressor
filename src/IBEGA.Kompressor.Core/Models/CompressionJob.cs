using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Representa una tarea de compresión individual.
/// Contiene toda la información necesaria para procesar un archivo.
/// </summary>
public sealed class CompressionJob : INotifyPropertyChanged
{
    private FileCategory _category = FileCategory.Unknown;
    private long _originalSizeBytes;
    private CompressionJobStatus _status = CompressionJobStatus.Pending;
    private string? _errorMessage;
    private string? _currentFileProcessing;
    private double _currentFileProgress;
    private long _compressedSizeBytes;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Identificador único del trabajo.</summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Rutas completas de los archivos originales a comprimir.</summary>
    public required IReadOnlyList<string> InputPaths { get; init; }

    /// <summary>Ruta completa donde se guardará el resultado.</summary>
    public required string OutputPath { get; set; }

    /// <summary>Categoría detectada del trabajo.</summary>
    public FileCategory Category
    {
        get => _category;
        set => SetProperty(ref _category, value);
    }

    /// <summary>Nombre representativo del trabajo.</summary>
    public string FileName 
    {
        get
        {
            if (InputPaths == null || InputPaths.Count == 0) return "EmptyJob";
            if (InputPaths.Count == 1) return Path.GetFileName(InputPaths[0]);
            
            // Si todos están en el mismo directorio, usar el nombre del directorio
            var firstDir = Path.GetDirectoryName(InputPaths[0]);
            if (!string.IsNullOrEmpty(firstDir) && InputPaths.All(p => Path.GetDirectoryName(p) == firstDir))
            {
                return Path.GetFileName(firstDir) + ".ibk";
            }
            return "Archive.ibk";
        }
    }

    /// <summary>Texto que indica la cantidad de archivos/rutas seleccionadas.</summary>
    public string FileCountText => InputPaths != null ? $"{InputPaths.Count} elemento(s)" : "0 elementos";

    /// <summary>Tamaño del archivo original en bytes.</summary>
    public long OriginalSizeBytes
    {
        get => _originalSizeBytes;
        set => SetProperty(ref _originalSizeBytes, value);
    }

    /// <summary>Tamaño del archivo comprimido en bytes (0 si aún no hay resultado).</summary>
    public long CompressedSizeBytes
    {
        get => _compressedSizeBytes;
        set => SetProperty(ref _compressedSizeBytes, value);
    }

    /// <summary>Texto de estado para la lista (ahorro, omisión o error).</summary>
    public string StatusDetail
    {
        get
        {
            return Status switch
            {
                CompressionJobStatus.Completed when CompressedSizeBytes > 0 && OriginalSizeBytes > 0
                    => $"{Math.Round((1.0 - (double)CompressedSizeBytes / OriginalSizeBytes) * 100, 0)}% menos · {FormatBytes(CompressedSizeBytes)}",
                CompressionJobStatus.Skipped => string.IsNullOrWhiteSpace(ErrorMessage)
                    ? "Sin ahorro; se conservó el original"
                    : ErrorMessage,
                CompressionJobStatus.Failed => string.IsNullOrWhiteSpace(ErrorMessage) ? "Error" : ErrorMessage,
                CompressionJobStatus.Cancelled => "Cancelado",
                CompressionJobStatus.Compressing => "Comprimiendo…",
                CompressionJobStatus.Validating => "Validando…",
                CompressionJobStatus.Categorizing => "Analizando…",
                _ => "En cola"
            };
        }
    }

    /// <summary>Momento en que se creó el trabajo.</summary>
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;

    /// <summary>Estado actual del trabajo.</summary>
    public CompressionJobStatus Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    /// <summary>Mensaje de error si el trabajo falló.</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        set => SetProperty(ref _errorMessage, value);
    }

    /// <summary>Archivo actualmente en proceso de compresión.</summary>
    public string? CurrentFileProcessing
    {
        get => _currentFileProcessing;
        set => SetProperty(ref _currentFileProcessing, value);
    }

    /// <summary>Progreso del archivo actual (0.0 a 1.0).</summary>
    public double CurrentFileProgress
    {
        get => _currentFileProgress;
        set => SetProperty(ref _currentFileProgress, value);
    }

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName is nameof(Status) or nameof(ErrorMessage) or nameof(CompressedSizeBytes) or nameof(OriginalSizeBytes))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusDetail)));
        }
    }

    private static string FormatBytes(long bytes)
    {
        var abs = Math.Abs(bytes);
        string[] suffixes = ["B", "KB", "MB", "GB"];
        var order = 0;
        double size = abs;
        while (size >= 1024 && order < suffixes.Length - 1)
        {
            order++;
            size /= 1024;
        }

        return $"{size:0.##} {suffixes[order]}";
    }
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
    Cancelled,

    /// <summary>Omitido porque el resultado no reducía el tamaño.</summary>
    Skipped
}
