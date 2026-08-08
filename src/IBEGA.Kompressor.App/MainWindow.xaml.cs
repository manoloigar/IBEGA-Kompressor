using Microsoft.UI.Xaml;

namespace IBEGA.Kompressor.App;

/// <summary>
/// Main application window.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Configurar título y tamaño
        Title = "IBEGA Kompressor";
        ExtendsContentIntoTitleBar = true;

        // Navegar a la página principal
        RootFrame.Navigate(typeof(Views.MainPage));
    }
}
