namespace IBEGA.Kompressor.Core.Models;

/// <summary>
/// Perfil de potencia visible en la UI. Se traduce a <see cref="CompressionOptions.Quality"/>.
/// </summary>
public enum CompressionPower
{
    Fast = 0,
    Balanced = 1,
    Maximum = 2
}

/// <summary>
/// Opciones de compresión que se pasan a cada ICompressionService.
/// Cada módulo puede interpretar estas opciones según su tipo.
/// </summary>
public sealed class CompressionOptions
{
    /// <summary>
    /// Nivel de calidad (0-100).
    /// 100 = máxima calidad (menor compresión), 0 = máxima compresión (menor calidad).
    /// No todos los módulos lo utilizan.
    /// </summary>
    public int Quality { get; init; } = 55;

    /// <summary>
    /// Si se conservan EXIF, GPS y el resto de metadatos descriptivos.
    /// El perfil ICC y la orientación se conservan aunque este valor sea false.
    /// Si la orientación no cabe en el archivo de salida, se aplica a los píxeles.
    /// </summary>
    public bool PreserveMetadata { get; init; } = true;

    /// <summary>
    /// Contraseña opcional para cifrar el contenedor IBK (AES-256-GCM).
    /// Nunca se persiste. Si es null o vacía, el archivo no se cifra.
    /// </summary>
    public string? Password { get; init; }

    /// <summary>True cuando hay una contraseña no vacía.</summary>
    public bool Encrypt => !string.IsNullOrEmpty(Password);

    /// <summary>
    /// Opciones por defecto para una compresión balanceada.
    /// </summary>
    public static CompressionOptions Default => FromPower(CompressionPower.Balanced);

    public static int QualityFromPower(CompressionPower power) => power switch
    {
        CompressionPower.Fast => 90,
        CompressionPower.Maximum => 10,
        _ => 55
    };

    public static CompressionPower PowerFromQuality(int quality) => quality switch
    {
        >= 80 => CompressionPower.Fast,
        <= 25 => CompressionPower.Maximum,
        _ => CompressionPower.Balanced
    };

    public static CompressionOptions FromPower(CompressionPower power, string? password = null) => new()
    {
        Quality = QualityFromPower(power),
        Password = string.IsNullOrEmpty(password) ? null : password
    };

    public static CompressionOptions FromQuality(int quality, string? password = null) => new()
    {
        Quality = Math.Clamp(quality, 0, 100),
        Password = string.IsNullOrEmpty(password) ? null : password
    };
}
