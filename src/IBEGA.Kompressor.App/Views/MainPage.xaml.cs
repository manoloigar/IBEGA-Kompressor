using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using IBEGA.Kompressor.App.ViewModels;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.App.Views;

/// <summary>
/// Pantalla única: soltar archivos, potencia, cifrado y cola.
/// </summary>
public sealed partial class MainPage : Page
{
    private readonly MainViewModel _viewModel;
    private readonly ISettingsService _settingsService;
    private readonly SemaphoreSlim _pendingGate = new(1, 1);

    public MainPage()
    {
        InitializeComponent();
        Wordmark.Source = App.LoadBrandImage("kompressor.png");

        _viewModel = App.GetService<MainViewModel>();
        _settingsService = App.GetService<ISettingsService>();
        DataContext = _viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        FileListView.ItemsSource = _viewModel.Jobs;
        PowerComboBox.SelectedIndex = _viewModel.PowerIndex;
        ProtectCheckBox.IsChecked = _viewModel.ProtectWithPassword;
        DestinationText.Text = _viewModel.OutputDirectoryDisplay;
        UpdateGrokCaption();
        UpdateEmptyState();
        App.ExternalFilesArrived += OnExternalFilesArrived;
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        PowerComboBox.SelectedIndex = _viewModel.PowerIndex;
        DestinationText.Text = _viewModel.OutputDirectoryDisplay;
        UpdateGrokCaption();
        UpdateButtonStates();
        _ = TryOpenPendingIbkAsync();
        _ = EnqueueShellLaunchAsync();
    }

    private async Task EnqueueShellLaunchAsync()
    {
        var targets = ShellLaunch.TakeCompressTargets();
        if (targets.Count == 0)
        {
            return;
        }

        await _viewModel.EnqueueShellPathsAsync(targets);
        UpdateButtonStates();
    }

    private void OnExternalFilesArrived()
    {
        _ = TryOpenPendingIbkAsync();
    }

    private async Task TryOpenPendingIbkAsync()
    {
        await _pendingGate.WaitAsync();
        try
        {
            var paths = App.TakePendingLaunchFiles();
            if (paths.Count == 0)
            {
                return;
            }

            var files = paths.Where(File.Exists).ToList();
            var folders = paths.Where(Directory.Exists).ToList();
            var archives = files.Where(IsIbk).ToList();
            var toCompress = files.Where(path => !IsIbk(path)).ToList();

            _viewModel.Password = ProtectPasswordBox.Password;
            foreach (var archive in archives)
            {
                await _viewModel.ExtractArchiveAsync(archive);
            }

            if (toCompress.Count == 0 && folders.Count == 0)
            {
                UpdateButtonStates();
                return;
            }

            var outputDir = await GetOutputDirectoryAsync(GetWindowHandle());
            if (outputDir == null)
            {
                ResultInfoBar.Severity = InfoBarSeverity.Warning;
                ResultInfoBar.Title = "Falta la carpeta de destino";
                ResultInfoBar.Message = "Elige dónde guardar para añadir los archivos recibidos.";
                ResultInfoBar.IsOpen = true;
                return;
            }

            if (toCompress.Count > 0)
            {
                await _viewModel.AddFilesAsync(toCompress, outputDir);
            }

            foreach (var folder in folders)
            {
                _viewModel.AddFolder(folder, outputDir);
            }

            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            ShowUserError(ex);
        }
        finally
        {
            _pendingGate.Release();
        }
    }

    private static bool IsIbk(string path)
        => path.EndsWith(".ibk", StringComparison.OrdinalIgnoreCase);

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        App.ExternalFilesArrived -= OnExternalFilesArrived;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        Unloaded -= OnUnloaded;
    }

    private void OnPowerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PowerComboBox.SelectedIndex >= 0)
        {
            _viewModel.PowerIndex = PowerComboBox.SelectedIndex;
        }
    }

    private void OnProtectChecked(object sender, RoutedEventArgs e)
    {
        _viewModel.ProtectWithPassword = true;
    }

    private void OnProtectUnchecked(object sender, RoutedEventArgs e)
    {
        _viewModel.ProtectWithPassword = false;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Soltar para comprimir o extraer .ibk";
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            var items = await e.DataView.GetStorageItemsAsync();
            if (items.Count == 0) return;

            var hwnd = GetWindowHandle();
            var outputDir = await GetOutputDirectoryAsync(hwnd);
            if (outputDir == null) return;

            var files = items.OfType<StorageFile>().Select(f => f.Path).ToList();
            var folders = items.OfType<StorageFolder>().Select(f => f.Path).ToList();

            if (files.Count > 0)
            {
                await _viewModel.AddFilesAsync(files, outputDir);
            }

            foreach (var folder in folders)
            {
                _viewModel.AddFolder(folder, outputDir);
            }

            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            ShowUserError(ex);
        }
    }

    private async void OnSelectFilesClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        var hwnd = GetWindowHandle();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add("*");

        var files = await picker.PickMultipleFilesAsync();
        if (files == null || files.Count == 0) return;

        var outputDir = await GetOutputDirectoryAsync(hwnd);
        if (outputDir == null) return;

        await _viewModel.AddFilesAsync(files.Select(f => f.Path), outputDir);
        UpdateButtonStates();
    }

    private async void OnSelectFolderClick(object sender, RoutedEventArgs e)
    {
        var hwnd = GetWindowHandle();
        var picker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add("*");

        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;

        var outputDir = await GetOutputDirectoryAsync(hwnd);
        if (outputDir == null) return;

        _viewModel.AddFolder(folder.Path, outputDir);
        UpdateButtonStates();
    }

    private async void OnSelectOutputClick(object sender, RoutedEventArgs e)
    {
        var hwnd = GetWindowHandle();
        var folderPicker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(folderPicker, hwnd);
        folderPicker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        folderPicker.FileTypeFilter.Add("*");

        var folder = await folderPicker.PickSingleFolderAsync();
        if (folder == null) return;

        _viewModel.SetOutputDirectory(folder.Path);
    }

    private async Task<string?> GetOutputDirectoryAsync(nint hwnd)
    {
        var outputDir = _settingsService.OutputDirectory;
        if (!string.IsNullOrEmpty(outputDir)) return outputDir;

        var folderPicker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(folderPicker, hwnd);
        folderPicker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        folderPicker.FileTypeFilter.Add("*");

        var folder = await folderPicker.PickSingleFolderAsync();
        if (folder == null) return null;

        _viewModel.SetOutputDirectory(folder.Path);
        return folder.Path;
    }

    private static nint GetWindowHandle()
    {
        return WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow
            ?? throw new InvalidOperationException("No se pudo obtener la ventana principal."));
    }

    private async void OnExtractClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            var hwnd = GetWindowHandle();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add(".ibk");
            picker.FileTypeFilter.Add("*");

            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            _viewModel.Password = ProtectPasswordBox.Password;
            await _viewModel.ExtractArchiveAsync(file.Path);
        }
        catch (Exception ex)
        {
            ShowUserError(ex);
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        _viewModel.OpenOutputFolder();
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        _viewModel.Password = ProtectPasswordBox.Password;
    }

    private async void OnCompressClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await CompressClickedAsync();
        }
        catch (Exception ex)
        {
            ShowUserError(ex);
        }
    }

    private async Task CompressClickedAsync()
    {
        UpdateButtonStates();
        await _viewModel.CompressAllCommand.ExecuteAsync(null);
        UpdateButtonStates();

        var successCount = _viewModel.Results.Count(r => r.Success);
        var skippedCount = _viewModel.Results.Count(r => r.WasSkipped);
        var failedCount = _viewModel.Results.Count - successCount - skippedCount;
        ResultInfoBar.IsOpen = true;
        ResultInfoBar.Severity = failedCount == 0
            ? InfoBarSeverity.Success
            : InfoBarSeverity.Warning;
        ResultInfoBar.Title = skippedCount > 0
            ? $"Comprimidos: {successCount} | Sin mejora: {skippedCount} | Errores: {failedCount}"
            : $"Procesados: {successCount}/{_viewModel.Results.Count}";

        var totalOriginal = _viewModel.Results.Where(r => r.Success).Sum(r => r.OriginalSizeBytes);
        var totalCompressed = _viewModel.Results.Where(r => r.Success).Sum(r => r.CompressedSizeBytes);
        var difference = totalOriginal - totalCompressed;
        var percentage = totalOriginal > 0 ? ((double)Math.Abs(difference) / totalOriginal) * 100 : 0;
        var resultText = difference >= 0 ? "Ahorro" : "Incremento";

        ResultInfoBar.Message = $"Original: {FormatBytes(totalOriginal)} → Final: {FormatBytes(totalCompressed)} · {resultText}: {percentage:0.##}%";
        if (!string.IsNullOrWhiteSpace(_viewModel.GrokSavingsNote))
        {
            ResultInfoBar.Message += " " + _viewModel.GrokSavingsNote;
        }
    }

    private void ShowUserError(Exception ex)
    {
        StartupLog.Write(ex, "MainPage");
        ResultInfoBar.Severity = InfoBarSeverity.Error;
        ResultInfoBar.Title = "No se pudo completar la operación";
        ResultInfoBar.Message = ex.Message;
        ResultInfoBar.IsOpen = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _viewModel.CancelCommand.Execute(null);
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ClearCommand.Execute(null);
        ResultInfoBar.IsOpen = false;
        ProtectPasswordBox.Password = string.Empty;
        UpdateButtonStates();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.OverallProgress):
                    OverallProgressBar.Value = _viewModel.OverallProgress;
                    break;
                case nameof(MainViewModel.StatusMessage):
                    StatusText.Text = _viewModel.StatusMessage;
                    break;
                case nameof(MainViewModel.CompletedCount):
                case nameof(MainViewModel.TotalCount):
                    CountText.Text = $"{_viewModel.CompletedCount}/{_viewModel.TotalCount}";
                    break;
                case nameof(MainViewModel.IsProcessing):
                    UpdateButtonStates();
                    break;
                case nameof(MainViewModel.OutputDirectoryDisplay):
                    DestinationText.Text = _viewModel.OutputDirectoryDisplay;
                    break;
                case nameof(MainViewModel.PowerIndex):
                    if (PowerComboBox.SelectedIndex != _viewModel.PowerIndex)
                    {
                        PowerComboBox.SelectedIndex = _viewModel.PowerIndex;
                    }

                    break;
            }
        });
    }

    private void UpdateButtonStates()
    {
        CompressButton.IsEnabled = _viewModel.Jobs.Count > 0 && !_viewModel.IsProcessing;
        CancelButton.IsEnabled = _viewModel.IsProcessing;
        ClearButton.IsEnabled = !_viewModel.IsProcessing && _viewModel.Jobs.Count > 0;
        SelectFilesButton.IsEnabled = !_viewModel.IsProcessing;
        SelectFolderButton.IsEnabled = !_viewModel.IsProcessing;
        ExtractButton.IsEnabled = !_viewModel.IsProcessing;
        OpenFolderButton.IsEnabled = !_viewModel.IsProcessing;
        ProtectCheckBox.IsEnabled = !_viewModel.IsProcessing;
        PowerComboBox.IsEnabled = !_viewModel.IsProcessing;
        UpdateEmptyState();
    }

    private void UpdateGrokCaption()
    {
        GrokCaption.Visibility = _viewModel.ShowGrokAssist ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateEmptyState()
    {
        var hasJobs = _viewModel.Jobs.Count > 0;
        EmptyStatePanel.Visibility = hasJobs ? Visibility.Collapsed : Visibility.Visible;
        FileListView.Visibility = hasJobs ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatBytes(long bytes)
    {
        string[] suffixes = ["B", "KB", "MB", "GB"];
        var order = 0;
        double size = bytes;

        while (size >= 1024 && order < suffixes.Length - 1)
        {
            order++;
            size /= 1024;
        }

        return $"{size:0.##} {suffixes[order]}";
    }
}
