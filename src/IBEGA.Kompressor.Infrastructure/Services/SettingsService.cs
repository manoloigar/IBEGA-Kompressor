using System.Text.Json;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Implementación de ISettingsService que persiste la configuración en un archivo JSON local.
/// </summary>
public sealed class SettingsService : ISettingsService
{
    private readonly string _settingsPath;

    /// <inheritdoc />
    public string? OutputDirectory { get; set; }

    /// <inheritdoc />
    public string Language { get; set; } = "es";

    /// <inheritdoc />
    public int DefaultQuality { get; set; } = 55;

    /// <inheritdoc />
    public bool OpenOutputFolderWhenDone { get; set; }

    public SettingsService()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IBEGA-Kompressor");
        Directory.CreateDirectory(appData);
        _settingsPath = Path.Combine(appData, "settings.json");
    }

    /// <summary>
    /// Constructor para testing: permite inyectar una ruta personalizada.
    /// </summary>
    public SettingsService(string settingsFilePath)
    {
        _settingsPath = settingsFilePath;
        var dir = Path.GetDirectoryName(settingsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync()
    {
        var data = new SettingsData
        {
            OutputDirectory = OutputDirectory,
            Language = Language,
            DefaultQuality = DefaultQuality,
            OpenOutputFolderWhenDone = OpenOutputFolderWhenDone
        };

        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions
        {
            WriteIndented = true
        });

        await File.WriteAllTextAsync(_settingsPath, json);
    }

    /// <inheritdoc />
    public async Task LoadAsync()
    {
        if (!File.Exists(_settingsPath)) return;

        try
        {
            var json = await File.ReadAllTextAsync(_settingsPath);
            var data = JsonSerializer.Deserialize<SettingsData>(json);

            if (data != null)
            {
                OutputDirectory = data.OutputDirectory;
                Language = data.Language ?? "es";
                DefaultQuality = data.DefaultQuality > 0 ? data.DefaultQuality : 55;
                OpenOutputFolderWhenDone = data.OpenOutputFolderWhenDone;
            }
        }
        catch
        {
            // Si el archivo está corrupto, usar valores por defecto
        }
    }

    private sealed class SettingsData
    {
        public string? OutputDirectory { get; set; }
        public string? Language { get; set; }
        public int DefaultQuality { get; set; }
        public bool OpenOutputFolderWhenDone { get; set; }
    }
}
