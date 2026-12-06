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
            if (!options.Encrypt
                && inputPaths.Count == 1
                && File.Exists(inputPaths[0])
                && LooksPrecompressedFile(inputPaths[0]))
            {
                var length = new FileInfo(inputPaths[0]).Length;
                return CompressionResult.Skipped(
                    $"Sin reducción: {FormatBytes(length)} no bajó (ya comprimido). El archivo ya está comprimido; el original no se tocó.",
                    length);
            }

            var files = CollectFiles(inputPaths, options.Quality);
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
                    await WriteZstdTarAsync(files, crypto, cancellationToken, progress, totalBytes, totalFiles)
                        .ConfigureAwait(false);
                }
                else
                {
                    IbkContainerFormat.WriteHeader(output, encrypted: false, 0, ReadOnlySpan<byte>.Empty);
                    await WriteZstdTarAsync(files, output, cancellationToken, progress, totalBytes, totalFiles)
                        .ConfigureAwait(false);
                }
            }

            progress?.Report(new CompressionProgress("Completado", 1.0, 1.0, totalFiles, totalFiles));
            sw.Stop();
            var outputInfo = new FileInfo(outputPath);
            // Una contraseña pide confidencialidad: el contenedor cifrado se conserva
            // aunque el cifrado no reduzca el tamaño. Sin contraseña se sigue descartando.
            var keepsEmptyDirectories = files.Exists(static member => member.IsDirectory);
            if (!options.Encrypt
                && outputInfo.Length >= totalBytes
                && !(totalBytes == 0 && keepsEmptyDirectories))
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

    /// <summary>Tope de <c>ZSTD_c_nbWorkers</c>. Por encima de 8 el coste de memoria no compensa.</summary>
    public const int MaxZstdWorkers = 8;

    /// <summary>Workers de zstd: núcleos de la máquina, como máximo <see cref="MaxZstdWorkers"/>.</summary>
    public static int ZstdWorkerCount => Math.Clamp(Environment.ProcessorCount, 1, MaxZstdWorkers);

    /// <summary>
    /// Rápida (calidad ≥ 80) usa el nivel 3: subir de 6 a 15 solo pasó de 58.6% a 57.9%
    /// y tardó unas cinco veces más. Equilibrada (≥ 50) se queda en 6. Máxima (&lt; 30)
    /// usa 19 en varios hilos: en 88 MiB, el 22 a un hilo hacía 2.5 MiB/s y 55.3%,
    /// y el 19 con 8 hilos hace 10 MiB/s y 55.6%.
    /// </summary>
    public static int MapQualityToZstdLevel(int quality) => quality switch
    {
        >= 80 => 3,
        >= 50 => 6,
        >= 30 => 15,
        _ => 19
    };

    /// <summary>Las entradas ya comprimidas se guardan en nivel 1.</summary>
    public static int SelectEntryZstdLevel(int quality, bool precompressed) =>
        precompressed ? 1 : MapQualityToZstdLevel(quality);

    /// <summary>
    /// Extensión conocida o entropía alta en la muestra. Por debajo de 256 bytes
    /// la entropía no decide: solo la extensión.
    /// </summary>
    public static bool LooksPrecompressed(string path, ReadOnlySpan<byte> sample)
    {
        var extension = Path.GetExtension(path);
        if (!string.IsNullOrEmpty(extension) && PrecompressedExtensions.Contains(extension))
        {
            return true;
        }

        if (sample.Length < MinEntropySample)
        {
            return false;
        }

        return ShannonEntropy(sample) >= HighEntropyBitsPerByte;
    }

    private static async Task ExtractEntriesAsync(
        TarReader reader,
        string destinationDirectory,
        long archiveLength,
        List<string> createdFiles,
        CancellationToken cancellationToken)
    {
        long extractedBytes = 0;
        var entryCount = 0;
        var directoryTimes = new List<(string Path, DateTimeOffset Modified)>();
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
                directoryTimes.Add((destination, entry.ModificationTime));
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
            long written = 0;
            await using (var destStream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                createdFiles.Add(destination);
                if (entry.DataStream != null)
                {
                    written = await CopyBoundedAsync(entry.DataStream, destStream, archiveLength, extractedBytes, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            try
            {
                extractedBytes = checked(extractedBytes + Math.Max(declared, written));
            }
            catch (OverflowException)
            {
                throw new InvalidDataException("El tamaño declarado del contenedor IBK desborda el presupuesto de extracción.");
            }

            RestoreWriteTime(destination, entry.ModificationTime, isDirectory: false);
        }

        // Primero las carpetas más profundas: en Windows, tocar una hija
        // actualiza la fecha de la padre.
        foreach (var directory in directoryTimes.OrderByDescending(item =>
                     item.Path.Count(static character => character is '\\' or '/')))
        {
            RestoreWriteTime(directory.Path, directory.Modified, isDirectory: true);
        }
    }

    private static List<ArchiveMember> CollectFiles(IReadOnlyList<string> inputPaths, int quality)
    {
        var files = new List<ArchiveMember>();
        var entryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var profileLevel = MapQualityToZstdLevel(quality);

        foreach (var path in inputPaths)
        {
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                var entryName = ResolveCollision(info.Name, entryNames);
                entryNames.Add(entryName);
                files.Add(new ArchiveMember(
                    info.FullName,
                    entryName,
                    info.Length,
                    ModifiedUtc(info),
                    IsDirectory: false,
                    ZstdLevel: SelectEntryZstdLevel(quality, LooksPrecompressedFile(info.FullName))));
            }
            else if (Directory.Exists(path))
            {
                var dirInfo = new DirectoryInfo(path);
                var basePath = dirInfo.Parent?.FullName ?? dirInfo.FullName;
                EnumerateDirectory(dirInfo, basePath, files, entryNames, quality, profileLevel);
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
        List<ArchiveMember> files,
        HashSet<string> entryNames,
        int quality,
        int profileLevel)
    {
        try
        {
            var relativeDir = Path.GetRelativePath(basePath, dirInfo.FullName).Replace('\\', '/');
            if (!IsUnsafeRelative(relativeDir))
            {
                if (!relativeDir.EndsWith('/'))
                {
                    relativeDir += "/";
                }

                relativeDir = ResolveCollision(relativeDir, entryNames);
                entryNames.Add(relativeDir);
                files.Add(new ArchiveMember(
                    dirInfo.FullName,
                    relativeDir,
                    Length: 0,
                    ModifiedUtc(dirInfo),
                    IsDirectory: true,
                    ZstdLevel: profileLevel));
            }

            foreach (var file in dirInfo.GetFiles())
            {
                var relativePath = Path.GetRelativePath(basePath, file.FullName).Replace('\\', '/');
                if (IsUnsafeRelative(relativePath))
                {
                    throw new InvalidOperationException($"Ruta insegura detectada: {relativePath}");
                }

                relativePath = ResolveCollision(relativePath, entryNames);
                entryNames.Add(relativePath);
                files.Add(new ArchiveMember(
                    file.FullName,
                    relativePath,
                    file.Length,
                    ModifiedUtc(file),
                    IsDirectory: false,
                    ZstdLevel: SelectEntryZstdLevel(quality, LooksPrecompressedFile(file.FullName))));
            }

            foreach (var subDir in dirInfo.GetDirectories())
            {
                EnumerateDirectory(subDir, basePath, files, entryNames, quality, profileLevel);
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
        List<ArchiveMember> files,
        Stream payload,
        CancellationToken cancellationToken,
        IProgress<CompressionProgress>? progress,
        long totalBytes,
        int totalFiles)
    {
        await using var zstd = new IbkLevelSwitchingZstdStream(payload, ZstdWorkerCount);
        await using var tar = new TarWriter(zstd, leaveOpen: true);

        long bytesProcessed = 0;
        int processedCount = 0;

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            zstd.SetLevel(file.ZstdLevel);
            if (file.IsDirectory)
            {
                var directory = new PaxTarEntry(TarEntryType.Directory, file.EntryName)
                {
                    ModificationTime = file.ModifiedUtc
                };
                await tar.WriteEntryAsync(directory, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var fileStream = new FileStream(file.SourcePath!, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                var entry = new PaxTarEntry(TarEntryType.RegularFile, file.EntryName)
                {
                    DataStream = fileStream,
                    ModificationTime = file.ModifiedUtc
                };
                await tar.WriteEntryAsync(entry, cancellationToken).ConfigureAwait(false);
            }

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

    private const int EntropySampleBytes = 64 * 1024;
    private const int MinEntropySample = 256;
    private const double HighEntropyBitsPerByte = 7.5;

    private static readonly HashSet<string> PrecompressedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".lz4", ".lzma", ".cab",
        ".jar", ".apk", ".nupkg", ".snupkg", ".whl",
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".heic",
        ".mp4", ".m4v", ".mkv", ".webm", ".mov", ".avi",
        ".mp3", ".aac", ".m4a", ".ogg", ".opus", ".flac",
        ".docx", ".xlsx", ".pptx", ".docm", ".xlsm", ".pptm", ".odt", ".ods", ".odp",
        ".ibk"
    };

    private sealed record ArchiveMember(
        string? SourcePath,
        string EntryName,
        long Length,
        DateTimeOffset ModifiedUtc,
        bool IsDirectory,
        int ZstdLevel);

    private static bool LooksPrecompressedFile(string path)
    {
        var length = new FileInfo(path).Length;
        var sampleLength = (int)Math.Min(EntropySampleBytes, length);
        if (sampleLength <= 0)
        {
            return LooksPrecompressed(path, ReadOnlySpan<byte>.Empty);
        }

        var sample = new byte[sampleLength];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var read = stream.Read(sample);
        return LooksPrecompressed(path, sample.AsSpan(0, read));
    }

    private static double ShannonEntropy(ReadOnlySpan<byte> sample)
    {
        Span<int> counts = stackalloc int[256];
        foreach (var value in sample)
        {
            counts[value]++;
        }

        var entropy = 0d;
        var total = (double)sample.Length;
        foreach (var count in counts)
        {
            if (count == 0)
            {
                continue;
            }

            var probability = count / total;
            entropy -= probability * Math.Log2(probability);
        }

        return entropy;
    }

    private static bool IsUnsafeRelative(string relativePath) =>
        relativePath.StartsWith("../", StringComparison.Ordinal)
        || relativePath.Contains("/../", StringComparison.Ordinal)
        || relativePath == "..";

    private static DateTimeOffset ModifiedUtc(FileSystemInfo info)
    {
        var utc = info.LastWriteTimeUtc;
        if (utc.Kind != DateTimeKind.Utc)
        {
            utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        }

        return new DateTimeOffset(utc);
    }

    private static void RestoreWriteTime(string path, DateTimeOffset modified, bool isDirectory)
    {
        if (modified.Year < 1980)
        {
            return;
        }

        try
        {
            if (isDirectory)
            {
                Directory.SetLastWriteTimeUtc(path, modified.UtcDateTime);
            }
            else
            {
                File.SetLastWriteTimeUtc(path, modified.UtcDateTime);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            // La fecha es metadato: extraer el contenido sigue siendo válido.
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
