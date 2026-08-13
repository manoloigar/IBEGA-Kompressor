using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;
using IBEGA.Kompressor.Core.Services.Interfaces;
using IBEGA.Kompressor.App.ViewModels;
using IBEGA.Kompressor.Infrastructure;

namespace IBEGA.Kompressor.App;

/// <summary>
/// Application entry point. Configures DI host and creates the main window.
/// </summary>
public partial class App : Application
{
    private readonly IHost _host;
    public static Window? MainWindow { get; private set; }

    public static IServiceProvider Services { get; private set; } = null!;

    public App()
    {
        InitializeComponent();

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                // Registrar todos los servicios de IBEGA Kompressor
                services.AddIBEGAKompressor();

                // Registrar las vistas y ViewModels locales
                services.AddTransient<ViewModels.MainViewModel>();
                services.AddTransient<Views.MainPage>();
            })
            .Build();

        Services = _host.Services;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            MainWindow = new MainWindow();
            MainWindow.Activate();

            // Inicializar servicios en background
            var settingsService = Services.GetRequiredService<ISettingsService>();
            _ = settingsService.LoadAsync();

            // Limpiar temporales huérfanos de sesiones anteriores
            var tempManager = Services.GetRequiredService<ITempFileManager>();
            tempManager.CleanupOrphans();
        }
        catch (Exception ex)
        {
            System.IO.File.WriteAllText(@"C:\Users\manol\IBEGA-Development\IBEGA Kompressor\startup_crash.log", ex.ToString());
        }
    }

    /// <summary>
    /// Resuelve un servicio del contenedor DI.
    /// </summary>
    public static T GetService<T>() where T : class
    {
        return Services.GetRequiredService<T>();
    }
}
