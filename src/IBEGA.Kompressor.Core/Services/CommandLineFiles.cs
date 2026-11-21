using System.Text;

namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Separa argumentos de línea de comandos respetando comillas.
/// Los modificadores que empiezan por "-" no son rutas.
/// </summary>
public static class CommandLineFiles
{
    public static IReadOnlyList<string> Parse(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return [];
        }

        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        foreach (var ch in arguments)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(ch))
            {
                AddToken(tokens, current);
                continue;
            }

            current.Append(ch);
        }

        AddToken(tokens, current);
        return tokens;
    }

    private static void AddToken(List<string> tokens, StringBuilder current)
    {
        if (current.Length == 0)
        {
            return;
        }

        var token = current.ToString();
        current.Clear();
        if (!token.StartsWith('-'))
        {
            tokens.Add(token);
        }
    }
}
