using IBEGA.Kompressor.Core.Models;

namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Pide a Grok un perfil de compresión o un resumen de ahorro.
/// Sin clave, o con la opción apagada, no llama a la red.
/// </summary>
public interface IGrokAdvisor
{
    bool IsConfigured { get; }

    Task<GrokProfileAdvice> RecommendProfileAsync(
        IReadOnlyList<GrokFileTypeStat> fileTypes,
        CompressionPower localDefault,
        string? modelId,
        bool enabled,
        CancellationToken cancellationToken = default);

    Task<GrokSavingsAdvice> SummarizeSavingsAsync(
        GrokSavingsFacts facts,
        string? modelId,
        bool enabled,
        CancellationToken cancellationToken = default);
}
