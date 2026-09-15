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

    public FileCategory SupportedCategory => FileCategory.Document;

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

            bool hasContentTypes = false;
            bool hasMainDocument = false;

            // Recomprimir el archivo en un nuevo ZIP
            using (var originalStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var originalArchive = new ZipArchive(originalStream, ZipArchiveMode.Read))
            using (var newStream = new FileStream(outputPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var newArchive = new ZipArchive(newStream, ZipArchiveMode.Create))
            {
                foreach (var entry in originalArchive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var entryName = entry.FullName;

                    // Detectar macros, firmas o cifrado
                    if (entryName.Contains("vbaProject.bin", StringComparison.OrdinalIgnoreCase) ||
                        entryName.Contains("_xmlsignatures", StringComparison.OrdinalIgnoreCase) ||
                        entryName.Contains("EncryptionInfo", StringComparison.OrdinalIgnoreCase))
                    {
                        return CompressionResult.Failure(
                            "No se soportan archivos de Office con macros, cifrados o firmados.", inputInfo.Length);
                    }

                    // Validación de paquete OOXML
                    if (entryName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                        hasContentTypes = true;

                    if (entryName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase) ||
                        entryName.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase) ||
                        entryName.Equals("ppt/presentation.xml", StringComparison.OrdinalIgnoreCase))
                        hasMainDocument = true;

                    var newEntry = newArchive.CreateEntry(entryName, CompressionLevel.SmallestSize);
                    using var originalEntryStream = entry.Open();
                    using var newEntryStream = newEntry.Open();
                    await originalEntryStream.CopyToAsync(newEntryStream, cancellationToken);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (!hasContentTypes || !hasMainDocument)
            {
                File.Delete(outputPath);
                return CompressionResult.Failure("El archivo no es un paquete válido de Office OOXML.", inputInfo.Length);
            }

            var outputInfo = new FileInfo(outputPath);

            // Validar tamaño resultante
            if (outputInfo.Length >= inputInfo.Length)
            {
                File.Delete(outputPath);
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
            // Ocurre si el archivo original no es un ZIP válido (ej: archivo cifrado OLE)
            if (File.Exists(outputPath)) File.Delete(outputPath);
            return CompressionResult.Failure("El archivo no es un paquete ZIP válido (posible cifrado legacy).", inputInfo.Length);
        }
        catch (OperationCanceledException)
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
            return CompressionResult.Failure("La compresión de Office fue cancelada por el usuario.", inputInfo.Length);
        }
        catch (Exception ex)
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
            return CompressionResult.Failure($"Error durante la compresión de Office: {ex.Message}", inputInfo.Length);
        }
    }

    public bool CanProcess(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return SupportedExtensions.Contains(extension);
    }
}
