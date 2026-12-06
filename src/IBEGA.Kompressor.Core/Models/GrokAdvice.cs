namespace IBEGA.Kompressor.Core.Models;

public enum GrokAdviceStatus
{
    /// <summary>No hay clave, la opción está apagada o no hay nada que consultar.</summary>
    Unavailable = 0,

    /// <summary>Grok devolvió un perfil o un resumen utilizable.</summary>
    Applied = 1,

    /// <summary>Tiempo agotado, error HTTP o respuesta inservible. Hay que usar el valor local.</summary>
    Fallback = 2
}

/// <summary>Perfil sugerido. Si no se aplica, <see cref="Power"/> es el valor local.</summary>
public sealed class GrokProfileAdvice
{
    public required GrokAdviceStatus Status { get; init; }

    public required CompressionPower Power { get; init; }

    public string? Reason { get; init; }

    public bool Applied => Status == GrokAdviceStatus.Applied;

    public static GrokProfileAdvice Unavailable(CompressionPower local) => new()
    {
        Status = GrokAdviceStatus.Unavailable,
        Power = local
    };

    public static GrokProfileAdvice Fallback(CompressionPower local) => new()
    {
        Status = GrokAdviceStatus.Fallback,
        Power = local
    };

    public static GrokProfileAdvice FromModel(CompressionPower power, string reason) => new()
    {
        Status = GrokAdviceStatus.Applied,
        Power = power,
        Reason = reason
    };
}

/// <summary>Frase de ahorro. Si no se aplica, la UI conserva el resumen numérico local.</summary>
public sealed class GrokSavingsAdvice
{
    public required GrokAdviceStatus Status { get; init; }

    public string? Summary { get; init; }

    public bool Applied => Status == GrokAdviceStatus.Applied && !string.IsNullOrWhiteSpace(Summary);

    public static GrokSavingsAdvice Unavailable() => new() { Status = GrokAdviceStatus.Unavailable };

    public static GrokSavingsAdvice Fallback() => new() { Status = GrokAdviceStatus.Fallback };

    public static GrokSavingsAdvice FromModel(string summary) => new()
    {
        Status = GrokAdviceStatus.Applied,
        Summary = summary
    };
}

/// <summary>Totales ya calculados en local. Sin rutas ni contenidos.</summary>
public sealed class GrokSavingsFacts
{
    public CompressionPower Power { get; init; }

    public long OriginalBytes { get; init; }

    public long CompressedBytes { get; init; }

    public IReadOnlyList<GrokFileTypeStat> FileTypes { get; init; } = [];
}
