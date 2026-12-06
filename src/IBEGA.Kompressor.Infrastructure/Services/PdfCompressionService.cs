using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Recomprime un PDF localmente: Flate en streams sin filtro, JPEG en
/// imágenes DCTDecode, y un rebuild PDFsharp. Se queda con el más pequeño.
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

            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var flateCandidate = outputPath + ".flate.pdf";
            var rebuiltCandidate = outputPath + ".rebuild.pdf";
            TryDelete(flateCandidate);
            TryDelete(rebuiltCandidate);

            var rewrite = await PdfUnfilteredStreamCompressor.TryWrite(
                    inputPath,
                    flateCandidate,
                    options.Quality,
                    WinRtJpegBytesRecompressor.RecompressAsync,
                    cancellationToken).ConfigureAwait(false);
            if (rewrite.PassThroughOriginal)
            {
                TryDelete(flateCandidate);
                TryDelete(rebuiltCandidate);
                if (IsEncryptedPdf(inputPath))
                {
                    // Un PDF cifrado no se reescribe: no es un éxito, no hay mejora.
                    TryDelete(outputPath);
                    progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 1, 1, 1, 1));
                    return CompressionResult.Skipped("Sin mejora", inputInfo.Length);
                }

                // Un flujo que superaría el tope al inflarlo: se conserva el original.
                File.Copy(inputPath, outputPath, overwrite: true);
                progress?.Report(new CompressionProgress(Path.GetFileName(inputPath), 1, 1, 1, 1));
                return CompressionResult.Successful(
                    outputPath,
                    inputInfo.Length,
                    new FileInfo(outputPath).Length,
                    string.Empty,
                    string.Empty,
                    TimeSpan.Zero);
            }

            string? bestPath = null;
            var bestSize = long.MaxValue;
            if (rewrite.WroteSmallerFile)
            {
                ConsiderCandidate(flateCandidate, inputInfo.Length, ref bestPath, ref bestSize);
            }

            // Importar página por página tira marcadores, formulario, adjuntos
            // y rótulos. Si el catálogo los trae, solo vale el camino que reescribe
            // los objetos, o el original cuando ese camino no ahorra.
            var keepStructure = false;
            try
            {
                keepStructure = PdfDocumentStructure.CatalogKeepsDocumentStructure(File.ReadAllBytes(inputPath));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                keepStructure = false;
            }

            if (!keepStructure)
            {
                try
                {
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

                    if (document.PageCount > 0)
                    {
                        document.Save(rebuiltCandidate);
                        ClosePdf(ref document, ref source, ref inputStream);
                        ConsiderCandidate(rebuiltCandidate, inputInfo.Length, ref bestPath, ref bestSize);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ClosePdf(ref document, ref source, ref inputStream);
                }
            }

            ClosePdf(ref document, ref source, ref inputStream);
            cancellationToken.ThrowIfCancellationRequested();

            if (bestPath == null)
            {
                TryDelete(outputPath);
                TryDelete(flateCandidate);
                TryDelete(rebuiltCandidate);
                return CompressionResult.Skipped(
                    "El PDF no se redujo; se descartó el resultado para no aumentar su tamaño.",
                    inputInfo.Length);
            }

            if (!string.Equals(bestPath, outputPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(bestPath, outputPath, overwrite: true);
            }

            TryDelete(flateCandidate);
            TryDelete(rebuiltCandidate);

            var outputSize = new FileInfo(outputPath).Length;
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
            ClosePdf(ref document, ref source, ref inputStream);
        }
    }

    public bool CanProcess(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEncryptedPdf(string inputPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(inputPath);
            return PdfDocumentStructure.TryRead(bytes, out var trailer) && trailer.HasEncrypt;
        }
        catch (IOException)
        {
            return false;
        }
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

    private static void ClosePdf(ref PdfDocument? document, ref PdfDocument? source, ref FileStream? inputStream)
    {
        document?.Close();
        document = null;
        source?.Close();
        source = null;
        inputStream?.Dispose();
        inputStream = null;
    }

    private static void ConsiderCandidate(string candidatePath, long originalSize, ref string? bestPath, ref long bestSize)
    {
        if (!File.Exists(candidatePath))
        {
            return;
        }

        var size = new FileInfo(candidatePath).Length;
        if (size <= 0 || size >= originalSize || size >= bestSize)
        {
            return;
        }

        bestPath = candidatePath;
        bestSize = size;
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
