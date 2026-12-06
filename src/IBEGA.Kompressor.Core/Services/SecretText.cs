namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Quita un secreto de un texto antes de mostrarlo o guardarlo en un log.
/// </summary>
public static class SecretText
{
    public static string Redact(string? text, string? secret)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (string.IsNullOrEmpty(secret))
        {
            return text;
        }

        return text.Replace(secret, "[redacted]", StringComparison.Ordinal);
    }
}
