namespace IBEGA.Kompressor.Core.Services.Interfaces;

/// <summary>
/// Lectura de variables de entorno, separada para poder probarla sin tocar el proceso.
/// </summary>
public interface IGrokEnvironment
{
    string? GetVariable(string name);
}
