using System.Diagnostics;
using System.Formats.Tar;
using System.Security.Cryptography;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;
using ZstdSharp;

namespace IBEGA.Kompressor.Infrastructure.Services;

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
        string? payloadPath = null;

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

            payloadPath = outputPath + ".zstpayload";
            await WriteZstdTarAsync(files, payloadPath, options.Quality, cancellationToken, progress, totalBytes, totalFiles)
                .ConfigureAwait(false);

            await using (var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                if (options.Encrypt)
                {
                    var salt = RandomNumberGenerator.GetBytes(IbkContainerFormat.SaltSize);
                    var key = IbkContainerFormat.DeriveKey(
                        options.Password!,
                        salt,
                        IbkContainerFormat.DefaultPbkdf2Iterations);
                    IbkContainerFormat.WriteHeader(output, encrypted: true, IbkContainerFormat.DefaultPbkdf2Iterations, salt);
                    await using var payload = new FileStream(payloadPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                    await IbkContainerFormat.CopyEncryptedAsync(payload, output, key, cancellationToken).ConfigureAwait(false);
                    CryptographicOperations.ZeroMemory(key);
                }
                else
                {
                    IbkContainerFormat.WriteHeader(output, encrypted: false, 0, ReadOnlySpan<byte>.Empty);
                    await using var payload = new FileStream(payloadPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                    await payload.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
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
            if (payloadPath != null)
            {
                TryDelete(payloadPath);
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

        using var stream = File.OpenRead(archivePath);
        var header = IbkContainerFormat.ReadHeader(stream);
        return header.Encrypted;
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

        string? payloadPath = null;
        try
        {
            await using var input = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            var header = IbkContainerFormat.ReadHeader(input);

            payloadPath = Path.Combine(Path.GetTempPath(), $"ibk-extract-{Guid.NewGuid():N}.zst");

            if (header.Encrypted)
            {
                if (string.IsNullOrEmpty(options.Password))
                {
                    throw new InvalidDataException("El contenedor está cifrado y se requiere una contraseña.");
                }

                var key = IbkContainerFormat.DeriveKey(options.Password, header.Salt, header.Iterations);
                await using (var payload = new FileStream(payloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    await IbkContainerFormat.CopyDecryptedAsync(input, payload, key, cancellationToken).ConfigureAwait(false);
                }

                CryptographicOperations.ZeroMemory(key);
            }
            else
            {
                await using var payload = new FileStream(payloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                await input.CopyToAsync(payload, cancellationToken).ConfigureAwait(false);
            }

            await using var zstdInput = new FileStream(payloadPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            await using var zstd = new DecompressionStream(zstdInput);
            await using var reader = new TarReader(zstd, leaveOpen: true);

            TarEntry? entry;
            while ((entry = await reader.GetNextEntryAsync(copyData: true, cancellationToken).ConfigureAwait(false)) != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = entry.Name.Replace('\\', '/');
                if (relative.StartsWith("../", StringComparison.Ordinal) || relative.Contains("/../", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Ruta insegura en el contenedor: {relative}");
                }

                var destination = Path.GetFullPath(Path.Combine(destinationDirectory, relative.Replace('/', Path.DirectorySeparatorChar)));
                var destRoot = Path.GetFullPath(destinationDirectory);
                if (!destination.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Ruta insegura en el contenedor: {relative}");
                }

                if (entry.EntryType == TarEntryType.Directory)
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                var dir = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                await using var destStream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                if (entry.DataStream != null)
                {
                    await entry.DataStream.CopyToAsync(destStream, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (payloadPath != null)
            {
                TryDelete(payloadPath);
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
        string payloadPath,
        int quality,
        CancellationToken cancellationToken,
        IProgress<CompressionProgress>? progress,
        long totalBytes,
        int totalFiles)
    {
        var level = MapQualityToZstdLevel(quality);
        await using var payload = new FileStream(payloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        await using var zstd = new CompressionStream(payload, level);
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
