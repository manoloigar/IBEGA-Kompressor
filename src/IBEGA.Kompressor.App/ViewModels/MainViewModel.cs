using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.App.ViewModels;

/// <summary>
/// ViewModel principal de la aplicación.
/// Gestiona la lista de archivos, la ejecución del pipeline y el progreso.
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly ICompressionOrchestrator _orchestrator;
    private readonly IFileCategorizationService _categorizationService;
    private readonly ISettingsService _settingsService;
    private CancellationTokenSource? _cts;

    /// <summary>
    /// Lista de trabajos de compresión actuales.
    /// </summary>
    public ObservableCollection<CompressionJob> Jobs { get; } = [];

    /// <summary>
    /// Resultados de compresión completados.
    /// </summary>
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

    private string _statusMessage = string.Empty;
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

    public MainViewModel(
        ICompressionOrchestrator orchestrator,
        IFileCategorizationService categorizationService,
        ISettingsService settingsService)
    {
        _orchestrator = orchestrator;
        _categorizationService = categorizationService;
        _settingsService = settingsService;
    }

    /// <summary>
    /// Agrega archivos a la cola de compresión.
    /// Se llama desde la View después de un file picker.
    /// </summary>
    public void AddFiles(IEnumerable<string> filePaths, string outputDirectory)
    {
        var selectedFiles = filePaths.Where(File.Exists).ToArray();
        if (selectedFiles.Length == 0) return;

        if (selectedFiles.Length > 1)
        {
            var archiveName = GetArchiveName(selectedFiles);
            var outputPath = GetAvailableOutputPath(
                Path.Combine(outputDirectory, $"{archiveName}_compressed.zip"));

            Jobs.Add(new CompressionJob
            {
                InputPaths = selectedFiles,
                OutputPath = outputPath
            });
        }
        else
        {
            var filePath = selectedFiles[0];

            var fileName = Path.GetFileNameWithoutExtension(filePath);
            var extension = Path.GetExtension(filePath);
            var outputPath = GetAvailableOutputPath(
                Path.Combine(outputDirectory, $"{fileName}_compressed{extension}"));

            var job = new CompressionJob
            {
                InputPaths = [filePath],
                OutputPath = outputPath
            };

            Jobs.Add(job);
        }

        TotalCount = Jobs.Count;
    }

    /// <summary>
    /// Agrega una carpeta completa como un solo trabajo ZIP recursivo.
    /// </summary>
    public void AddFolder(string folderPath, string outputDirectory)
    {
        if (!Directory.Exists(folderPath)) return;

        var normalizedPath = Path.TrimEndingDirectorySeparator(folderPath);
        var folderName = Path.GetFileName(normalizedPath);
        var outputPath = GetAvailableOutputPath(
            Path.Combine(outputDirectory, $"{folderName}_compressed.zip"));

        Jobs.Add(new CompressionJob
        {
            InputPaths = [normalizedPath],
            OutputPath = outputPath
        });

        TotalCount = Jobs.Count;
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

    /// <summary>
    /// Ejecuta la compresión de todos los archivos en la cola.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCompress))]
    private async Task CompressAllAsync()
    {
        if (Jobs.Count == 0) return;

        IsProcessing = true;
        CompletedCount = 0;
        TotalCount = Jobs.Count;
        _cts = new CancellationTokenSource();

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
                    CompressionOptions.Default,
                    _cts.Token,
                    progress);

                Results.Add(result);
                CompletedCount = i + 1;
            }

            StatusMessage = _cts.Token.IsCancellationRequested
                ? "Operación cancelada."
                : $"Completado: {CompletedCount}/{TotalCount} archivos procesados.";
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

    private bool CanCompress() => Jobs.Count > 0 && !IsProcessing;

    /// <summary>
    /// Cancela la operación de compresión en curso.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _cts?.Cancel();
        StatusMessage = "Cancelando...";
    }

    private bool CanCancel() => IsProcessing;

    /// <summary>
    /// Limpia la lista de trabajos y resultados.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanClear))]
    private void Clear()
    {
        Jobs.Clear();
        Results.Clear();
        CompletedCount = 0;
        TotalCount = 0;
        OverallProgress = 0;
        StatusMessage = string.Empty;
    }

    private bool CanClear() => !IsProcessing && Jobs.Count > 0;

    private void OnIsProcessingChanged(bool value)
    {
        CompressAllCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }
}
