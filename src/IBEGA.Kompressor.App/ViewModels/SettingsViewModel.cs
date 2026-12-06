using CommunityToolkit.Mvvm.ComponentModel;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly MainViewModel _mainViewModel;
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public SettingsViewModel(ISettingsService settingsService, MainViewModel mainViewModel)
    {
        _settingsService = settingsService;
        _mainViewModel = mainViewModel;
        _outputDirectory = settingsService.OutputDirectory ?? string.Empty;
        _powerIndex = (int)CompressionOptions.PowerFromQuality(settingsService.DefaultQuality);
        _openOutputFolderWhenDone = settingsService.OpenOutputFolderWhenDone;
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
