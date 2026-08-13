using System.IO.Compression;
using System.Security.Cryptography;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Implementación de IValidationService.
/// Valida integridad de archivos usando SHA-256, tamaño y magic bytes.
/// </summary>
public sealed class ValidationService : IValidationService
{
    // Magic bytes conocidos para cada tipo de archivo
    private static readonly Dictionary<FileCategory, byte[][]> MagicBytes = new()
    {
        [FileCategory.Pdf] = [
            [0x25, 0x50, 0x44, 0x46]  // %PDF
        ],
        [FileCategory.Image] = [
            [0xFF, 0xD8, 0xFF],              // JPEG
            [0x89, 0x50, 0x4E, 0x47],        // PNG
            [0x52, 0x49, 0x46, 0x46],        // WebP (RIFF)
            [0x42, 0x4D],                     // BMP
            [0x49, 0x49, 0x2A, 0x00],        // TIFF (little-endian)
            [0x4D, 0x4D, 0x00, 0x2A]         // TIFF (big-endian)
        ],
        [FileCategory.Archive] = [
            [0x50, 0x4B, 0x03, 0x04],        // ZIP / DOCX / XLSX / PPTX
            [0x50, 0x4B, 0x05, 0x06],        // ZIP (empty)
            [0x50, 0x4B, 0x07, 0x08],        // ZIP (spanned)
            [0x37, 0x7A, 0xBC, 0xAF],        // 7z
            [0x52, 0x61, 0x72, 0x21]         // RAR
        ],
        [FileCategory.Office] = [
            [0x50, 0x4B, 0x03, 0x04]         // Office (OOXML = ZIP)
        ]
    };

    /// <inheritdoc />
    public async Task<string> ComputeHashAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("El archivo no existe.", filePath);
        }

        using var stream = File.OpenRead(filePath);
        var hashBytes = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    /// <inheritdoc />
    public bool ValidateSize(string filePath)
    {
        if (!File.Exists(filePath)) return false;

        var info = new FileInfo(filePath);
        return info.Length > 0;
    }

    /// <inheritdoc />
    public async Task<bool> ValidateHeadersAsync(
        string filePath,
        FileCategory expectedCategory,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath)) return false;
        if (expectedCategory == FileCategory.Unknown) return true;

        if (!MagicBytes.TryGetValue(expectedCategory, out var signatures))
        {
            return true; // Sin firma conocida, aceptamos
        }

        var maxLength = signatures.Max(s => s.Length);
        var buffer = new byte[maxLength];

        await using var stream = File.OpenRead(filePath);
        var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, maxLength), cancellationToken);

        if (bytesRead < signatures.Min(s => s.Length))
        {
            return false;
        }

        return signatures.Any(sig =>
            bytesRead >= sig.Length &&
            buffer.AsSpan(0, sig.Length).SequenceEqual(sig));
    }

    /// <inheritdoc />
    public async Task<ValidationReport> GenerateReportAsync(
        string filePath,
        FileCategory expectedCategory,
        CancellationToken cancellationToken = default)
    {
        var issues = new List<string>();

        if (!File.Exists(filePath))
        {
            return ValidationReport.Invalid(filePath, "El archivo no existe.");
        }

        var hasValidSize = ValidateSize(filePath);
        if (!hasValidSize)
        {
            issues.Add("El archivo está vacío (0 bytes).");
        }

        var hasValidHeaders = await ValidateHeadersAsync(filePath, expectedCategory, cancellationToken);
        if (!hasValidHeaders)
        {
            issues.Add($"Las cabeceras del archivo no corresponden al tipo esperado ({expectedCategory}).");
        }
        else if (expectedCategory == FileCategory.Archive)
        {
            // Validación profunda para ZIP
            try
            {
                using var archive = ZipFile.OpenRead(filePath);
                var entries = archive.Entries.Count; // Acceder fuerza la lectura del directorio central
            }
            catch (Exception ex)
            {
                issues.Add($"El archivo ZIP está corrupto o es inválido: {ex.Message}");
            }
        }

        var fileInfo = new FileInfo(filePath);
        var hash = hasValidSize
            ? await ComputeHashAsync(filePath, cancellationToken)
            : null;

        if (issues.Count > 0)
        {
            return new ValidationReport
            {
                IsValid = false,
                FilePath = filePath,
                FileSizeBytes = fileInfo.Length,
                Sha256Hash = hash,
                HasValidSize = hasValidSize,
                HasValidHeaders = hasValidHeaders,
                Issues = issues
            };
        }

        return ValidationReport.Valid(filePath, fileInfo.Length, hash!);
    }
}
