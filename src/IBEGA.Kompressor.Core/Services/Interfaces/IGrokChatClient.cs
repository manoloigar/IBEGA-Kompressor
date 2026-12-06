using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services;

namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Cliente de chat. La implementación real usa <see cref="HttpClient"/> contra
/// https://api.x.ai/v1/chat/completions. Los tests sustituyen esta interfaz.
/// </summary>
public interface IGrokChatClient
{
    /// <summary>
    /// Devuelve el texto del asistente.
    /// Lanza <see cref="GrokChatException"/> si hay error HTTP, tiempo agotado o JSON inválido.
    /// Si <paramref name="cancellationToken"/> se cancela, la excepción no se convierte.
    /// </summary>
    Task<string> CompleteAsync(GrokChatRequest request, CancellationToken cancellationToken);
}
