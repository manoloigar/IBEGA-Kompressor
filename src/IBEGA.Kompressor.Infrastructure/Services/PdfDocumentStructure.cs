using System.Globalization;
using System.Text;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Lee el trailer activo de un PDF y comprueba que la tabla de objetos,
/// el xref y el trailer coinciden. No descifra ni infla el documento.
/// </summary>
internal static class PdfDocumentStructure
{
    private static readonly Encoding Latin1 = Encoding.Latin1;

    private static readonly HashSet<string> DroppedTrailerKeys = new(StringComparer.Ordinal)
    {
        "/Size",
        "/Prev",
        "/Root",
        "/XRefStm",
        "/Type",
        "/Index",
        "/W",
        "/Length",
        "/Filter",
        "/DecodeParms",
        "/DL",
        "/Columns",
        "/Predictor"
    };

    internal readonly record struct Entry(string Key, string Value);

    internal readonly record struct ObjectLocation(long Offset, int Generation, bool InUse);

    internal sealed class Trailer
    {
        public required string Version { get; init; }

        public required List<Entry> Entries { get; init; }

        public bool HasEncrypt => Entries.Exists(static entry => entry.Key == "/Encrypt");

        public bool TryGetReference(string key, out int number, out int generation)
            => PdfDocumentStructure.TryGetReference(Entries, key, out number, out generation);

        /// <summary>
        /// Trailer de un PDF reescrito: /Size y /Root nuevos, y el resto de
        /// entradas que siguen siendo válidas (Info, ID, Encrypt, …).
        /// /Prev y las claves de un xref stream apuntan a offsets viejos.
        /// </summary>
        public string ToRewrittenDictionary(int size, int rootNumber, int rootGeneration)
        {
            var builder = new StringBuilder();
            builder.Append(CultureInfo.InvariantCulture, $"<< /Size {size} /Root {rootNumber} {rootGeneration} R");
            foreach (var entry in Entries)
            {
                if (DroppedTrailerKeys.Contains(entry.Key))
                {
                    continue;
                }

                builder.Append(' ').Append(entry.Key).Append(' ').Append(entry.Value);
            }

            builder.Append(" >>");
            return builder.ToString();
        }
    }

    internal static bool TryRead(ReadOnlySpan<byte> pdf, out Trailer trailer)
    {
        trailer = null!;
        if (!TryFindStartXref(pdf, out var xrefPos))
        {
            return false;
        }

        var reader = new Reader(pdf, xrefPos);
        List<Entry> entries;
        if (reader.IsKeyword("xref"u8))
        {
            if (!reader.TryParseClassicXref(out _, out entries))
            {
                return false;
            }
        }
        else if (!reader.TryReadXRefStreamDictionary(out entries, out _, out _))
        {
            return false;
        }

        trailer = new Trailer
        {
            Version = ReadVersion(pdf),
            Entries = entries
        };
        return true;
    }

    /// <summary>
    /// El catálogo tiene piezas que un import página por página no copia:
    /// marcadores, formulario, adjuntos, estructura lógica o rótulos de página.
    /// </summary>
    internal static bool CatalogKeepsDocumentStructure(ReadOnlySpan<byte> pdf)
    {
        if (!TryRead(pdf, out var trailer)
            || !trailer.TryGetReference("/Root", out var number, out var generation)
            || !TryExtractObjectText(pdf, number, generation, out var catalog))
        {
            return false;
        }

        if (PdfSyntax.ContainsName(catalog, "/Outlines")
            || PdfSyntax.ContainsName(catalog, "/AcroForm")
            || PdfSyntax.ContainsName(catalog, "/StructTreeRoot")
            || PdfSyntax.ContainsName(catalog, "/MarkInfo")
            || PdfSyntax.ContainsName(catalog, "/PageLabels"))
        {
            return true;
        }

        if (!PdfSyntax.ContainsName(catalog, "/Names"))
        {
            return false;
        }

        if (PdfSyntax.ContainsName(catalog, "/EmbeddedFiles"))
        {
            return true;
        }

        return PdfSyntax.TryGetReference(catalog, "/Names", out var namesNumber, out var namesGeneration)
            && TryExtractObjectText(pdf, namesNumber, namesGeneration, out var names)
            && PdfSyntax.ContainsName(names, "/EmbeddedFiles");
    }

    private static bool TryExtractObjectText(ReadOnlySpan<byte> pdf, int number, int generation, out string text)
    {
        text = string.Empty;
        var needle = Encoding.ASCII.GetBytes($"{number.ToString(CultureInfo.InvariantCulture)} {generation.ToString(CultureInfo.InvariantCulture)} obj");
        var at = 0;
        while (at < pdf.Length)
        {
            var index = IndexOfBytes(pdf, needle, at);
            if (index < 0)
            {
                return false;
            }

            if (index == 0 || !IsRegular(pdf[index - 1]))
            {
                var end = IndexOfBytes(pdf, "endobj"u8, index + needle.Length);
                if (end > index && end - index <= 200_000)
                {
                    text = Latin1.GetString(pdf[index..end]);
                    return true;
                }
            }

            at = index + 1;
        }

        return false;
    }

    private static int IndexOfBytes(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle, int start)
    {
        for (var index = start; index <= haystack.Length - needle.Length; index++)
        {
            if (haystack.Slice(index, needle.Length).SequenceEqual(needle))
            {
                return index;
            }
        }

        return -1;
    }

    internal static bool TryValidate(ReadOnlySpan<byte> pdf, out string error)
    {
        error = string.Empty;
        if (pdf.Length < 8 || !pdf.StartsWith("%PDF-"u8))
        {
            error = "El PDF no empieza por %PDF.";
            return false;
        }

        if (!TryFindStartXref(pdf, out var xrefPos))
        {
            error = "El PDF no tiene startxref.";
            return false;
        }

        if (pdf.IndexOf("%%EOF"u8) < 0)
        {
            error = "El PDF no tiene la marca %%EOF.";
            return false;
        }

        if (IsKeyword(pdf, xrefPos, "xref"u8))
        {
            return TryValidateClassic(pdf, xrefPos, out error);
        }

        return TryValidateXRefStream(pdf, xrefPos, out error);
    }

    private static bool TryValidateClassic(ReadOnlySpan<byte> pdf, int xrefPos, out string error)
    {
        var merged = new Dictionary<int, ObjectLocation>();
        List<Entry>? latest = null;
        var position = xrefPos;
        var seen = new HashSet<int>();
        for (var hop = 0; hop < 16; hop++)
        {
            if (!seen.Add(position) || !IsKeyword(pdf, position, "xref"u8))
            {
                break;
            }

            var reader = new Reader(pdf, position);
            if (!reader.TryParseClassicXref(out var section, out var entries))
            {
                error = "La tabla xref del PDF está incompleta o dañada.";
                return false;
            }

            latest ??= entries;
            foreach (var (number, location) in section)
            {
                merged.TryAdd(number, location);
            }

            if (!TryGetInt(entries, "/Prev", out var previous)
                || previous < 0
                || previous >= pdf.Length)
            {
                break;
            }

            position = previous;
        }

        if (latest == null)
        {
            error = "La tabla xref del PDF está incompleta o dañada.";
            return false;
        }

        if (!TryGetInt(latest, "/Size", out var size) || size <= 0)
        {
            error = "El trailer del PDF no declara /Size.";
            return false;
        }

        if (!TryGetReference(latest, "/Root", out var rootNumber, out var rootGeneration))
        {
            error = "El trailer del PDF no declara /Root.";
            return false;
        }

        if (merged.Count > 0 && size <= merged.Keys.Max())
        {
            error = "El /Size del trailer no cubre la tabla de objetos.";
            return false;
        }

        if (!ReferencesInUseObject(merged, rootNumber, rootGeneration))
        {
            error = "El /Root del trailer no está en la tabla xref.";
            return false;
        }

        if (TryGetReference(latest, "/Info", out var infoNumber, out var infoGeneration)
            && !ReferencesInUseObject(merged, infoNumber, infoGeneration))
        {
            error = "El /Info del trailer no está en la tabla xref.";
            return false;
        }

        if (TryGetReference(latest, "/Encrypt", out var encryptNumber, out var encryptGeneration)
            && !ReferencesInUseObject(merged, encryptNumber, encryptGeneration))
        {
            error = "El /Encrypt del trailer no está en la tabla xref.";
            return false;
        }

        foreach (var (number, location) in merged)
        {
            if (!location.InUse)
            {
                continue;
            }

            if (location.Offset < 0 || location.Offset >= pdf.Length)
            {
                error = $"La entrada xref del objeto {number.ToString(CultureInfo.InvariantCulture)} queda fuera del archivo.";
                return false;
            }

            var obj = new Reader(pdf, (int)location.Offset);
            if (!obj.TryReadHeader(out var headerNumber, out var headerGeneration)
                || headerNumber != number
                || headerGeneration != location.Generation)
            {
                error = $"La entrada xref del objeto {number.ToString(CultureInfo.InvariantCulture)} no coincide con su cabecera.";
                return false;
            }

            var duplicate = new Reader(pdf, obj.Index);
            duplicate.SkipWhitespaceAndComments();
            if (duplicate.TryReadHeader(out _, out _))
            {
                error = $"El objeto {number.ToString(CultureInfo.InvariantCulture)} tiene la cabecera duplicada.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryValidateXRefStream(ReadOnlySpan<byte> pdf, int xrefPos, out string error)
    {
        var reader = new Reader(pdf, xrefPos);
        if (!reader.TryReadXRefStreamDictionary(out var entries, out var length, out var streamStart))
        {
            error = "startxref no apunta a una tabla xref ni a un flujo de referencias válido.";
            return false;
        }

        if (!entries.Exists(static entry => entry.Key == "/Type" && entry.Value.Contains("/XRef", StringComparison.Ordinal)))
        {
            error = "El objeto señalado por startxref no es un flujo xref.";
            return false;
        }

        if (!TryGetInt(entries, "/Size", out var size) || size <= 0
            || !TryGetReference(entries, "/Root", out _, out _))
        {
            error = "El trailer del PDF no contiene /Size y /Root.";
            return false;
        }

        if (streamStart < 0)
        {
            error = "El flujo xref no contiene la palabra stream.";
            return false;
        }

        if (length >= 0 && (streamStart > pdf.Length || length > pdf.Length - streamStart))
        {
            error = "El flujo xref declara una longitud que no cabe en el archivo.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool ReferencesInUseObject(
        Dictionary<int, ObjectLocation> xref,
        int number,
        int generation)
        => xref.TryGetValue(number, out var location)
            && location.InUse
            && location.Generation == generation;

    private static bool TryGetReference(List<Entry> entries, string key, out int number, out int generation)
    {
        number = 0;
        generation = 0;
        var raw = entries.FirstOrDefault(entry => entry.Key == key).Value;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var parts = raw.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || parts[2].Length == 0 || parts[2][0] != 'R')
        {
            return false;
        }

        return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out number)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out generation);
    }

    private static bool TryGetInt(List<Entry> entries, string key, out int value)
    {
        value = 0;
        var raw = entries.FirstOrDefault(entry => entry.Key == key).Value;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var token = raw.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token != null
            && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static string ReadVersion(ReadOnlySpan<byte> pdf)
    {
        if (!pdf.StartsWith("%PDF-"u8))
        {
            return "1.4";
        }

        var index = 5;
        var start = index;
        while (index < pdf.Length && pdf[index] is >= (byte)'0' and <= (byte)'9' or (byte)'.')
        {
            index++;
        }

        if (index == start || index - start > 8)
        {
            return "1.4";
        }

        return Latin1.GetString(pdf[start..index]);
    }

    private static bool TryFindStartXref(ReadOnlySpan<byte> pdf, out int xrefPosition)
    {
        xrefPosition = -1;
        var keyword = FindLastKeyword(pdf, "startxref"u8);
        if (keyword < 0)
        {
            return false;
        }

        var reader = new Reader(pdf, keyword + "startxref".Length);
        if (!reader.TryReadInt64(out var offset) || offset < 0 || offset >= pdf.Length)
        {
            return false;
        }

        xrefPosition = (int)offset;
        return true;
    }

    private static int FindLastKeyword(ReadOnlySpan<byte> data, ReadOnlySpan<byte> keyword)
    {
        var last = -1;
        var index = 0;
        while (index <= data.Length - keyword.Length)
        {
            var found = FindKeyword(data, keyword, index);
            if (found < 0)
            {
                break;
            }

            last = found;
            index = found + keyword.Length;
        }

        return last;
    }

    private static int FindKeyword(ReadOnlySpan<byte> data, ReadOnlySpan<byte> keyword, int start)
    {
        for (var index = start; index <= data.Length - keyword.Length; index++)
        {
            if (IsKeyword(data, index, keyword))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool IsKeyword(ReadOnlySpan<byte> data, int index, ReadOnlySpan<byte> keyword)
    {
        if (index < 0 || index + keyword.Length > data.Length)
        {
            return false;
        }

        if (!data.Slice(index, keyword.Length).SequenceEqual(keyword))
        {
            return false;
        }

        if (index > 0 && IsRegular(data[index - 1]))
        {
            return false;
        }

        var after = index + keyword.Length;
        return after >= data.Length || !IsRegular(data[after]);
    }

    private static bool IsRegular(byte value)
        => value is (>= (byte)'0' and <= (byte)'9')
            or (>= (byte)'A' and <= (byte)'Z')
            or (>= (byte)'a' and <= (byte)'z');

    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _index;

        public Reader(ReadOnlySpan<byte> data, int index)
        {
            _data = data;
            _index = index;
        }

        public int Index => _index;

        public bool IsKeyword(ReadOnlySpan<byte> keyword) => PdfDocumentStructure.IsKeyword(_data, _index, keyword);

        public void SkipWhitespaceAndComments()
        {
            while (_index < _data.Length)
            {
                if (IsWhitespace(_data[_index]))
                {
                    _index++;
                    continue;
                }

                if (_data[_index] != (byte)'%')
                {
                    break;
                }

                while (_index < _data.Length && _data[_index] is not ((byte)'\n' or (byte)'\r'))
                {
                    _index++;
                }
            }
        }

        public bool TryParseClassicXref(
            out Dictionary<int, ObjectLocation> entries,
            out List<Entry> trailer)
        {
            entries = [];
            trailer = [];
            if (!IsKeyword("xref"u8))
            {
                return false;
            }

            _index += 4;
            while (true)
            {
                SkipWhitespaceAndComments();
                if (IsKeyword("trailer"u8))
                {
                    _index += "trailer".Length;
                    return TryParseDictionary(out trailer);
                }

                if (!TryReadInt64(out var start) || !TryReadInt64(out var count))
                {
                    return false;
                }

                if (start < 0 || count < 0 || start > int.MaxValue || count > 10_000_000 || start + count > int.MaxValue)
                {
                    return false;
                }

                for (var offset = 0; offset < count; offset++)
                {
                    if (!TryReadInt64(out var byteOffset) || !TryReadInt64(out var generation))
                    {
                        return false;
                    }

                    SkipWhitespaceAndComments();
                    if (_index >= _data.Length || _data[_index] is not ((byte)'n' or (byte)'f'))
                    {
                        return false;
                    }

                    var inUse = _data[_index] == (byte)'n';
                    _index++;
                    if (generation is < 0 or > 65535)
                    {
                        return false;
                    }

                    entries[(int)start + offset] = new ObjectLocation(byteOffset, (int)generation, inUse);
                }
            }
        }

        public bool TryReadXRefStreamDictionary(out List<Entry> entries, out int length, out int streamStart)
        {
            entries = [];
            length = -1;
            streamStart = -1;
            SkipWhitespaceAndComments();
            if (_index < _data.Length && _data[_index] is >= (byte)'0' and <= (byte)'9')
            {
                if (!TryReadHeader(out _, out _))
                {
                    return false;
                }
            }

            if (!TryParseDictionary(out entries))
            {
                return false;
            }

            SkipWhitespaceAndComments();
            if (!IsKeyword("stream"u8))
            {
                return true;
            }

            _index += "stream".Length;
            if (_index < _data.Length && _data[_index] == (byte)'\r')
            {
                _index++;
            }

            if (_index < _data.Length && _data[_index] == (byte)'\n')
            {
                _index++;
            }

            streamStart = _index;
            if (TryGetInt(entries, "/Length", out var declared) && !LooksLikeReference(entries, "/Length"))
            {
                length = declared;
            }

            return true;
        }

        public bool TryReadHeader(out long number, out long generation)
        {
            number = 0;
            generation = 0;
            var start = _index;
            if (!TryReadInt64Exact(out number)
                || !SkipRequiredWhitespace()
                || !TryReadInt64Exact(out generation)
                || !SkipRequiredWhitespace()
                || !IsKeyword("obj"u8))
            {
                _index = start;
                number = 0;
                generation = 0;
                return false;
            }

            _index += 3;
            return true;
        }

        private bool TryParseDictionary(out List<Entry> entries)
        {
            entries = [];
            SkipWhitespaceAndComments();
            if (!Consume("<<"u8))
            {
                return false;
            }

            while (true)
            {
                SkipWhitespaceAndComments();
                if (Consume(">>"u8))
                {
                    return true;
                }

                if (!TryReadName(out var key) || !TryReadRawValue(out var value))
                {
                    return false;
                }

                entries.Add(new Entry(key, value));
            }
        }

        private bool TryReadName(out string name)
        {
            name = string.Empty;
            if (_index >= _data.Length || _data[_index] != (byte)'/')
            {
                return false;
            }

            var start = _index;
            SkipName();
            if (_index <= start + 1)
            {
                return false;
            }

            name = Latin1.GetString(_data[start.._index]);
            return true;
        }

        private bool TryReadRawValue(out string raw)
        {
            raw = string.Empty;
            SkipWhitespaceAndComments();
            var start = _index;
            if (!TrySkipValue())
            {
                return false;
            }

            raw = Latin1.GetString(_data[start.._index]).Trim();
            return raw.Length > 0;
        }

        private bool TrySkipValue()
        {
            SkipWhitespaceAndComments();
            if (_index >= _data.Length)
            {
                return false;
            }

            if (Peek("<<"u8))
            {
                return TryParseDictionary(out _);
            }

            if (_data[_index] == (byte)'[')
            {
                return TrySkipArray();
            }

            if (_data[_index] == (byte)'(')
            {
                return TrySkipLiteral();
            }

            if (_data[_index] == (byte)'<')
            {
                return TrySkipHex();
            }

            if (_data[_index] == (byte)'/')
            {
                SkipName();
                return true;
            }

            if (!TryReadToken(out var token))
            {
                return false;
            }

            if (!IsUnsignedInteger(token) || !LooksLikeIndirectReference())
            {
                return true;
            }

            SkipWhitespaceAndComments();
            if (!TryReadToken(out _) || !SkipRequiredWhitespace() || !IsKeyword("R"u8))
            {
                return false;
            }

            _index += 1;
            return true;
        }

        private bool TrySkipArray()
        {
            _index++;
            while (true)
            {
                SkipWhitespaceAndComments();
                if (_index < _data.Length && _data[_index] == (byte)']')
                {
                    _index++;
                    return true;
                }

                if (!TrySkipValue())
                {
                    return false;
                }
            }
        }

        private bool TrySkipLiteral()
        {
            _index++;
            var depth = 1;
            while (_index < _data.Length && depth > 0)
            {
                var value = _data[_index++];
                if (value == (byte)'\\')
                {
                    if (_index < _data.Length)
                    {
                        _index++;
                    }

                    continue;
                }

                if (value == (byte)'(')
                {
                    depth++;
                }
                else if (value == (byte)')')
                {
                    depth--;
                }
            }

            return depth == 0;
        }

        private bool TrySkipHex()
        {
            _index++;
            while (_index < _data.Length)
            {
                if (_data[_index++] == (byte)'>')
                {
                    return true;
                }
            }

            return false;
        }

        private void SkipName()
        {
            if (_index < _data.Length && _data[_index] == (byte)'/')
            {
                _index++;
            }

            while (_index < _data.Length && !IsDelimiterOrWhitespace(_data[_index]))
            {
                _index++;
            }
        }

        private bool TryReadToken(out string token)
        {
            token = string.Empty;
            SkipWhitespaceAndComments();
            if (_index >= _data.Length || IsDelimiter(_data[_index]))
            {
                return false;
            }

            var start = _index;
            while (_index < _data.Length && !IsDelimiterOrWhitespace(_data[_index]))
            {
                _index++;
            }

            token = Latin1.GetString(_data[start.._index]);
            return token.Length > 0;
        }

        private bool LooksLikeIndirectReference()
        {
            var saved = _index;
            SkipWhitespaceAndComments();
            var matched = TryReadToken(out var generation)
                && IsUnsignedInteger(generation)
                && SkipRequiredWhitespace()
                && IsKeyword("R"u8);
            _index = saved;
            return matched;
        }

        public bool TryReadInt64(out long value)
        {
            SkipWhitespaceAndComments();
            return TryReadInt64Exact(out value);
        }

        private bool TryReadInt64Exact(out long value)
        {
            value = 0;
            var start = _index;
            while (_index < _data.Length && _data[_index] is >= (byte)'0' and <= (byte)'9')
            {
                _index++;
            }

            if (_index == start)
            {
                return false;
            }

            return long.TryParse(
                Latin1.GetString(_data[start.._index]),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value);
        }

        private bool SkipRequiredWhitespace()
        {
            var start = _index;
            SkipWhitespaceAndComments();
            return _index > start;
        }

        private bool Consume(ReadOnlySpan<byte> token)
        {
            if (!Peek(token))
            {
                return false;
            }

            _index += token.Length;
            return true;
        }

        private bool Peek(ReadOnlySpan<byte> token)
            => _index + token.Length <= _data.Length
                && _data.Slice(_index, token.Length).SequenceEqual(token);

        private static bool IsUnsignedInteger(string token)
            => token.Length > 0 && token.All(static character => character is >= '0' and <= '9');

        private static bool LooksLikeReference(List<Entry> entries, string key)
        {
            var raw = entries.FirstOrDefault(entry => entry.Key == key).Value;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            var parts = raw.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 3
                && IsUnsignedInteger(parts[1])
                && parts[2].Length > 0
                && parts[2][0] == 'R';
        }

        private static bool IsWhitespace(byte value)
            => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0;

        private static bool IsDelimiter(byte value)
            => value is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']'
                or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

        private static bool IsDelimiterOrWhitespace(byte value) => IsWhitespace(value) || IsDelimiter(value);
    }
}
