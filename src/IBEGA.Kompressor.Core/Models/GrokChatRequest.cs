namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Petición de chat. <see cref="ApiKey"/> va solo en la cabecera Authorization
/// y no debe acabar en logs, ajustes ni en el texto de los mensajes.
/// </summary>
public sealed class GrokChatRequest
{
    public required string Model { get; init; }

    public required string ApiKey { get; init; }

    public required IReadOnlyList<GrokChatMessage> Messages { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);
}

public sealed record GrokChatMessage(string Role, string Content);
