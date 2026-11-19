using System.Formats.Tar;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Impide zip-slip al extraer el tar de un contenedor IBK.
/// Cada entrada se resuelve a una ruta completa y solo se materializa si queda
/// estrictamente dentro del directorio de destino.
/// </summary>
internal static class IbkExtractionGuard
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static string ResolveSafeDestination(string destinationDirectory, TarEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        ArgumentNullException.ThrowIfNull(entry);

        if (IsLinkEntry(entry.EntryType))
        {
            throw new InvalidOperationException(
                $"El contenedor contiene un {DescribeLink(entry.EntryType)} no permitido: {entry.Name}");
        }

        if (!IsExtractableEntry(entry.EntryType))
        {
            throw new InvalidOperationException(
                $"Tipo de entrada no permitido en el contenedor ({entry.EntryType}): {entry.Name}");
        }

        EnsureRelativeEntryName(entry.Name);

        var destinationRoot = Path.GetFullPath(destinationDirectory);
        var platformRelative = ToPlatformSeparators(entry.Name.Replace('\\', '/'));
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(Path.Combine(destinationRoot, platformRelative));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            throw new InvalidOperationException($"Ruta insegura en el contenedor: {entry.Name}", ex);
        }

        if (!IsStrictlyInside(destinationRoot, fullPath))
        {
            throw new InvalidOperationException($"Ruta insegura en el contenedor: {entry.Name}");
        }

        if (fullPath.Equals(destinationRoot, PathComparison) && entry.EntryType != TarEntryType.Directory)
        {
            throw new InvalidOperationException($"Ruta insegura en el contenedor: {entry.Name}");
        }

        return fullPath;
    }

    public static void CreateDirectoryWithin(string destinationDirectory, string directoryPath)
    {
        var destinationRoot = Path.GetFullPath(destinationDirectory);
        var fullPath = Path.GetFullPath(directoryPath);
        if (!IsStrictlyInside(destinationRoot, fullPath))
        {
            throw new InvalidOperationException($"Ruta insegura en el contenedor: {directoryPath}");
        }

        RejectReparsePoint(destinationRoot);
        var relative = Path.GetRelativePath(destinationRoot, fullPath);
        if (relative == ".")
        {
            return;
        }

        var current = destinationRoot;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (part.Length == 0 || part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                throw new InvalidOperationException($"Ruta insegura en el contenedor: {directoryPath}");
            }

            current = Path.Combine(current, part);
            if (Exists(current))
            {
                RejectReparsePoint(current);
                if (!Directory.Exists(current))
                {
                    throw new InvalidOperationException($"Ruta insegura en el contenedor: {directoryPath}");
                }

                continue;
            }

            Directory.CreateDirectory(current);
            RejectReparsePoint(current);
        }
    }

    private static bool Exists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    public static void RejectReparsePoint(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(
                $"Ruta insegura en el contenedor: el destino contiene un enlace ({Path.GetFileName(path)}).");
        }
    }

    private static void EnsureRelativeEntryName(string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName) || entryName.Contains('\0'))
        {
            throw new InvalidOperationException("Ruta insegura en el contenedor: el nombre de la entrada está vacío o es inválido.");
        }

        var normalized = entryName.Replace('\\', '/');
        if (normalized[0] == '/')
        {
            throw new InvalidOperationException($"Ruta insegura en el contenedor: {entryName}");
        }

        // Letra de unidad (C:/, C:relativo), rutas de dispositivo y flujos ADS (nombre:stream).
        if (normalized.Contains(':'))
        {
            throw new InvalidOperationException($"Ruta insegura en el contenedor: {entryName}");
        }

        var segments = normalized.Split('/');
        foreach (var segment in segments)
        {
            if (IsParentSegment(segment))
            {
                throw new InvalidOperationException($"Ruta insegura en el contenedor: {entryName}");
            }
        }

        if (Path.IsPathRooted(ToPlatformSeparators(normalized)))
        {
            throw new InvalidOperationException($"Ruta insegura en el contenedor: {entryName}");
        }
    }

    /// <summary>
    /// <paramref name="candidatePath"/> ya está resuelta con <see cref="Path.GetFullPath"/>.
    /// El separador final evita que <c>dest</c> acepte el hermano <c>dest-evil</c>.
    /// En Windows la comparación no distingue mayúsculas.
    /// </summary>
    private static bool IsStrictlyInside(string destinationRoot, string candidatePath)
    {
        if (candidatePath.Equals(destinationRoot, PathComparison))
        {
            return true;
        }

        var prefix = destinationRoot.EndsWith(Path.DirectorySeparatorChar)
            ? destinationRoot
            : destinationRoot + Path.DirectorySeparatorChar;
        return candidatePath.StartsWith(prefix, PathComparison);
    }

    private static bool IsParentSegment(string segment)
    {
        // Windows elimina espacios y puntos finales, así que ".. ", ".. ." y "..."
        // acaban resolviéndose como "..". No se recortan los dos primeros puntos:
        // si no, ".." desaparecería y el segmento se colaría.
        var end = segment.Length;
        while (end > 2 && segment[end - 1] is ' ' or '.')
        {
            end--;
        }

        return end == 2 && segment[0] == '.' && segment[1] == '.';
    }

    private static string ToPlatformSeparators(string normalizedForwardSlash) =>
        normalizedForwardSlash.Replace('/', Path.DirectorySeparatorChar);

    private static bool IsLinkEntry(TarEntryType entryType) =>
        entryType is TarEntryType.SymbolicLink or TarEntryType.HardLink or TarEntryType.RenamedOrSymlinked;

    private static bool IsExtractableEntry(TarEntryType entryType) =>
        entryType is TarEntryType.RegularFile
            or TarEntryType.V7RegularFile
            or TarEntryType.ContiguousFile
            or TarEntryType.Directory;

    private static string DescribeLink(TarEntryType entryType) => entryType switch
    {
        TarEntryType.HardLink => "enlace duro",
        TarEntryType.SymbolicLink => "enlace simbólico",
        _ => "enlace"
    };
}
