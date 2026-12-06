using CommunityToolkit.Mvvm.ComponentModel;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly IGrokApiKeyStore _grokKeys;
    private readonly MainViewModel _mainViewModel;
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public SettingsViewModel(
        ISettingsService settingsService,
        MainViewModel mainViewModel,
        IGrokApiKeyStore grokKeys)
    {
        _settingsService = settingsService;
        _mainViewModel = mainViewModel;
        _grokKeys = grokKeys;
        _outputDirectory = settingsService.OutputDirectory ?? string.Empty;
        _powerIndex = (int)CompressionOptions.PowerFromQuality(settingsService.DefaultQuality);
        _openOutputFolderWhenDone = settingsService.OpenOutputFolderWhenDone;
        _grokModelId = settingsService.GrokModelId;
        _recommendProfileWithGrok = settingsService.RecommendProfileWithGrok;
        _summarizeSavingsWithGrok = settingsService.SummarizeSavingsWithGrok;
    }

    private string _outputDirectory;
    public string OutputDirectory
    {
        get => _outputDirectory;
        set
        {
            if (SetProperty(ref _outputDirectory, value))
            {
                OnPropertyChanged(nameof(OutputDirectoryDisplay));
            }
        }
    }

    public string OutputDirectoryDisplay =>
        string.IsNullOrWhiteSpace(OutputDirectory) ? "Aún no hay carpeta de destino" : OutputDirectory;

    private int _powerIndex;
    public int PowerIndex
    {
        get => _powerIndex;
        set
        {
            if (SetProperty(ref _powerIndex, value))
            {
                _mainViewModel.PowerIndex = value;
                _settingsService.DefaultQuality = CompressionOptions.QualityFromPower(_mainViewModel.CurrentPower);
                QueueSave();
            }
        }
    }

    private bool _openOutputFolderWhenDone;
    public bool OpenOutputFolderWhenDone
    {
        get => _openOutputFolderWhenDone;
        set
        {
            if (SetProperty(ref _openOutputFolderWhenDone, value))
            {
                _settingsService.OpenOutputFolderWhenDone = value;
                QueueSave();
            }
        }
    }

    private string _grokModelId;
    public string GrokModelId
    {
        get => _grokModelId;
        set
        {
            if (SetProperty(ref _grokModelId, value))
            {
                _settingsService.GrokModelId = value;
                QueueSave();
            }
        }
    }

    private bool _recommendProfileWithGrok;
    public bool RecommendProfileWithGrok
    {
        get => _recommendProfileWithGrok;
        set
        {
            if (SetProperty(ref _recommendProfileWithGrok, value))
            {
                _settingsService.RecommendProfileWithGrok = value;
                QueueSave();
            }
        }
    }

    private bool _summarizeSavingsWithGrok;
    public bool SummarizeSavingsWithGrok
    {
        get => _summarizeSavingsWithGrok;
        set
        {
            if (SetProperty(ref _summarizeSavingsWithGrok, value))
            {
                _settingsService.SummarizeSavingsWithGrok = value;
                QueueSave();
            }
        }
    }

    public bool GrokControlsEnabled => _grokKeys.HasApiKey;

    public bool HasStoredGrokKey => _grokKeys.HasStoredKey;

    public string GrokHint
    {
        get
        {
            if (_grokKeys.HasEnvironmentKey)
            {
                return "Hay una clave en la variable XAI_API_KEY. No se muestra. "
                    + "A Grok solo se envían tipos de archivo y tamaños, nunca el contenido. "
                    + "Puedes apagar las propuestas aquí.";
            }

            if (_grokKeys.HasStoredKey)
            {
                return "Hay una clave guardada en este equipo (Administrador de credenciales o DPAPI). "
                    + "No se muestra ni se escribe en los ajustes. "
                    + "A Grok solo se envían tipos de archivo y tamaños.";
            }

            return "Sin clave de xAI, Kompressor no llama a Grok y comprime como siempre. "
                + "Define XAI_API_KEY o guarda una clave aquí. Nunca se envía el contenido de los archivos.";
        }
    }

    /// <summary>
    /// Guarda la clave fuera del JSON de ajustes. Devuelve false si no se pudo, sin registrar la clave.
    /// </summary>
    public bool TrySaveGrokApiKey(string apiKey)
    {
        try
        {
            _grokKeys.SaveApiKey(apiKey);
            NotifyGrokState();
            return true;
        }
        catch (Exception ex)
        {
            var safe = SecretText.Redact(ex.Message, apiKey);
            StartupLog.Write("SettingsViewModel.GrokKey" + Environment.NewLine + safe);
            try
            {
                UserNotice.Show(
                    "No se pudo guardar la clave de xAI.\n\n" + safe,
                    NoticeKind.Warning);
            }
            catch (Exception noticeEx)
            {
                StartupLog.Write(
                    "SettingsViewModel.GrokKey notice"
                    + Environment.NewLine
                    + SecretText.Redact(noticeEx.Message, apiKey));
            }

            return false;
        }
    }

    public void ClearStoredGrokApiKey()
    {
        try
        {
            _grokKeys.ClearStoredApiKey();
            NotifyGrokState();
        }
        catch (Exception ex)
        {
            StartupLog.Write("SettingsViewModel.GrokKeyClear" + Environment.NewLine + ex.Message);
            try
            {
                UserNotice.Show(
                    "No se pudo quitar la clave de xAI.\n\n" + ex.Message,
                    NoticeKind.Warning);
            }
            catch (Exception noticeEx)
            {
                StartupLog.Write("SettingsViewModel.GrokKeyClear notice" + Environment.NewLine + noticeEx.Message);
            }
        }
    }

    public void SetOutputDirectory(string directory)
    {
        OutputDirectory = directory;
        _mainViewModel.SetOutputDirectory(directory);
    }

    public void ReloadFromSettings()
    {
        OutputDirectory = _settingsService.OutputDirectory ?? string.Empty;
        var power = (int)CompressionOptions.PowerFromQuality(_settingsService.DefaultQuality);
        if (_powerIndex != power)
        {
            _powerIndex = power;
            OnPropertyChanged(nameof(PowerIndex));
        }

        var openFolder = _settingsService.OpenOutputFolderWhenDone;
        if (_openOutputFolderWhenDone != openFolder)
        {
            _openOutputFolderWhenDone = openFolder;
            OnPropertyChanged(nameof(OpenOutputFolderWhenDone));
        }

        if (_grokModelId != _settingsService.GrokModelId)
        {
            _grokModelId = _settingsService.GrokModelId;
            OnPropertyChanged(nameof(GrokModelId));
        }

        if (_recommendProfileWithGrok != _settingsService.RecommendProfileWithGrok)
        {
            _recommendProfileWithGrok = _settingsService.RecommendProfileWithGrok;
            OnPropertyChanged(nameof(RecommendProfileWithGrok));
        }

        if (_summarizeSavingsWithGrok != _settingsService.SummarizeSavingsWithGrok)
        {
            _summarizeSavingsWithGrok = _settingsService.SummarizeSavingsWithGrok;
            OnPropertyChanged(nameof(SummarizeSavingsWithGrok));
        }

        NotifyGrokState();
    }

    private void NotifyGrokState()
    {
        OnPropertyChanged(nameof(GrokHint));
        OnPropertyChanged(nameof(GrokControlsEnabled));
        OnPropertyChanged(nameof(HasStoredGrokKey));
    }

    /// <summary>
    /// Las propiedades pueden cambiar varias veces seguidas. Las escrituras entran de una en una
    /// para no pisarse el archivo de ajustes.
    /// </summary>
    private void QueueSave()
    {
        _ = SaveInOrderAsync();
    }

    private async Task SaveInOrderAsync()
    {
        await _saveLock.WaitAsync().ConfigureAwait(true);
        Exception? error = null;
        try
        {
            await _settingsService.SaveAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            _saveLock.Release();
        }

        if (error is null)
        {
            return;
        }

        StartupLog.Write(error, "SettingsViewModel.Save");
        try
        {
            UserNotice.Show(
                "No se pudieron guardar los ajustes.\n\n" + error.Message,
                NoticeKind.Warning);
        }
        catch (Exception noticeEx)
        {
            StartupLog.Write(noticeEx, "SettingsViewModel notice");
        }
    }
}
