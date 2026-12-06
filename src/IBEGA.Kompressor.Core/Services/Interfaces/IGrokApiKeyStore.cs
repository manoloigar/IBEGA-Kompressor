namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Lee la clave de xAI. El entorno gana sobre la clave guardada en el equipo.
/// Las implementaciones no escriben la clave en logs ni en el JSON de ajustes.
/// </summary>
public interface IGrokApiKeyStore
{
    /// <summary>Nombre de la variable de entorno. No es la clave.</summary>
    string EnvironmentVariableName { get; }

    string? GetApiKey();

    bool HasApiKey { get; }

    bool HasEnvironmentKey { get; }

    bool HasStoredKey { get; }

    void SaveApiKey(string apiKey);

    void ClearStoredApiKey();
}
