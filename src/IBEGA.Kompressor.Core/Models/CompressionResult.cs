namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Resultado de una operación de compresión.
/// Contiene métricas de tamaño, hash de integridad y estado.
/// </summary>
public sealed class CompressionResult
{
    /// <summary>Si la compresión fue exitosa.</summary>
    public required bool Success { get; init; }

    /// <summary>Ruta del archivo de salida (solo si fue exitoso).</summary>
    public string? OutputPath { get; init; }

    /// <summary>Tamaño original en bytes.</summary>
    public long OriginalSizeBytes { get; init; }

    /// <summary>Tamaño comprimido en bytes.</summary>
    public long CompressedSizeBytes { get; init; }

    /// <summary>Porcentaje de reducción (0-100).</summary>
    public double CompressionRatio =>
        OriginalSizeBytes > 0
            ? Math.Round((1.0 - (double)CompressedSizeBytes / OriginalSizeBytes) * 100, 2)
            : 0;

    /// <summary>Porcentaje de ahorro (alias de CompressionRatio).</summary>
    public double SavingsPercentage => CompressionRatio;

    /// <summary>Hash SHA-256 del archivo original.</summary>
    public string? OriginalHash { get; init; }

    /// <summary>Hash SHA-256 del archivo comprimido.</summary>
    public string? CompressedHash { get; init; }

    /// <summary>Tiempo que tomó la compresión.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>Mensaje de error o motivo de omisión.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Indica que se evaluó el archivo, pero se descartó el resultado porque
    /// no ofrecía una reducción de tamaño.
    /// </summary>
    public bool WasSkipped { get; init; }

    /// <summary>Momento en que se completó la operación.</summary>
    public DateTimeOffset CompletedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>Crea un resultado exitoso.</summary>
    public static CompressionResult Successful(
        string outputPath,
        long originalSize,
        long compressedSize,
        string originalHash,
        string compressedHash,
        TimeSpan duration) => new()
    {
        Success = true,
        OutputPath = outputPath,
        OriginalSizeBytes = originalSize,
        CompressedSizeBytes = compressedSize,
        OriginalHash = originalHash,
        CompressedHash = compressedHash,
        Duration = duration,
        CompletedAt = DateTimeOffset.Now
    };

    /// <summary>Crea un resultado fallido.</summary>
    public static CompressionResult Failure(string errorMessage, long originalSize = 0) => new()
    {
        Success = false,
        ErrorMessage = errorMessage,
        OriginalSizeBytes = originalSize,
        CompletedAt = DateTimeOffset.Now
    };

    /// <summary>Crea un resultado omitido sin modificar el archivo original.</summary>
    public static CompressionResult Skipped(string reason, long originalSize) => new()
    {
        Success = false,
        WasSkipped = true,
        ErrorMessage = reason,
        OriginalSizeBytes = originalSize,
        CompletedAt = DateTimeOffset.Now
    };
}
