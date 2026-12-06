using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using IBEGA.Kompressor.App.ViewModels;

namespace IBEGA.Kompressor.App.Views;

public sealed partial class SettingsPage : Page
{
    private readonly SettingsViewModel _viewModel;
    private bool _suppressEvents;

    public SettingsPage()
    {
        InitializeComponent();
        _viewModel = App.GetService<SettingsViewModel>();
        DataContext = _viewModel;
        _viewModel.ReloadFromSettings();
        _suppressEvents = true;
        PowerComboBox.SelectedIndex = _viewModel.PowerIndex;
        OpenFolderToggle.IsOn = _viewModel.OpenOutputFolderWhenDone;
        DestinationText.Text = _viewModel.OutputDirectoryDisplay;
        BindGrokControls();
        _suppressEvents = false;
    }

    private async void OnChangeDestinationClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow
            ?? throw new InvalidOperationException("No se pudo obtener la ventana principal."));
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeFilter.Add("*");

        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;

        _viewModel.SetOutputDirectory(folder.Path);
        DestinationText.Text = _viewModel.OutputDirectoryDisplay;
    }

    private void OnPowerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || PowerComboBox.SelectedIndex < 0)
        {
            return;
        }

        _viewModel.PowerIndex = PowerComboBox.SelectedIndex;
    }

    private void OnOpenFolderToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        _viewModel.OpenOutputFolderWhenDone = OpenFolderToggle.IsOn;
    }

    private void OnGrokModelChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        _viewModel.GrokModelId = GrokModelBox.Text;
    }

    private void OnGrokProfileToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        _viewModel.RecommendProfileWithGrok = GrokProfileToggle.IsOn;
    }

    private void OnGrokSummaryToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        _viewModel.SummarizeSavingsWithGrok = GrokSummaryToggle.IsOn;
    }

    private void OnSaveGrokKeyClick(object sender, RoutedEventArgs e)
    {
        var key = GrokKeyBox.Password;
        if (!_viewModel.TrySaveGrokApiKey(key))
        {
            return;
        }

        GrokKeyBox.Password = string.Empty;
        BindGrokControls();
    }

    private void OnClearGrokKeyClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ClearStoredGrokApiKey();
        GrokKeyBox.Password = string.Empty;
        BindGrokControls();
    }

    private void BindGrokControls()
    {
        var enabled = _viewModel.GrokControlsEnabled;
        GrokHintText.Text = _viewModel.GrokHint;
        GrokModelBox.Text = _viewModel.GrokModelId;
        GrokModelBox.IsEnabled = enabled;
        GrokProfileToggle.IsEnabled = enabled;
        GrokProfileToggle.IsOn = _viewModel.RecommendProfileWithGrok;
        GrokSummaryToggle.IsEnabled = enabled;
        GrokSummaryToggle.IsOn = _viewModel.SummarizeSavingsWithGrok;
        ClearGrokKeyButton.IsEnabled = _viewModel.HasStoredGrokKey;
    }
}
