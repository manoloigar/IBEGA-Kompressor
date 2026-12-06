using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Traduce un lote a un perfil Fast / Balanced / Maximum y, si se pide, resume el ahorro.
/// Cualquier fallo deja el valor local intacto y no registra la clave.
/// </summary>
public sealed class GrokAdvisor : IGrokAdvisor
{
    public const string ChatCompletionsEndpoint = "https://api.x.ai/v1/chat/completions";

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private const string ProfileSystemPrompt =
        "Eres el asesor de IBEGA Kompressor. Elige un perfil de compresión para un lote. "
        + "Solo recibes la extensión, cuántos archivos hay y cuántos bytes suman. "
        + "No pidas nombres, rutas ni contenido: no los tienes. "
        + "Fast reduce poco y es más rápido: úsalo si el lote ya está comprimido (jpeg, webp, zip, ibk, 7z, rar). "
        + "Balanced equilibra tamaño y tiempo: úsalo en mezclas de PDF, Office y fotos. "
        + "Maximum reduce más y tarda más: úsalo si hay BMP, TIFF o PNG grandes. "
        + "Responde solo JSON: {\"power\":\"Fast|Balanced|Maximum\",\"reason\":\"una frase corta en español\"}";

    private const string SummarySystemPrompt =
        "Resume en una frase en español el ahorro de un lote que ya se comprimió en local. "
        + "Solo recibes totales en bytes y tipos de archivo. No inventes nombres de archivos. "
        + "Responde solo JSON: {\"summary\":\"una frase, máximo 180 caracteres\"}";

    private readonly IGrokChatClient _client;
    private readonly IGrokApiKeyStore _keys;

    public GrokAdvisor(IGrokChatClient client, IGrokApiKeyStore keys)
    {
        _client = client;
        _keys = keys;
    }

    public bool IsConfigured
    {
        get
        {
            try
            {
                return !string.IsNullOrWhiteSpace(_keys.GetApiKey());
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public async Task<GrokProfileAdvice> RecommendProfileAsync(
        IReadOnlyList<GrokFileTypeStat> fileTypes,
        CompressionPower localDefault,
        string? modelId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (!enabled || fileTypes.Count == 0 || !TryGetKey(out var key))
        {
            return GrokProfileAdvice.Unavailable(localDefault);
        }

        try
        {
            var content = await _client.CompleteAsync(
                new GrokChatRequest
                {
                    Model = GrokModelIds.Normalize(modelId),
                    ApiKey = key,
                    Timeout = RequestTimeout,
                    Messages =
                    [
                        new GrokChatMessage("system", ProfileSystemPrompt),
                        new GrokChatMessage("user", GrokPayloads.Profile(fileTypes))
                    ]
                },
                cancellationToken).ConfigureAwait(false);

            return GrokResponseParser.TryParseProfile(content, out var power, out var reason)
                ? GrokProfileAdvice.FromModel(power, reason)
                : GrokProfileAdvice.Fallback(localDefault);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return GrokProfileAdvice.Fallback(localDefault);
        }
    }

    public async Task<GrokSavingsAdvice> SummarizeSavingsAsync(
        GrokSavingsFacts facts,
        string? modelId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (!enabled || !TryGetKey(out var key))
        {
            return GrokSavingsAdvice.Unavailable();
        }

        try
        {
            var content = await _client.CompleteAsync(
                new GrokChatRequest
                {
                    Model = GrokModelIds.Normalize(modelId),
                    ApiKey = key,
                    Timeout = RequestTimeout,
                    Messages =
                    [
                        new GrokChatMessage("system", SummarySystemPrompt),
                        new GrokChatMessage("user", GrokPayloads.Savings(facts))
                    ]
                },
                cancellationToken).ConfigureAwait(false);

            return GrokResponseParser.TryParseSummary(content, out var summary)
                ? GrokSavingsAdvice.FromModel(summary)
                : GrokSavingsAdvice.Fallback();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return GrokSavingsAdvice.Fallback();
        }
    }

    private bool TryGetKey(out string key)
    {
        key = string.Empty;
        try
        {
            var value = _keys.GetApiKey();
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            key = value;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
