using System.Diagnostics;
using System.Formats.Tar;
using System.Security.Cryptography;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;
using ZstdSharp;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Límites de extracción del contenedor IBK. El ratio admite la compresión fuerte de Zstandard
/// y corta una bomba pequeña; el tope de bytes y el de entradas acotan el resto.
/// </summary>
internal static class IbkExtractionLimits
{
    public const long MaxExtractedBytes = 8L * 1024 * 1024 * 1024;
    public const int MaxEntryCount = 100_000;
    public const long MaxExpansionRatio = 10_000;
}

/// <summary>
/// Contenedor de producto IBK: tar + Zstandard, con cifrado AES-256-GCM opcional.
/// Formato principal para carpetas, lotes y tipos sin motor específico (p. ej. PDF).
/// </summary>
public sealed class IbkContainerCompressionService : IArchiveContainerService
{
    /// <inheritdoc />
    public FileCategory SupportedCategory => FileCategory.Archive;

    /// <inheritdoc />
    public bool CanEncrypt => true;

    /// <inheritdoc />
    public string ArchiveExtension => ".ibk";

    /// <inheritdoc />
    public async Task<CompressionResult> CompressAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        CompressionOptions options,
        CancellationToken cancellationToken = default,
        IProgress<CompressionProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (inputPaths.Count == 0)
        {
            return CompressionResult.Failure("No se proporcionaron archivos de entrada.");
        }

        if (options.Encrypt && string.IsNullOrEmpty(options.Password))
        {
            return CompressionResult.Failure("Se solicitó cifrado pero no hay contraseña.");
        }

        var sw = Stopwatch.StartNew();
        byte[]? key = null;

        try
        {
            var files = CollectFiles(inputPaths);
            if (files.Count == 0)
            {
                return CompressionResult.Failure("No hay archivos válidos para comprimir.");
            }

            long totalBytes = files.Sum(f => f.Length);
            int totalFiles = files.Count;
            progress?.Report(new CompressionProgress(string.Empty, 0, 0.05, 0, totalFiles));

            await using (var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                if (options.Encrypt)
                {
                    var salt = RandomNumberGenerator.GetBytes(IbkContainerFormat.SaltSize);
                    key = IbkContainerFormat.DeriveKey(
                        options.Password!,
                        salt,
                        IbkContainerFormat.DefaultPbkdf2Iterations);
                    var header = IbkContainerFormat.WriteHeader(
                        output,
                        encrypted: true,
                        IbkContainerFormat.DefaultPbkdf2Iterations,
                        salt);
                    await using var crypto = new IbkEncryptingStream(output, key, header);
                    await WriteZstdTarAsync(files, crypto, options.Quality, cancellationToken, progress, totalBytes, totalFiles)
                        .ConfigureAwait(false);
                }
                else
                {
                    IbkContainerFormat.WriteHeader(output, encrypted: false, 0, ReadOnlySpan<byte>.Empty);
                    await WriteZstdTarAsync(files, output, options.Quality, cancellationToken, progress, totalBytes, totalFiles)
                        .ConfigureAwait(false);
                }
            }

            progress?.Report(new CompressionProgress("Completado", 1.0, 1.0, totalFiles, totalFiles));
            sw.Stop();
            var outputInfo = new FileInfo(outputPath);
            // Una contraseña pide confidencialidad: el contenedor cifrado se conserva
            // aunque el cifrado no reduzca el tamaño. Sin contraseña se sigue descartando.
            if (!options.Encrypt && outputInfo.Length >= totalBytes)
            {
                TryDelete(outputPath);
                return CompressionResult.Skipped(
                    $"Sin reducción: {FormatBytes(totalBytes)} no bajó (intento {FormatBytes(outputInfo.Length)}). El archivo ya está comprimido; el original no se tocó.",
                    totalBytes);
            }

            return CompressionResult.Successful(
                outputPath,
                totalBytes,
                outputInfo.Length,
                string.Empty,
                string.Empty,
                sw.Elapsed);
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure("La operación de compresión IBK fue cancelada por el usuario.");
        }
        catch (Exception ex)
        {
            TryDelete(outputPath);
            return CompressionResult.Failure($"Error durante la compresión IBK: {ex.Message}");
        }
        finally
        {
            if (key != null)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    /// <inheritdoc />
    public bool CanExtract(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
        {
            return false;
        }

        Span<byte> prefix = stackalloc byte[4];
        using var stream = File.OpenRead(archivePath);
        var read = stream.Read(prefix);
        return read >= 4 && IbkContainerFormat.HasMagic(prefix);
    }

    /// <inheritdoc />
    public bool RequiresPassword(string archivePath)
    {
        if (!CanExtract(archivePath))
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(archivePath);
            var header = IbkContainerFormat.ReadHeader(stream);
            return header.Encrypted;
        }
        catch (InvalidDataException)
        {
            // La UI pregunta la contraseña solo con true. Un IBK ilegible (v1 cifrado,
            // KDF fuera de rango, cabecera rota) se rechaza en ExtractAsync, que sí
            // muestra el error. Aquí no se deriva ninguna clave.
            return false;
        }
    }

    /// <inheritdoc />
    public async Task ExtractAsync(
        string archivePath,
        string destinationDirectory,
        CompressionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        Directory.CreateDirectory(destinationDirectory);

        var createdFiles = new List<string>();
        byte[]? key = null;
        try
        {
            await using var input = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            var header = IbkContainerFormat.ReadHeader(input);
            var archiveLength = input.Length;
            EnsureFreeDiskSpace(destinationDirectory, 1);

            Stream payload = input;
            IbkDecryptingStream? decrypt = null;
            if (header.Encrypted)
            {
                if (string.IsNullOrEmpty(options.Password))
                {
                    throw new InvalidDataException("El contenedor está cifrado y se requiere una contraseña.");
                }

                key = IbkContainerFormat.DeriveKey(options.Password, header.Salt, header.Iterations);
                decrypt = new IbkDecryptingStream(input, key, header.RawHeader);
                payload = decrypt;
            }

            try
            {
                await using var zstd = new DecompressionStream(payload);
                await using var reader = new TarReader(zstd, leaveOpen: true);
                await ExtractEntriesAsync(reader, destinationDirectory, archiveLength, createdFiles, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                decrypt?.Dispose();
            }
        }
        catch
        {
            foreach (var path in createdFiles)
            {
                TryDelete(path);
            }

            throw;
        }
        finally
        {
            if (key != null)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    /// <inheritdoc />
    public bool CanProcess(string filePath) => true;

    public static int MapQualityToZstdLevel(int quality) => quality switch
    {
        >= 80 => 6,
        >= 50 => 15,
        >= 30 => 19,
        _ => 22
    };

    private static async Task ExtractEntriesAsync(
        TarReader reader,
        string destinationDirectory,
        long archiveLength,
        List<string> createdFiles,
        CancellationToken cancellationToken)
    {
        long extractedBytes = 0;
        var entryCount = 0;
        TarEntry? entry;
        while ((entry = await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false)) != null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Valida tipo y ruta antes de crear nada. Una entrada rechazada aborta
            // y no deja archivos fuera del directorio de destino.
            var destination = IbkExtractionGuard.ResolveSafeDestination(destinationDirectory, entry);

            if (entryCount == IbkExtractionLimits.MaxEntryCount)
            {
                throw new InvalidDataException(
                    $"El contenedor supera el máximo de {IbkExtractionLimits.MaxEntryCount} entradas.");
            }

            entryCount++;

            if (entry.EntryType == TarEntryType.Directory)
            {
                IbkExtractionGuard.CreateDirectoryWithin(destinationDirectory, destination);
                if (entry.DataStream != null)
                {
                    // copyData: false deja el cuerpo en el flujo; hay que consumirlo
                    // para que la siguiente cabecera tar siga alineada.
                    var directoryDeclared = entry.Length < 0 ? 0 : entry.Length;
                    EnsureDeclaredFits(extractedBytes, directoryDeclared, archiveLength);
                    var drained = await CopyBoundedAsync(
                        entry.DataStream,
                        Stream.Null,
                        archiveLength,
                        extractedBytes,
                        cancellationToken).ConfigureAwait(false);
                    try
                    {
                        extractedBytes = checked(extractedBytes + Math.Max(directoryDeclared, drained));
                    }
                    catch (OverflowException)
                    {
                        throw new InvalidDataException("El tamaño declarado del contenedor IBK desborda el presupuesto de extracción.");
                    }
                }

                continue;
            }

            var declared = entry.Length;
            EnsureDeclaredFits(extractedBytes, declared, archiveLength);
            if (declared > 0)
            {
                EnsureFreeDiskSpace(destinationDirectory, declared);
            }

            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                IbkExtractionGuard.CreateDirectoryWithin(destinationDirectory, parent);
            }

            IbkExtractionGuard.RejectReparsePoint(destination);
            await using var destStream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            createdFiles.Add(destination);
            long written = 0;
            if (entry.DataStream != null)
            {
                written = await CopyBoundedAsync(entry.DataStream, destStream, archiveLength, extractedBytes, cancellationToken)
                    .ConfigureAwait(false);
            }

            try
            {
                extractedBytes = checked(extractedBytes + Math.Max(declared, written));
            }
            catch (OverflowException)
            {
                throw new InvalidDataException("El tamaño declarado del contenedor IBK desborda el presupuesto de extracción.");
            }
        }
    }

    private static List<(string FilePath, string EntryName, long Length)> CollectFiles(IReadOnlyList<string> inputPaths)
    {
        var files = new List<(string FilePath, string EntryName, long Length)>();
        var entryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in inputPaths)
        {
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                var entryName = ResolveCollision(info.Name, entryNames);
                entryNames.Add(entryName);
                files.Add((path, entryName, info.Length));
            }
            else if (Directory.Exists(path))
            {
                var dirInfo = new DirectoryInfo(path);
                var basePath = dirInfo.Parent?.FullName ?? dirInfo.FullName;
                EnumerateDirectory(dirInfo, basePath, files, entryNames);
            }
            else
            {
                throw new FileNotFoundException($"La ruta de entrada no existe: {path}", path);
            }
        }

        return files;
    }

    private static void EnumerateDirectory(
        DirectoryInfo dirInfo,
        string basePath,
        List<(string FilePath, string EntryName, long Length)> files,
        HashSet<string> entryNames)
    {
        try
        {
            foreach (var file in dirInfo.GetFiles())
            {
                var relativePath = Path.GetRelativePath(basePath, file.FullName).Replace('\\', '/');
                if (relativePath.StartsWith("../", StringComparison.Ordinal) || relativePath.Contains("/../", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Ruta insegura detectada: {relativePath}");
                }

                relativePath = ResolveCollision(relativePath, entryNames);
                entryNames.Add(relativePath);
                files.Add((file.FullName, relativePath, file.Length));
            }

            foreach (var subDir in dirInfo.GetDirectories())
            {
                EnumerateDirectory(subDir, basePath, files, entryNames);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Ignorar sin permisos para no abortar todo
        }
    }

    private static string ResolveCollision(string entryName, HashSet<string> existingNames)
    {
        if (!existingNames.Contains(entryName))
        {
            return entryName;
        }

        var ext = Path.GetExtension(entryName);
        var nameWithoutExt = entryName[..^ext.Length];
        var counter = 1;
        string candidate;
        do
        {
            candidate = $"{nameWithoutExt}_{counter}{ext}";
            counter++;
        }
        while (existingNames.Contains(candidate));

        return candidate;
    }

    private static async Task WriteZstdTarAsync(
        List<(string FilePath, string EntryName, long Length)> files,
        Stream payload,
        int quality,
        CancellationToken cancellationToken,
        IProgress<CompressionProgress>? progress,
        long totalBytes,
        int totalFiles)
    {
        var level = MapQualityToZstdLevel(quality);
        await using var zstd = new CompressionStream(payload, level, leaveOpen: true);
        await using var tar = new TarWriter(zstd, leaveOpen: true);

        long bytesProcessed = 0;
        int processedCount = 0;

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var fileStream = new FileStream(file.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            var entry = new PaxTarEntry(TarEntryType.RegularFile, file.EntryName)
            {
                DataStream = fileStream
            };
            await tar.WriteEntryAsync(entry, cancellationToken).ConfigureAwait(false);

            bytesProcessed += file.Length;
            processedCount++;
            var overall = totalBytes > 0 ? 0.05 + (0.80 * bytesProcessed / totalBytes) : 0.85;
            progress?.Report(new CompressionProgress(file.EntryName, 1.0, overall, processedCount, totalFiles));
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static async Task<long> CopyBoundedAsync(
        Stream source,
        Stream destination,
        long archiveLength,
        long extractedBytes,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long written = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return written;
            }

            long projected;
            try
            {
                projected = checked(extractedBytes + written + read);
            }
            catch (OverflowException)
            {
                throw new InvalidDataException("El tamaño declarado del contenedor IBK desborda el presupuesto de extracción.");
            }

            EnsureWithinBudget(projected, archiveLength);
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            try
            {
                written = checked(written + read);
            }
            catch (OverflowException)
            {
                throw new InvalidDataException("El tamaño declarado del contenedor IBK desborda el presupuesto de extracción.");
            }
        }
    }

    private static void EnsureDeclaredFits(long already, long declared, long archiveLength)
    {
        if (declared < 0)
        {
            throw new InvalidDataException("Tamaño de entrada IBK inválido.");
        }

        long projected;
        try
        {
            projected = checked(already + declared);
        }
        catch (OverflowException)
        {
            throw new InvalidDataException("El tamaño declarado del contenedor IBK desborda el presupuesto de extracción.");
        }

        EnsureWithinBudget(projected, archiveLength);
    }

    private static void EnsureWithinBudget(long projectedBytes, long archiveLength)
    {
        if (projectedBytes > IbkExtractionLimits.MaxExtractedBytes)
        {
            throw new InvalidDataException(
                $"El contenedor supera el máximo de {IbkExtractionLimits.MaxExtractedBytes} bytes extraídos.");
        }

        if (archiveLength <= 0)
        {
            return;
        }

        long maxByRatio;
        try
        {
            maxByRatio = checked(archiveLength * IbkExtractionLimits.MaxExpansionRatio);
        }
        catch (OverflowException)
        {
            maxByRatio = long.MaxValue;
        }

        if (projectedBytes > maxByRatio)
        {
            throw new InvalidDataException(
                $"El contenedor expande más de {IbkExtractionLimits.MaxExpansionRatio} veces su tamaño. Extracción cancelada.");
        }
    }

    private static void EnsureFreeDiskSpace(string directory, long bytesRequired)
    {
        if (bytesRequired < 0)
        {
            throw new InvalidDataException("Tamaño de entrada IBK inválido.");
        }

        if (!TryGetFreeSpace(directory, out var freeBytes))
        {
            return;
        }

        if (freeBytes < bytesRequired)
        {
            throw new IOException(
                $"Espacio en disco insuficiente para extraer el contenedor IBK: se necesitan {bytesRequired} bytes y hay {freeBytes} libres.");
        }
    }

    private static bool TryGetFreeSpace(string directory, out long freeBytes)
    {
        freeBytes = 0;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return false;
            }

            freeBytes = drive.AvailableFreeSpace;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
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
