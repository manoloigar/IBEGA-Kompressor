using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using IBEGA.Kompressor.App.ViewModels;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.App.Views;

/// <summary>
/// Main page - file selection and compression execution.
/// Code-behind is minimal: delegates all logic to MainViewModel.
/// </summary>
public sealed partial class MainPage : Page
{
    private readonly MainViewModel _viewModel;
    private readonly ISettingsService _settingsService;

    public MainPage()
    {
        InitializeComponent();

        _viewModel = App.GetService<MainViewModel>();
        _settingsService = App.GetService<ISettingsService>();

        // Bind ViewModel events to UI updates
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        FileListView.ItemsSource = _viewModel.Jobs;
    }

    private async void OnSelectFilesClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();

        // WinUI 3 requiere inicializar el picker con el HWND de la ventana
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow 
            ?? throw new InvalidOperationException("No se pudo obtener la ventana principal."));
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add("*");

        var files = await picker.PickMultipleFilesAsync();

        if (files == null || files.Count == 0) return;

        var outputDir = await GetOutputDirectoryAsync(hwnd);
        if (outputDir == null) return;

        _viewModel.AddFiles(files.Select(f => f.Path), outputDir);
        UpdateButtonStates();
    }

    private async void OnSelectFolderClick(object sender, RoutedEventArgs e)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow
            ?? throw new InvalidOperationException("No se pudo obtener la ventana principal."));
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
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow
            ?? throw new InvalidOperationException("No se pudo obtener la ventana principal."));

        var folderPicker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(folderPicker, hwnd);
        folderPicker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        folderPicker.FileTypeFilter.Add("*");

        var folder = await folderPicker.PickSingleFolderAsync();
        if (folder == null) return;

        _settingsService.OutputDirectory = folder.Path;
        await _settingsService.SaveAsync();
        _viewModel.StatusMessage = $"Destino configurado: {folder.Path}";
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

        _settingsService.OutputDirectory = folder.Path;
        await _settingsService.SaveAsync();
        return folder.Path;
    }

    private async void OnCompressClick(object sender, RoutedEventArgs e)
    {
        UpdateButtonStates();
        await _viewModel.CompressAllCommand.ExecuteAsync(null);
        UpdateButtonStates();

        // Mostrar resultado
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

        ResultInfoBar.Message = $"Tamaño Original: {FormatBytes(totalOriginal)} | Tamaño Final: {FormatBytes(totalCompressed)} | {resultText}: {percentage:0.##}%";
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _viewModel.CancelCommand.Execute(null);
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ClearCommand.Execute(null);
        ResultInfoBar.IsOpen = false;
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
            }
        });
    }

    private void UpdateButtonStates()
    {
        CompressButton.IsEnabled = _viewModel.Jobs.Count > 0 && !_viewModel.IsProcessing;
        CancelButton.IsEnabled = _viewModel.IsProcessing;
        ClearButton.IsEnabled = !_viewModel.IsProcessing && _viewModel.Jobs.Count > 0;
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
