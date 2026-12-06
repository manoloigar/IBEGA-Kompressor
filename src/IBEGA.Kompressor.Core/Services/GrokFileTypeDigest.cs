using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Agrupa un lote por extensión y bytes. No abre los archivos y no conserva nombres ni rutas.
/// </summary>
public static class GrokFileTypeDigest
{
    public static IReadOnlyList<GrokFileTypeStat> Collect(IEnumerable<string> paths)
    {
        var totals = new Dictionary<string, (int Count, long Bytes)>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            try
            {
                if (Directory.Exists(path))
                {
                    foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    {
                        AddFile(totals, file);
                    }

                    continue;
                }

                if (File.Exists(path))
                {
                    AddFile(totals, path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Una ruta ilegible no aporta tipo ni tamaño. No se envía la ruta.
            }
        }

        return totals
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new GrokFileTypeStat(pair.Key, pair.Value.Count, pair.Value.Bytes))
            .ToArray();
    }

    private static void AddFile(Dictionary<string, (int Count, long Bytes)> totals, string path)
    {
        long length;
        try
        {
            length = new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        var extension = NormalizeExtension(path);
        if (totals.TryGetValue(extension, out var current))
        {
            totals[extension] = (current.Count + 1, current.Bytes + length);
        }
        else
        {
            totals[extension] = (1, length);
        }
    }

    private static string NormalizeExtension(string path)
    {
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
        {
            return "(none)";
        }

        extension = extension.ToLowerInvariant();
        return extension.Length <= 16 ? extension : extension[..16];
    }
}
