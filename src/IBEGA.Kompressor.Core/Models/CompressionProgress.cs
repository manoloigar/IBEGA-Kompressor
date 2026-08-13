namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Representa el progreso detallado de una operación de compresión.
/// </summary>
public readonly struct CompressionProgress
{
    /// <summary>Nombre del archivo actual en proceso.</summary>
    public string CurrentFile { get; }

    /// <summary>Progreso del archivo actual (0.0 a 1.0).</summary>
    public double CurrentFileProgress { get; }

    /// <summary>Progreso global de la operación (0.0 a 1.0).</summary>
    public double OverallProgress { get; }

    /// <summary>Cantidad de archivos procesados exitosamente hasta ahora.</summary>
    public int ProcessedFiles { get; }

    /// <summary>Cantidad total de archivos a procesar en este trabajo.</summary>
    public int TotalFiles { get; }

    public CompressionProgress(
        string currentFile,
        double currentFileProgress,
        double overallProgress,
        int processedFiles,
        int totalFiles)
    {
        CurrentFile = currentFile;
        CurrentFileProgress = currentFileProgress;
        OverallProgress = overallProgress;
        ProcessedFiles = processedFiles;
        TotalFiles = totalFiles;
    }
}
