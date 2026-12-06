namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Un motor puede entregar otro contenedor (p. ej. BMP → PNG) sin tocar el original.
/// </summary>
internal interface IOutputFormatRewrite
{
    string OutputExtension { get; }
}
