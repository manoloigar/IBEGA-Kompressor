using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services;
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
    private readonly IGrokAdvisor _grokAdvisor;
    private CancellationTokenSource? _cts;
    private int _uiEpoch;
    private int _grokRequestId;
    private bool _applyingGrokProfile;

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
                if (!_applyingGrokProfile)
                {
                    Interlocked.Increment(ref _grokRequestId);
                }

                _settingsService.DefaultQuality = CompressionOptions.QualityFromPower(CurrentPower);
                _ = _settingsService.SaveAsync();
                OnPropertyChanged(nameof(PowerDescription));
                if (!IsProcessing)
                {
                    ApplySavingsEstimates();
                    if (Jobs.Count > 0 && !_applyingGrokProfile)
                    {
                        StatusMessage = BuildQueueStatus();
                    }
                }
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

    private string? _grokSavingsNote;
    public string? GrokSavingsNote
    {
        get => _grokSavingsNote;
        private set => SetProperty(ref _grokSavingsNote, value);
    }

    /// <summary>
    /// Hay clave y el usuario dejó activa la propuesta de potencia.
    /// Sin clave es false y la cola no llama a Grok.
    /// </summary>
    public bool ShowGrokAssist =>
        _grokAdvisor.IsConfigured && _settingsService.RecommendProfileWithGrok;

    public MainViewModel(
        ICompressionOrchestrator orchestrator,
        ISettingsService settingsService,
        IArchiveContainerService archiveService,
        IGrokAdvisor grokAdvisor)
    {
        _orchestrator = orchestrator;
        _settingsService = settingsService;
        _archiveService = archiveService;
        _grokAdvisor = grokAdvisor;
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
            QueueSingleFile(toCompress[0], outputDirectory);
        }

        FinishQueue();
    }

    /// <summary>
    /// Encola las rutas recibidas al arrancar (archivos sueltos y carpetas),
    /// cada una como su propio trabajo.
    /// </summary>
    public Task EnqueueShellPathsAsync(IReadOnlyList<string> paths)
    {
        var added = false;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (Directory.Exists(full))
            {
                var before = Jobs.Count;
                AddFolder(full, OutputDirectoryFor(full));
                added |= Jobs.Count > before;
                continue;
            }

            if (!File.Exists(full))
            {
                continue;
            }

            QueueSingleFile(full, OutputDirectoryFor(full));
            added = true;
        }

        if (added)
        {
            FinishQueue();
        }

        return Task.CompletedTask;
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

        FinishQueue();
    }

    private void QueueSingleFile(string filePath, string outputDirectory)
    {
        SetOutputDirectoryIfEmpty(outputDirectory);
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

    private string OutputDirectoryFor(string path)
    {
        if (!string.IsNullOrWhiteSpace(OutputDirectory))
        {
            return OutputDirectory;
        }

        var configured = _settingsService.OutputDirectory;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            OutputDirectory = configured;
            return configured;
        }

        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            return parent;
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    private void FinishQueue()
    {
        ApplySavingsEstimates();
        TotalCount = Jobs.Count;
        StatusMessage = BuildQueueStatus();
        CompressAllCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
        QueueGrokProfileAdvice();
    }

    private void QueueGrokProfileAdvice()
    {
        if (IsProcessing || Jobs.Count == 0 || !ShowGrokAssist)
        {
            return;
        }

        var requestId = Interlocked.Increment(ref _grokRequestId);
        var paths = Jobs.SelectMany(job => job.InputPaths).ToArray();
        var local = CurrentPower;
        var model = _settingsService.GrokModelId;
        _ = ApplyGrokProfileAsync(requestId, paths, local, model);
    }

    private async Task ApplyGrokProfileAsync(
        int requestId,
        string[] paths,
        CompressionPower local,
        string? model)
    {
        try
        {
            var stats = await Task.Run(() => GrokFileTypeDigest.Collect(paths)).ConfigureAwait(true);
            if (requestId != Volatile.Read(ref _grokRequestId) || IsProcessing)
            {
                return;
            }

            var advice = await _grokAdvisor.RecommendProfileAsync(
                stats,
                local,
                model,
                enabled: true).ConfigureAwait(true);

            if (requestId != Volatile.Read(ref _grokRequestId) || IsProcessing)
            {
                return;
            }

            if (advice.Status != GrokAdviceStatus.Applied)
            {
                if (advice.Status == GrokAdviceStatus.Fallback)
                {
                    StatusMessage = BuildQueueStatus() + " Grok no respondió; se mantiene la potencia local.";
                }

                return;
            }

            _applyingGrokProfile = true;
            try
            {
                var index = (int)advice.Power;
                if (PowerIndex != index)
                {
                    PowerIndex = index;
                }
            }
            finally
            {
                _applyingGrokProfile = false;
            }

            var reason = string.IsNullOrWhiteSpace(advice.Reason)
                ? "Perfil sugerido para este lote."
                : advice.Reason;
            StatusMessage = $"Grok sugiere {PowerLabel(advice.Power)}: {reason}";
        }
        catch (Exception)
        {
            if (requestId != Volatile.Read(ref _grokRequestId) || IsProcessing)
            {
                return;
            }

            StatusMessage = BuildQueueStatus() + " Grok no respondió; se mantiene la potencia local.";
        }
    }

    private void ApplySavingsEstimates()
    {
        foreach (var job in Jobs)
        {
            if (job.Status != CompressionJobStatus.Pending)
            {
                continue;
            }

            if (job.OriginalSizeBytes <= 0)
            {
                job.OriginalSizeBytes = SavingsEstimator.MeasureBytes(job.InputPaths);
            }

            job.EstimatedSavingsPercent = SavingsEstimator.EstimatePercent(job.InputPaths, CurrentPower);
        }
    }

    private string BuildQueueStatus()
    {
        var percent = SavingsEstimator.EstimatePercent(
            Jobs.SelectMany(job => job.InputPaths),
            CurrentPower);
        return $"{Jobs.Count} trabajo(s) en cola. Ahorro estimado ~{percent}%.";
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

    private string GetAvailableOutputPath(string outputPath)
    {
        return OutputPathAllocator.NextAvailable(
            outputPath,
            candidate => File.Exists(candidate)
                || Jobs.Any(job => string.Equals(job.OutputPath, candidate, StringComparison.OrdinalIgnoreCase)));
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
        GrokSavingsNote = null;
        Interlocked.Increment(ref _grokRequestId);
        _cts = new CancellationTokenSource();
        var ui = SynchronizationContext.Current;
        var previousNotifications = CompressionJob.NotificationContext;
        CompressionJob.NotificationContext = ui;

        var options = CompressionOptions.FromQuality(
            _settingsService.DefaultQuality,
            ProtectWithPassword ? Password : null);
        var runPower = CompressionOptions.PowerFromQuality(options.Quality);
        var jobs = Jobs.ToArray();
        var batchPairs = new List<(CompressionJob Job, CompressionResult Result)>(jobs.Length);
        var pairGate = new object();
        var degree = CompressionBatch.DegreeOfParallelism(Environment.ProcessorCount);
        var completed = 0;
        var epoch = Interlocked.Increment(ref _uiEpoch);

        try
        {
            StatusMessage = "Comprimiendo…";
            var batchResults = await CompressionBatch.RunAsync(
                jobs,
                async (job, token, progress) =>
                {
                    if (ui != null)
                    {
                        ui.Post(_ =>
                        {
                            if (epoch == Volatile.Read(ref _uiEpoch))
                            {
                                StatusMessage = $"Comprimiendo: {job.FileName}";
                            }
                        }, null);
                    }

                    var result = await _orchestrator.ProcessAsync(job, options, token, progress);
                    lock (pairGate)
                    {
                        batchPairs.Add((job, result));
                    }

                    job.CompressedSizeBytes = result.CompressedSizeBytes;
                    var done = Interlocked.Increment(ref completed);
                    if (ui != null)
                    {
                        ui.Post(_ => CompletedCount = Math.Max(CompletedCount, done), null);
                    }
                    else
                    {
                        CompletedCount = done;
                    }

                    return result;
                },
                _cts.Token,
                degree,
                new Progress<double>(value => OverallProgress = value));

            foreach (var result in batchResults)
            {
                Results.Add(result);
            }

            CompletedCount = Math.Max(CompletedCount, batchResults.Count);
            if (_cts.Token.IsCancellationRequested)
            {
                foreach (var job in jobs)
                {
                    if (job.Status is CompressionJobStatus.Pending
                        or CompressionJobStatus.Categorizing
                        or CompressionJobStatus.Compressing)
                    {
                        job.Status = CompressionJobStatus.Cancelled;
                        job.ErrorMessage = "Operación cancelada por el usuario.";
                    }
                }
            }

            var cancelled = _cts.Token.IsCancellationRequested;
            var successfulThisRun = batchPairs.Where(pair => pair.Result.Success).ToArray();
            string? grokNote = null;
            if (!cancelled
                && _settingsService.SummarizeSavingsWithGrok
                && _grokAdvisor.IsConfigured
                && successfulThisRun.Length > 0)
            {
                StatusMessage = "Resumiendo el ahorro con Grok…";
                grokNote = await TrySummarizeSavingsAsync(successfulThisRun, runPower).ConfigureAwait(true);
            }

            GrokSavingsNote = grokNote;
            Interlocked.Increment(ref _uiEpoch);
            StatusMessage = _cts.Token.IsCancellationRequested
                ? "Operación cancelada."
                : AppendGrokNote(BuildCompletionSummary(), grokNote);

            if (!_cts.Token.IsCancellationRequested
                && _settingsService.OpenOutputFolderWhenDone
                && Results.Any(r => r.Success))
            {
                OpenOutputFolder();
            }
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _uiEpoch);
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            CompressionJob.NotificationContext = previousNotifications;
            IsProcessing = false;
            OverallProgress = 1.0;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async Task<string?> TrySummarizeSavingsAsync(
        IReadOnlyList<(CompressionJob Job, CompressionResult Result)> successfulThisRun,
        CompressionPower runPower)
    {
        try
        {
            var facts = new GrokSavingsFacts
            {
                Power = runPower,
                OriginalBytes = successfulThisRun.Sum(pair => pair.Result.OriginalSizeBytes),
                CompressedBytes = successfulThisRun.Sum(pair => pair.Result.CompressedSizeBytes),
                FileTypes = await Task.Run(
                    () => GrokFileTypeDigest.Collect(
                        successfulThisRun.SelectMany(pair => pair.Job.InputPaths))).ConfigureAwait(true)
            };
            var advice = await _grokAdvisor.SummarizeSavingsAsync(
                facts,
                _settingsService.GrokModelId,
                enabled: true,
                _cts?.Token ?? CancellationToken.None).ConfigureAwait(true);
            return advice.Applied ? advice.Summary : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string AppendGrokNote(string summary, string? note)
        => string.IsNullOrWhiteSpace(note) ? summary : summary + " " + note;

    private static string PowerLabel(CompressionPower power) => power switch
    {
        CompressionPower.Fast => "Rápida",
        CompressionPower.Maximum => "Máxima",
        _ => "Equilibrada"
    };

    private string BuildCompletionSummary()
    {
        var success = Results.Count(r => r.Success);
        var skipped = Results.Count(r => r.WasSkipped);
        var original = Results.Where(r => r.Success).Sum(r => r.OriginalSizeBytes);
        var compressed = Results.Where(r => r.Success).Sum(r => r.CompressedSizeBytes);
        if (success == 0)
        {
            return skipped > 0
                ? $"Sin mejora: {skipped} archivo(s)."
                : "Sin archivos reducidos. Omitidos: 0.";
        }

        var saved = original - compressed;
        var percent = original > 0 ? (double)saved / original * 100 : 0;
        return $"Listo: {success} archivo(s). Ahorro real {percent:0.#}% ({FormatBytes(saved)}).";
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
        Interlocked.Increment(ref _grokRequestId);
        Jobs.Clear();
        Results.Clear();
        CompletedCount = 0;
        TotalCount = 0;
        OverallProgress = 0;
        GrokSavingsNote = null;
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
