namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Reporte de validación generado después de cada compresión.
/// Confirma que el resultado es íntegro y no está corrupto.
/// </summary>
public sealed class ValidationReport
{
    /// <summary>Si la validación fue exitosa.</summary>
    public required bool IsValid { get; init; }

    /// <summary>Ruta del archivo validado.</summary>
    public required string FilePath { get; init; }

    /// <summary>Tamaño del archivo en bytes.</summary>
    public long FileSizeBytes { get; init; }

    /// <summary>Hash SHA-256 del archivo.</summary>
    public string? Sha256Hash { get; init; }

    /// <summary>Si el archivo tiene un tamaño razonable (no vacío, no cero bytes).</summary>
    public bool HasValidSize { get; init; }

    /// <summary>Si las cabeceras del archivo corresponden al tipo esperado.</summary>
    public bool HasValidHeaders { get; init; }

    /// <summary>Lista de problemas encontrados durante la validación.</summary>
    public IReadOnlyList<string> Issues { get; init; } = [];

    /// <summary>Momento de la validación.</summary>
    public DateTimeOffset ValidatedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>Crea un reporte de validación exitosa.</summary>
    public static ValidationReport Valid(string filePath, long size, string hash) => new()
    {
        IsValid = true,
        FilePath = filePath,
        FileSizeBytes = size,
        Sha256Hash = hash,
        HasValidSize = true,
        HasValidHeaders = true,
        Issues = [],
        ValidatedAt = DateTimeOffset.Now
    };

    /// <summary>Crea un reporte de validación fallida.</summary>
    public static ValidationReport Invalid(string filePath, params string[] issues) => new()
    {
        IsValid = false,
        FilePath = filePath,
        Issues = issues,
        ValidatedAt = DateTimeOffset.Now
    };
}
