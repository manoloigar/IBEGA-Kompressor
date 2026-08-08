namespace IBEGA.Kompressor.Core.Exceptions;

/// <summary>
/// Excepción lanzada cuando una operación de compresión falla.
/// </summary>
public class CompressionException : Exception
{
    public string? FilePath { get; }

    public CompressionException(string message) : base(message) { }

    public CompressionException(string message, string filePath)
        : base(message)
    {
        FilePath = filePath;
    }

    public CompressionException(string message, Exception innerException)
        : base(message, innerException) { }

    public CompressionException(string message, string filePath, Exception innerException)
        : base(message, innerException)
    {
        FilePath = filePath;
    }
}
