using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Implementación de ITempFileManager que gestiona archivos temporales
/// en una carpeta dedicada dentro del directorio temporal del sistema.
/// </summary>
public sealed class TempFileManager : ITempFileManager
{
    private readonly HashSet<string> _trackedFiles = [];
    private readonly object _lock = new();
    private bool _disposed;

    /// <inheritdoc />
    public string TempDirectory { get; }

    public TempFileManager()
    {
        TempDirectory = Path.Combine(Path.GetTempPath(), "IBEGA-Kompressor");
        Directory.CreateDirectory(TempDirectory);
    }

    /// <summary>
    /// Constructor para testing: permite inyectar una carpeta temporal personalizada.
    /// </summary>
    public TempFileManager(string customTempDirectory)
    {
        TempDirectory = customTempDirectory;
        Directory.CreateDirectory(TempDirectory);
    }

    /// <inheritdoc />
    public string CreateTempFile(string extension)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(extension))
        {
            throw new ArgumentException("La extensión no puede estar vacía.", nameof(extension));
        }

        // Normalizar extensión
        if (!extension.StartsWith('.'))
        {
            extension = "." + extension;
        }

        var fileName = $"{Guid.NewGuid()}{extension}";
        var tempPath = Path.Combine(TempDirectory, fileName);

        // Crear el archivo vacío para reservar la ruta
        using (File.Create(tempPath)) { }

        TrackTempFile(tempPath);
        return tempPath;
    }

    /// <inheritdoc />
    public bool DeleteTempFile(string tempFilePath)
    {
        try
        {
            if (File.Exists(tempFilePath))
            {
                File.Delete(tempFilePath);
            }

            lock (_lock)
            {
                _trackedFiles.Remove(tempFilePath);
            }

            return true;
        }
        catch
        {
            // Nunca lanza excepciones en limpieza
            return false;
        }
    }

    /// <inheritdoc />
    public int CleanupOrphans()
    {
        var count = 0;

        try
        {
            if (!Directory.Exists(TempDirectory))
            {
                return 0;
            }

            foreach (var file in Directory.GetFiles(TempDirectory))
            {
                try
                {
                    File.Delete(file);
                    count++;
                }
                catch
                {
                    // Si un archivo está en uso, lo saltamos
                }
            }
        }
        catch
        {
            // Error accediendo al directorio - no interrumpir la app
        }

        return count;
    }

    /// <inheritdoc />
    public void TrackTempFile(string tempFilePath)
    {
        lock (_lock)
        {
            _trackedFiles.Add(tempFilePath);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_lock)
        {
            foreach (var file in _trackedFiles)
            {
                try
                {
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                    }
                }
                catch
                {
                    // Limpieza de mejor esfuerzo
                }
            }

            _trackedFiles.Clear();
        }
    }
}
