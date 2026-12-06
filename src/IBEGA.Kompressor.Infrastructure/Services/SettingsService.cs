using System.Collections.Concurrent;
using System.Text.Json;
using IBEGA.Kompressor.Core.Services;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Implementación de ISettingsService que persiste la configuración en un archivo JSON local.
/// </summary>
public sealed class SettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> SaveGates = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _settingsPath;

    /// <inheritdoc />
    public string? OutputDirectory { get; set; }

    /// <inheritdoc />
    public string Language { get; set; } = "es";

    /// <inheritdoc />
    public int DefaultQuality { get; set; } = 55;

    /// <inheritdoc />
    public bool OpenOutputFolderWhenDone { get; set; }

    /// <inheritdoc />
    public string GrokModelId { get; set; } = GrokModelIds.Default;

    /// <inheritdoc />
    public bool RecommendProfileWithGrok { get; set; } = true;

    /// <inheritdoc />
    public bool SummarizeSavingsWithGrok { get; set; } = true;

    /// <inheritdoc />
    public string? LoadWarning { get; private set; }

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
        _settingsPath = Path.GetFullPath(settingsFilePath);
        var dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync()
    {
        var gate = SaveGates.GetOrAdd(_settingsPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        var temporary = string.Empty;
        try
        {
            var data = new SettingsData
            {
                OutputDirectory = OutputDirectory,
                Language = Language,
                DefaultQuality = DefaultQuality,
                OpenOutputFolderWhenDone = OpenOutputFolderWhenDone,
                GrokModelId = GrokModelId,
                RecommendProfileWithGrok = RecommendProfileWithGrok,
                SummarizeSavingsWithGrok = SummarizeSavingsWithGrok
            };

            var json = JsonSerializer.Serialize(data, JsonOptions);
            var directory = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            temporary = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(temporary, json).ConfigureAwait(false);

            if (File.Exists(_settingsPath))
            {
                File.Replace(temporary, _settingsPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporary, _settingsPath);
            }
        }
        finally
        {
            if (!string.IsNullOrEmpty(temporary) && File.Exists(temporary))
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                    // El temporal no puede impedir que se suelte el candado.
                }
            }

            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task LoadAsync()
    {
        LoadWarning = null;
        if (!File.Exists(_settingsPath))
        {
            return;
        }

        try
        {
            var json = await File.ReadAllTextAsync(_settingsPath).ConfigureAwait(false);
            var data = JsonSerializer.Deserialize<SettingsData>(json);
            if (data is null)
            {
                throw new JsonException("El JSON de ajustes no contiene un objeto.");
            }

            OutputDirectory = data.OutputDirectory;
            Language = data.Language ?? "es";
            DefaultQuality = data.DefaultQuality > 0 ? data.DefaultQuality : 55;
            OpenOutputFolderWhenDone = data.OpenOutputFolderWhenDone;
            GrokModelId = string.IsNullOrWhiteSpace(data.GrokModelId)
                ? GrokModelIds.Default
                : data.GrokModelId.Trim();
            RecommendProfileWithGrok = data.RecommendProfileWithGrok ?? true;
            SummarizeSavingsWithGrok = data.SummarizeSavingsWithGrok ?? true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            BackupCorruptAndUseDefaults(ex);
        }
    }

    private void BackupCorruptAndUseDefaults(Exception ex)
    {
        var backupPath = _settingsPath + ".bak";
        var backedUp = false;
        try
        {
            if (File.Exists(_settingsPath))
            {
                File.Copy(_settingsPath, backupPath, overwrite: true);
                File.Delete(_settingsPath);
                backedUp = true;
            }
        }
        catch (Exception backupEx) when (backupEx is IOException or UnauthorizedAccessException)
        {
            backedUp = false;
            ex = new IOException(ex.Message + " " + backupEx.Message, backupEx);
        }

        OutputDirectory = null;
        Language = "es";
        DefaultQuality = 55;
        OpenOutputFolderWhenDone = false;
        GrokModelId = GrokModelIds.Default;
        RecommendProfileWithGrok = true;
        SummarizeSavingsWithGrok = true;
        LoadWarning = backedUp
            ? "El archivo de ajustes estaba dañado. Se guardó una copia "
                + Path.GetFileName(backupPath)
                + " y se restauraron los valores predeterminados. "
                + ex.Message
            : "El archivo de ajustes estaba dañado y no se pudo guardar la copia .bak. "
                + "Se usarán los valores predeterminados. "
                + ex.Message;
    }

    private sealed class SettingsData
    {
        public string? OutputDirectory { get; set; }
        public string? Language { get; set; }
        public int DefaultQuality { get; set; }
        public bool OpenOutputFolderWhenDone { get; set; }
        public string? GrokModelId { get; set; }
        public bool? RecommendProfileWithGrok { get; set; }
        public bool? SummarizeSavingsWithGrok { get; set; }
    }
}
