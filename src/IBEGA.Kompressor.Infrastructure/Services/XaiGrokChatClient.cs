using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Llama a https://api.x.ai/v1/chat/completions con <see cref="HttpClient"/>.
/// La clave viaja solo en Authorization y no se escribe en excepciones ni en el cuerpo.
/// </summary>
public sealed class XaiGrokChatClient : IGrokChatClient, IDisposable
{
    private static readonly JsonSerializerOptions PayloadJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;

    public XaiGrokChatClient()
        : this(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        })
    {
    }

    internal XaiGrokChatClient(HttpMessageHandler handler)
    {
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("IBEGA-Kompressor");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public async Task<string> CompleteAsync(GrokChatRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var budget = request.Timeout > TimeSpan.Zero ? request.Timeout : GrokAdvisor.RequestTimeout;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(budget);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, GrokAdvisor.ChatCompletionsEndpoint);
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.ApiKey);
        var payload = JsonSerializer.Serialize(
            new ChatPayload
            {
                Model = request.Model,
                Messages = request.Messages
                    .Select(message => new ChatMessagePayload
                    {
                        Role = message.Role,
                        Content = message.Content
                    })
                    .ToArray(),
                Stream = false
            },
            PayloadJson);
        httpRequest.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GrokChatException("La llamada a Grok agotó el tiempo de espera.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new GrokChatException("No se pudo contactar con la API de Grok.", ex);
        }

        using (response)
        {
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new GrokChatException("La llamada a Grok agotó el tiempo de espera.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new GrokChatException("Grok respondió HTTP " + (int)response.StatusCode + ".");
            }

            try
            {
                using var document = JsonDocument.Parse(body);
                var content = ReadAssistantContent(document.RootElement);
                if (string.IsNullOrWhiteSpace(content))
                {
                    throw new GrokChatException("Grok devolvió una respuesta vacía.");
                }

                return content;
            }
            catch (GrokChatException)
            {
                throw;
            }
            catch (JsonException)
            {
                // El mensaje de JsonException puede citar el cuerpo. No se adjunta: podría repetir la clave.
                throw new GrokChatException("La respuesta de Grok no es JSON válido.");
            }
        }
    }

    public void Dispose() => _http.Dispose();

    private static string? ReadAssistantContent(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            return null;
        }

        if (!choices[0].TryGetProperty("message", out var message)
            || message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("content", out var content))
        {
            return null;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString();
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var builder = new StringBuilder();
        foreach (var part in content.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.String)
            {
                builder.Append(part.GetString());
            }
            else if (part.ValueKind == JsonValueKind.Object
                && part.TryGetProperty("text", out var text)
                && text.ValueKind == JsonValueKind.String)
            {
                builder.Append(text.GetString());
            }
        }

        return builder.ToString();
    }

    private sealed class ChatPayload
    {
        [JsonPropertyName("model")]
        public required string Model { get; init; }

        [JsonPropertyName("messages")]
        public required ChatMessagePayload[] Messages { get; init; }

        [JsonPropertyName("stream")]
        public bool Stream { get; init; }
    }

    private sealed class ChatMessagePayload
    {
        [JsonPropertyName("role")]
        public required string Role { get; init; }

        [JsonPropertyName("content")]
        public required string Content { get; init; }
    }
}
