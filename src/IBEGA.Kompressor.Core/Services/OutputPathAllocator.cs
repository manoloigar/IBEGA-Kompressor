namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Elige un nombre de salida libre. La instancia compartida reserva los nombres
/// que todavía no están en disco para que dos trabajos en paralelo no coincidan.
/// </summary>
public sealed class OutputPathAllocator
{
    public static OutputPathAllocator Shared { get; } = new();

    private readonly object _gate = new();
    private readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase);

    public string Reserve(string desiredPath)
    {
        lock (_gate)
        {
            var chosen = NextAvailable(desiredPath, IsTaken);
            _reserved.Add(Normalize(chosen));
            return chosen;
        }
    }

    public void Release(string path)
    {
        lock (_gate)
        {
            _reserved.Remove(Normalize(path));
        }
    }

    public static string NextAvailable(string desiredPath, Func<string, bool> isTaken)
    {
        if (!isTaken(desiredPath))
        {
            return desiredPath;
        }

        var directory = Path.GetDirectoryName(desiredPath) ?? string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(desiredPath);
        var extension = Path.GetExtension(desiredPath);
        var counter = 1;
        string candidate;
        do
        {
            candidate = Path.Combine(directory, $"{fileName}_{counter}{extension}");
            counter++;
        }
        while (isTaken(candidate));

        return candidate;
    }

    private bool IsTaken(string path)
        => _reserved.Contains(Normalize(path)) || File.Exists(path);

    private static string Normalize(string path)
        => Path.GetFullPath(path);
}
