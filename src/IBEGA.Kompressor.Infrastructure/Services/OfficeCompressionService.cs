using System.IO.Compression;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Compresor específico para archivos de Office (OOXML: .docx, .xlsx, .pptx).
/// Recomprime el paquete internamente con máxima compresión ZIP.
/// </summary>
public sealed class OfficeCompressionService : ICompressionService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx",
        ".xlsx",
        ".pptx"
    };

    public FileCategory SupportedCategory => FileCategory.Office;

    public async Task<CompressionResult> CompressAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CompressionOptions options,
        CancellationToken cancellationToken = default,
        IProgress<CompressionProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (inputPaths.Count != 1 || !CanProcess(inputPaths[0]))
        {
            return CompressionResult.Failure("El compresor de Office requiere un único archivo .docx, .xlsx o .pptx.");
        }

        var inputPath = inputPaths[0];
        var inputInfo = new FileInfo(inputPath);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 0, 0, 0, 1));

            var inspection = InspectPackage(inputPath);
            if (inspection.RejectedReason != null)
            {
                TryDelete(outputPath);
                return CompressionResult.Failure(inspection.RejectedReason, inputInfo.Length);
            }

            if (!inspection.HasContentTypes || !inspection.HasMainDocument)
            {
                TryDelete(outputPath);
                return CompressionResult.Failure("El archivo no es un paquete válido de Office OOXML.", inputInfo.Length);
            }

            await WriteRecompressedAsync(inputPath, outputPath, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var outputInfo = new FileInfo(outputPath);
            if (outputInfo.Length >= inputInfo.Length)
            {
                TryDelete(outputPath);
                return CompressionResult.Skipped(
                    "El documento no se redujo; se descartó el resultado para no aumentar su tamaño.",
                    inputInfo.Length);
            }

            progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 1, 1, 1, 1));
            return CompressionResult.Successful(
                outputPath,
                inputInfo.Length,
                outputInfo.Length,
                string.Empty,
                string.Empty,
                TimeSpan.Zero);
        }
        catch (InvalidDataException)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure("El archivo no es un paquete ZIP válido (posible cifrado legacy).", inputInfo.Length);
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure("La compresión de Office fue cancelada por el usuario.", inputInfo.Length);
        }
        catch (Exception ex)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure($"Error durante la compresión de Office: {ex.Message}", inputInfo.Length);
        }
    }

    public bool CanProcess(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return SupportedExtensions.Contains(extension);
    }

    private static PackageInspection InspectPackage(string inputPath)
    {
        using var originalStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var originalArchive = new ZipArchive(originalStream, ZipArchiveMode.Read);

        var inspection = new PackageInspection();
        foreach (var entry in originalArchive.Entries)
        {
            var entryName = entry.FullName.Replace('\\', '/');
            if (IsUnsupportedOfficeEntry(entryName))
            {
                inspection.RejectedReason =
                    "No se soportan archivos de Office con macros, cifrados o firmados.";
                return inspection;
            }

            if (entryName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
            {
                inspection.HasContentTypes = true;
            }

            if (entryName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase) ||
                entryName.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase) ||
                entryName.Equals("ppt/presentation.xml", StringComparison.OrdinalIgnoreCase))
            {
                inspection.HasMainDocument = true;
            }
        }

        return inspection;
    }

    private static async Task WriteRecompressedAsync(
        string inputPath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        using var originalStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var originalArchive = new ZipArchive(originalStream, ZipArchiveMode.Read);
        await using var newStream = new FileStream(outputPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var newArchive = new ZipArchive(newStream, ZipArchiveMode.Create, leaveOpen: true);

        foreach (var entry in originalArchive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var newEntry = newArchive.CreateEntry(entry.FullName, CompressionLevel.SmallestSize);
            await using var originalEntryStream = entry.Open();
            await using var newEntryStream = newEntry.Open();
            await originalEntryStream.CopyToAsync(newEntryStream, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsUnsupportedOfficeEntry(string entryName)
    {
        var fileName = Path.GetFileName(entryName.Replace('\\', '/'));
        return entryName.Contains("vbaProject.bin", StringComparison.OrdinalIgnoreCase) ||
               entryName.Contains("_xmlsignatures", StringComparison.OrdinalIgnoreCase) ||
               entryName.Contains("EncryptionInfo", StringComparison.OrdinalIgnoreCase) ||
               fileName.Equals("vbaProject.bin", StringComparison.OrdinalIgnoreCase) ||
               fileName.Equals("EncryptionInfo", StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best-effort
        }
    }

    private sealed class PackageInspection
    {
        public bool HasContentTypes { get; set; }
        public bool HasMainDocument { get; set; }
        public string? RejectedReason { get; set; }
    }
}
