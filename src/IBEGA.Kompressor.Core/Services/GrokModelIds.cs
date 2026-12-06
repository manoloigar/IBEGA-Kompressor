namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Id de modelo que se envía en <c>model</c>. El valor por defecto es el Grok actual
/// y se puede cambiar en Ajustes.
/// </summary>
public static class GrokModelIds
{
    public const string Default = "grok-4.7";

    public static string Normalize(string? modelId)
    {
        var trimmed = modelId?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > 64)
        {
            return Default;
        }

        foreach (var character in trimmed)
        {
            var allowed = character is (>= 'A' and <= 'Z')
                or (>= 'a' and <= 'z')
                or (>= '0' and <= '9')
                or '.' or '_' or '-';
            if (!allowed)
            {
                return Default;
            }
        }

        return trimmed;
    }
}
