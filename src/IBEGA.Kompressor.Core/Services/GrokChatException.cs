namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Fallo de transporte o de formato al hablar con la API de xAI.
/// El mensaje no incluye la clave ni el cuerpo de la respuesta.
/// </summary>
public sealed class GrokChatException : Exception
{
    public GrokChatException(string message)
        : base(message)
    {
    }

    public GrokChatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
