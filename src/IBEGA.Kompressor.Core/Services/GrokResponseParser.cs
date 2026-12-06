using System.Text;
using System.Text.Json;
using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Interpreta el JSON que pedimos a Grok. Cualquier otra forma se rechaza.
/// </summary>
public static class GrokResponseParser
{
    public static bool TryParseProfile(string? content, out CompressionPower power, out string reason)
    {
        power = CompressionPower.Balanced;
        reason = string.Empty;
        if (!TryReadObject(content, out var root))
        {
            return false;
        }

        using (root)
        {
            var element = root!.RootElement;
            if (!element.TryGetProperty("power", out var powerElement)
                || powerElement.ValueKind != JsonValueKind.String
                || !TryParsePower(powerElement.GetString(), out power))
            {
                return false;
            }

            reason = element.TryGetProperty("reason", out var reasonElement)
                && reasonElement.ValueKind == JsonValueKind.String
                    ? CleanSentence(reasonElement.GetString())
                    : string.Empty;
            if (reason.Length == 0)
            {
                reason = "Perfil sugerido para este lote.";
            }

            return true;
        }
    }

    public static bool TryParseSummary(string? content, out string summary)
    {
        summary = string.Empty;
        if (!TryReadObject(content, out var root))
        {
            return false;
        }

        using (root)
        {
            var element = root!.RootElement;
            if (!element.TryGetProperty("summary", out var summaryElement)
                || summaryElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            summary = CleanSentence(summaryElement.GetString());
            return summary.Length > 0;
        }
    }

    private static bool TryReadObject(string? content, out JsonDocument? document)
    {
        document = null;
        var json = ExtractJsonObject(content);
        if (json is null)
        {
            return false;
        }

        try
        {
            var parsed = JsonDocument.Parse(json);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                parsed.Dispose();
                return false;
            }

            document = parsed;
            return true;
        }
        catch (JsonException)
        {
            document = null;
            return false;
        }
    }

    private static string? ExtractJsonObject(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var text = content.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = text.IndexOf('\n');
            if (firstNewline >= 0)
            {
                text = text[(firstNewline + 1)..];
            }

            var fence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0)
            {
                text = text[..fence];
            }

            text = text.Trim();
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        return text[start..(end + 1)];
    }

    private static bool TryParsePower(string? value, out CompressionPower power)
    {
        power = CompressionPower.Balanced;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        if (text.Equals("Fast", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Rapida", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Rápida", StringComparison.OrdinalIgnoreCase))
        {
            power = CompressionPower.Fast;
            return true;
        }

        if (text.Equals("Maximum", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Maxima", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Máxima", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Max", StringComparison.OrdinalIgnoreCase))
        {
            power = CompressionPower.Maximum;
            return true;
        }

        if (text.Equals("Balanced", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Equilibrada", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Balance", StringComparison.OrdinalIgnoreCase))
        {
            power = CompressionPower.Balanced;
            return true;
        }

        return false;
    }

    private static string CleanSentence(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character is '\r' or '\n' or '\t')
            {
                builder.Append(' ');
                continue;
            }

            if (char.IsControl(character))
            {
                continue;
            }

            builder.Append(character);
        }

        var cleaned = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length > 180)
        {
            cleaned = cleaned[..180].TrimEnd();
        }

        return cleaned;
    }
}
