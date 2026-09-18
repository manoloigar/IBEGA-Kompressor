using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Recomprime un PDF localmente con PDFsharp (Flate máximo).
/// No reescribe el original; si no hay ahorro, descarta el candidato.
/// </summary>
public sealed class PdfCompressionService : ICompressionService
{
    public FileCategory SupportedCategory => FileCategory.Pdf;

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
            return CompressionResult.Failure(
                "El compresor PDF requiere un único archivo .pdf.");
        }

        var inputPath = inputPaths[0];
        var inputInfo = new FileInfo(inputPath);
        PdfDocument? source = null;
        PdfDocument? document = null;
        FileStream? inputStream = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 0, 0, 0, 1));

            inputStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            source = PdfReader.Open(inputStream, PdfDocumentOpenMode.Import);
            document = new PdfDocument();
            ApplyCompressionOptions(document, options.Quality);
            document.Version = source.Version;

            foreach (var page in source.Pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                document.AddPage(page);
            }

            if (document.PageCount == 0)
            {
                TryDelete(outputPath);
                return CompressionResult.Failure(
                    "El PDF no contiene páginas que se puedan recomprimir.", inputInfo.Length);
            }

            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            document.Save(outputPath);
            cancellationToken.ThrowIfCancellationRequested();

            var outputSize = new FileInfo(outputPath).Length;
            if (outputSize >= inputInfo.Length)
            {
                TryDelete(outputPath);
                return CompressionResult.Skipped(
                    "El PDF no se redujo; se descartó el resultado para no aumentar su tamaño.",
                    inputInfo.Length);
            }

            progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 1, 1, 1, 1));
            return CompressionResult.Successful(
                outputPath,
                inputInfo.Length,
                outputSize,
                string.Empty,
                string.Empty,
                TimeSpan.Zero);
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure(
                "La compresión PDF fue cancelada por el usuario.", inputInfo.Length);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryDelete(outputPath);
            var message = ex.GetType().Name.Contains("Reader", StringComparison.OrdinalIgnoreCase)
                ? $"No se pudo abrir el PDF (posible cifrado o archivo dañado): {ex.Message}"
                : $"Error durante la compresión PDF: {ex.Message}";
            return CompressionResult.Failure(message, inputInfo.Length);
        }
        finally
        {
            document?.Close();
            source?.Close();
            if (inputStream != null)
            {
                await inputStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public bool CanProcess(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyCompressionOptions(PdfDocument document, int quality)
    {
        document.Options.CompressContentStreams = true;
        document.Options.NoCompression = false;
        document.Options.EnableCcittCompressionForBilevelImages = quality <= 50;
        document.Options.FlateEncodeMode = quality >= 80
            ? PdfFlateEncodeMode.Default
            : PdfFlateEncodeMode.BestCompression;
        document.Options.UseFlateDecoderForJpegImages = quality <= 25
            ? PdfUseFlateDecoderForJpegImages.Always
            : PdfUseFlateDecoderForJpegImages.Automatic;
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
}
