namespace IBEGA.Kompressor.Core.Exceptions;

/// <summary>
/// Excepción lanzada cuando la validación de un archivo comprimido falla.
/// </summary>
public class ValidationException : Exception
{
    public string? FilePath { get; }
    public IReadOnlyList<string> Issues { get; }

    public ValidationException(string message, string filePath, IEnumerable<string>? issues = null)
        : base(message)
    {
        FilePath = filePath;
        Issues = issues?.ToList().AsReadOnly() ?? new List<string>().AsReadOnly();
    }

    public ValidationException(string message, string filePath, Exception innerException)
        : base(message, innerException)
    {
        FilePath = filePath;
        Issues = new List<string>().AsReadOnly();
    }
}
