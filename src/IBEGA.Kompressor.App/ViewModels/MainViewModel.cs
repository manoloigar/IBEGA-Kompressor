using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.App.ViewModels;

/// <summary>
/// ViewModel principal: cola, potencia, cifrado opcional y ejecución del pipeline.
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly ICompressionOrchestrator _orchestrator;
    private readonly ISettingsService _settingsService;
    private readonly IArchiveContainerService _archiveService;
    private CancellationTokenSource? _cts;

    public ObservableCollection<CompressionJob> Jobs { get; } = [];

    public ObservableCollection<CompressionResult> Results { get; } = [];

    private bool _isProcessing;
    public bool IsProcessing
    {
        get => _isProcessing;
        set
        {
            if (SetProperty(ref _isProcessing, value))
            {
                OnIsProcessingChanged(value);
            }
        }
    }

    private double _overallProgress;
    public double OverallProgress
    {
        get => _overallProgress;
        set => SetProperty(ref _overallProgress, value);
    }

    private string _statusMessage = "Suelta archivos o elige una carpeta para empezar.";
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    private int _completedCount;
    public int CompletedCount
    {
        get => _completedCount;
        set => SetProperty(ref _completedCount, value);
    }

    private int _totalCount;
    public int TotalCount
    {
        get => _totalCount;
        set => SetProperty(ref _totalCount, value);
    }

    private string _outputDirectory = string.Empty;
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
        string.IsNullOrWhiteSpace(OutputDirectory) ? "Elige una carpeta de destino" : OutputDirectory;

    private int _powerIndex = (int)CompressionPower.Balanced;
    public int PowerIndex
    {
        get => _powerIndex;
        set
        {
            if (SetProperty(ref _powerIndex, value))
            {
                _settingsService.DefaultQuality = CompressionOptions.QualityFromPower(CurrentPower);
                _ = _settingsService.SaveAsync();
                OnPropertyChanged(nameof(PowerDescription));
            }
        }
    }

    public CompressionPower CurrentPower => PowerIndex switch
    {
        0 => CompressionPower.Fast,
        2 => CompressionPower.Maximum,
        _ => CompressionPower.Balanced
    };

    public string PowerDescription => CurrentPower switch
    {
        CompressionPower.Fast => "Más rápido, menos reducción.",
        CompressionPower.Maximum => "Máxima reducción. Tarda más.",
        _ => "Equilibrio entre tamaño y velocidad."
    };

    private bool _protectWithPassword;
    public bool ProtectWithPassword
    {
        get => _protectWithPassword;
        set
        {
            if (SetProperty(ref _protectWithPassword, value))
            {
                OnPropertyChanged(nameof(ProtectionHint));
            }
        }
    }

    private string _password = string.Empty;
    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value);
    }

    public string ProtectionHint =>
        ProtectWithPassword
            ? "El .ibk se cifra con AES-256. Sin la clave no se abre."
            : "Sin clave: comprimido en local, no cifrado.";

    public MainViewModel(
        ICompressionOrchestrator orchestrator,
        ISettingsService settingsService,
        IArchiveContainerService archiveService)
    {
        _orchestrator = orchestrator;
        _settingsService = settingsService;
        _archiveService = archiveService;
        _outputDirectory = settingsService.OutputDirectory ?? string.Empty;
        _powerIndex = (int)CompressionOptions.PowerFromQuality(settingsService.DefaultQuality);
    }

    public void SetOutputDirectory(string directory)
    {
        OutputDirectory = directory;
        _settingsService.OutputDirectory = directory;
        _ = _settingsService.SaveAsync();
        StatusMessage = $"Destino: {directory}";
    }

    public async Task AddFilesAsync(IEnumerable<string> filePaths, string outputDirectory)
    {
        var selectedFiles = filePaths.Where(File.Exists).ToArray();
        if (selectedFiles.Length == 0) return;

        SetOutputDirectoryIfEmpty(outputDirectory);

        var archives = selectedFiles.Where(_archiveService.CanExtract).ToArray();
        var toCompress = selectedFiles.Where(path => !_archiveService.CanExtract(path)).ToArray();

        foreach (var archive in archives)
        {
            await ExtractArchiveAsync(archive);
        }

        if (toCompress.Length == 0)
        {
            CompressAllCommand.NotifyCanExecuteChanged();
            ClearCommand.NotifyCanExecuteChanged();
            return;
        }

        if (toCompress.Length > 1)
        {
            var archiveName = GetArchiveName(toCompress);
            var outputPath = GetAvailableOutputPath(
                Path.Combine(outputDirectory, $"{archiveName}_compressed.ibk"));

            Jobs.Add(new CompressionJob
            {
                InputPaths = toCompress,
                OutputPath = outputPath
            });
        }
        else
        {
            var filePath = toCompress[0];
            var fileName = Path.GetFileNameWithoutExtension(filePath);
            var extension = CompressedOutputExtension(filePath);
            var outputPath = GetAvailableOutputPath(
                Path.Combine(outputDirectory, $"{fileName}_compressed{extension}"));

            Jobs.Add(new CompressionJob
            {
                InputPaths = new[] { filePath },
                OutputPath = outputPath
            });
        }

        TotalCount = Jobs.Count;
        StatusMessage = $"{Jobs.Count} trabajo(s) en cola.";
        CompressAllCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }

    public void AddFolder(string folderPath, string outputDirectory)
    {
        if (!Directory.Exists(folderPath)) return;

        SetOutputDirectoryIfEmpty(outputDirectory);

        var normalizedPath = Path.TrimEndingDirectorySeparator(folderPath);
        var folderName = Path.GetFileName(normalizedPath);
        var outputPath = GetAvailableOutputPath(
            Path.Combine(outputDirectory, $"{folderName}_compressed.ibk"));

        Jobs.Add(new CompressionJob
        {
            InputPaths = new[] { normalizedPath },
            OutputPath = outputPath
        });

        TotalCount = Jobs.Count;
        StatusMessage = $"{Jobs.Count} trabajo(s) en cola.";
        CompressAllCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }

    private void SetOutputDirectoryIfEmpty(string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(OutputDirectory) && !string.IsNullOrWhiteSpace(outputDirectory))
        {
            OutputDirectory = outputDirectory;
        }
    }

    private static string GetArchiveName(IReadOnlyList<string> filePaths)
    {
        var firstDirectory = Path.GetDirectoryName(filePaths[0]);
        if (!string.IsNullOrWhiteSpace(firstDirectory)
            && filePaths.All(path => string.Equals(
                Path.GetDirectoryName(path), firstDirectory, StringComparison.OrdinalIgnoreCase)))
        {
            return Path.GetFileName(firstDirectory);
        }

        return "Archive";
    }

    private static string CompressedOutputExtension(string inputPath)
    {
        var extension = Path.GetExtension(inputPath);
        if (string.Equals(extension, ".bmp", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase))
        {
            return ".png";
        }

        if (string.Equals(extension, ".webp", StringComparison.OrdinalIgnoreCase))
        {
            return ".jpg";
        }

        return extension;
    }

    private static string GetAvailableOutputPath(string outputPath)
    {
        if (!File.Exists(outputPath)) return outputPath;

        var directory = Path.GetDirectoryName(outputPath) ?? string.Empty;
        var fileName = Path.GetFileNameWithoutExtension(outputPath);
        var extension = Path.GetExtension(outputPath);
        var counter = 1;
        string candidate;

        do
        {
            candidate = Path.Combine(directory, $"{fileName}_{counter}{extension}");
            counter++;
        }
        while (File.Exists(candidate));

        return candidate;
    }

    [RelayCommand(CanExecute = nameof(CanCompress))]
    private async Task CompressAllAsync()
    {
        if (Jobs.Count == 0) return;

        if (ProtectWithPassword && string.IsNullOrWhiteSpace(Password))
        {
            StatusMessage = "Activa el candado solo si escribes una contraseña.";
            return;
        }

        IsProcessing = true;
        CompletedCount = 0;
        TotalCount = Jobs.Count;
        _cts = new CancellationTokenSource();

        var options = CompressionOptions.FromQuality(
            _settingsService.DefaultQuality,
            ProtectWithPassword ? Password : null);

        try
        {
            for (var i = 0; i < Jobs.Count; i++)
            {
                var job = Jobs[i];

                if (_cts.Token.IsCancellationRequested) break;

                StatusMessage = $"Comprimiendo: {job.FileName}";

                var progress = new Progress<double>(p =>
                {
                    var jobProgress = (i + p) / Jobs.Count;
                    OverallProgress = jobProgress;
                });

                var result = await _orchestrator.ProcessAsync(
                    job,
                    options,
                    _cts.Token,
                    progress);

                job.CompressedSizeBytes = result.CompressedSizeBytes;
                Results.Add(result);
                CompletedCount = i + 1;
            }

            StatusMessage = _cts.Token.IsCancellationRequested
                ? "Operación cancelada."
                : BuildCompletionSummary();

            if (!_cts.Token.IsCancellationRequested
                && _settingsService.OpenOutputFolderWhenDone
                && Results.Any(r => r.Success))
            {
                OpenOutputFolder();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsProcessing = false;
            OverallProgress = 1.0;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private string BuildCompletionSummary()
    {
        var success = Results.Count(r => r.Success);
        var skipped = Results.Count(r => r.WasSkipped);
        var original = Results.Where(r => r.Success).Sum(r => r.OriginalSizeBytes);
        var compressed = Results.Where(r => r.Success).Sum(r => r.CompressedSizeBytes);
        if (success == 0)
        {
            return $"Sin archivos reducidos. Omitidos: {skipped}.";
        }

        var saved = original - compressed;
        var percent = original > 0 ? (double)saved / original * 100 : 0;
        return $"Listo: {success} archivo(s). Ahorro {percent:0.#}% ({FormatBytes(saved)}).";
    }

    private static string FormatBytes(long bytes)
    {
        var abs = Math.Abs(bytes);
        string[] suffixes = ["B", "KB", "MB", "GB"];
        var order = 0;
        double size = abs;
        while (size >= 1024 && order < suffixes.Length - 1)
        {
            order++;
            size /= 1024;
        }

        var sign = bytes < 0 ? "-" : "";
        return $"{sign}{size:0.##} {suffixes[order]}";
    }

    public async Task ExtractArchiveAsync(string archivePath)
    {
        if (IsProcessing) return;

        if (!_archiveService.CanExtract(archivePath))
        {
            StatusMessage = "Ese archivo no es un contenedor IBK.";
            return;
        }

        if (_archiveService.RequiresPassword(archivePath) && string.IsNullOrWhiteSpace(Password))
        {
            StatusMessage = "Este .ibk está cifrado. Escribe la contraseña y vuelve a extraer.";
            return;
        }

        var destination = GetAvailableExtractDirectory(archivePath);
        IsProcessing = true;
        try
        {
            StatusMessage = $"Extrayendo: {Path.GetFileName(archivePath)}";
            var options = CompressionOptions.FromQuality(
                _settingsService.DefaultQuality,
                string.IsNullOrWhiteSpace(Password) ? null : Password);
            await _archiveService.ExtractAsync(archivePath, destination, options);
            StatusMessage = $"Extraído en: {destination}";
            OutputDirectory = Path.GetDirectoryName(destination) ?? OutputDirectory;
        }
        catch (Exception ex)
        {
            StatusMessage = $"No se pudo extraer: {ex.Message}";
        }
        finally
        {
            IsProcessing = false;
        }
    }

    public void OpenOutputFolder()
    {
        var folder = Results.LastOrDefault(r => r.Success && !string.IsNullOrWhiteSpace(r.OutputPath))?.OutputPath;
        var directory = folder != null
            ? Path.GetDirectoryName(folder)
            : OutputDirectory;

        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            StatusMessage = "Todavía no hay una carpeta de destino para abrir.";
            return;
        }

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = directory,
            UseShellExecute = true
        });
    }

    private string GetAvailableExtractDirectory(string archivePath)
    {
        var parent = OutputDirectory;
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
        {
            parent = Path.GetDirectoryName(archivePath) ?? Path.GetTempPath();
        }

        var name = Path.GetFileNameWithoutExtension(archivePath) + "_extracted";
        var destination = Path.Combine(parent, name);
        var counter = 1;
        while (Directory.Exists(destination) || File.Exists(destination))
        {
            destination = Path.Combine(parent, $"{name}_{counter}");
            counter++;
        }

        return destination;
    }

    private bool CanCompress() => Jobs.Count > 0 && !IsProcessing;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _cts?.Cancel();
        StatusMessage = "Cancelando...";
    }

    private bool CanCancel() => IsProcessing;

    [RelayCommand(CanExecute = nameof(CanClear))]
    private void Clear()
    {
        Jobs.Clear();
        Results.Clear();
        CompletedCount = 0;
        TotalCount = 0;
        OverallProgress = 0;
        StatusMessage = "Suelta archivos o elige una carpeta para empezar.";
        CompressAllCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }

    private bool CanClear() => !IsProcessing && Jobs.Count > 0;

    private void OnIsProcessingChanged(bool value)
    {
        CompressAllCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }
}
