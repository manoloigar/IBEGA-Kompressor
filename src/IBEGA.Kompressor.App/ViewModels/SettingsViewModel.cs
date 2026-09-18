using CommunityToolkit.Mvvm.ComponentModel;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly MainViewModel _mainViewModel;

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
                _ = _settingsService.SaveAsync();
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
                _ = _settingsService.SaveAsync();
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
}
