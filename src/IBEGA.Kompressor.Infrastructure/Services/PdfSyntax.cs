using System.Globalization;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Parte un fragmento PDF en tokens. Los delimitadores (<c>&lt;&lt;</c>, <c>&gt;&gt;</c>,
/// <c>/</c>, corchetes, paréntesis, <c>&lt;</c>, <c>&gt;</c> y <c>%</c>) cortan el token
/// igual que el espacio: <c>/Length 1188&gt;&gt;</c> y <c>/Length 1188/Filter</c> dejan
/// el número 1188 suelto.
/// </summary>
internal static class PdfSyntax
{
    internal static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var index = 0;
        while (index < text.Length)
        {
            var current = text[index];
            if (IsWhitespace(current))
            {
                index++;
                continue;
            }

            if (current == '%')
            {
                while (index < text.Length && text[index] is not '\n' and not '\r')
                {
                    index++;
                }

                continue;
            }

            if (current == '(')
            {
                tokens.Add(ReadLiteral(text, ref index));
                continue;
            }

            if (current == '<')
            {
                if (index + 1 < text.Length && text[index + 1] == '<')
                {
                    tokens.Add("<<");
                    index += 2;
                    continue;
                }

                tokens.Add(ReadHex(text, ref index));
                continue;
            }

            if (current == '>')
            {
                if (index + 1 < text.Length && text[index + 1] == '>')
                {
                    tokens.Add(">>");
                    index += 2;
                    continue;
                }

                tokens.Add(">");
                index++;
                continue;
            }

            if (current is '[' or ']' or '{' or '}' or ')')
            {
                tokens.Add(current.ToString());
                index++;
                continue;
            }

            if (current == '/')
            {
                var start = index;
                index++;
                while (index < text.Length && !IsWhitespace(text[index]) && !IsDelimiter(text[index]))
                {
                    index++;
                }

                tokens.Add(text[start..index]);
                continue;
            }

            var word = index;
            while (index < text.Length && !IsWhitespace(text[index]) && !IsDelimiter(text[index]))
            {
                index++;
            }

            if (index == word)
            {
                index++;
                continue;
            }

            tokens.Add(text[word..index]);
        }

        return tokens;
    }

    internal static bool ContainsName(string text, string name)
        => Tokenize(text).Contains(name);

    internal static bool TryGetReference(string text, string name, out int number, out int generation)
    {
        number = 0;
        generation = 0;
        var tokens = Tokenize(text);
        for (var index = 0; index < tokens.Count; index++)
        {
            if (tokens[index] != name || index + 3 >= tokens.Count)
            {
                continue;
            }

            if (int.TryParse(tokens[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out number)
                && int.TryParse(tokens[index + 2], NumberStyles.None, CultureInfo.InvariantCulture, out generation)
                && tokens[index + 3] == "R")
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryGetDirectLength(string text, out int length)
    {
        length = 0;
        if (!TryValueTokens(text, "/Length", out var tokens))
        {
            return false;
        }

        if (!int.TryParse(tokens[0], NumberStyles.None, CultureInfo.InvariantCulture, out length))
        {
            return false;
        }

        return !IsIndirectReference(tokens);
    }

    internal static bool TryGetIndirectLength(string text, out int objectNumber)
    {
        objectNumber = 0;
        if (!TryValueTokens(text, "/Length", out var tokens) || !IsIndirectReference(tokens))
        {
            return false;
        }

        return int.TryParse(tokens[0], NumberStyles.None, CultureInfo.InvariantCulture, out objectNumber);
    }

    private static bool TryValueTokens(string text, string name, out List<string> tokens)
    {
        tokens = [];
        var all = Tokenize(text);
        for (var index = 0; index < all.Count; index++)
        {
            if (all[index] != name)
            {
                continue;
            }

            var rest = new List<string>();
            for (var next = index + 1; next < all.Count && rest.Count < 3; next++)
            {
                rest.Add(all[next]);
            }

            if (rest.Count == 0)
            {
                return false;
            }

            tokens = rest;
            return true;
        }

        return false;
    }

    private static bool IsIndirectReference(IReadOnlyList<string> tokens)
        => tokens.Count >= 3
            && int.TryParse(tokens[1], NumberStyles.None, CultureInfo.InvariantCulture, out _)
            && tokens[2] == "R";

    private static string ReadLiteral(string text, ref int index)
    {
        var start = index;
        index++;
        var depth = 1;
        while (index < text.Length && depth > 0)
        {
            var current = text[index++];
            if (current == '\\')
            {
                if (index < text.Length)
                {
                    index++;
                }

                continue;
            }

            if (current == '(')
            {
                depth++;
            }
            else if (current == ')')
            {
                depth--;
            }
        }

        return text[start..index];
    }

    private static string ReadHex(string text, ref int index)
    {
        var start = index;
        index++;
        while (index < text.Length && text[index] != '>')
        {
            index++;
        }

        if (index < text.Length)
        {
            index++;
        }

        return text[start..index];
    }

    private static bool IsWhitespace(char value)
        => value is ' ' or '\t' or '\r' or '\n' or '\f' or '\0';

    private static bool IsDelimiter(char value)
        => value is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';
}
