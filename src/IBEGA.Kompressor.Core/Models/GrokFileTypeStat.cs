namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Agregado que se puede enviar a Grok: tipo, cantidad y bytes.
/// No incluye nombre, ruta ni contenido.
/// </summary>
public sealed record GrokFileTypeStat(string Extension, int Count, long TotalBytes);
