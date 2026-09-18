using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;
using IBEGA.Kompressor.Core.Services.Interfaces;
using IBEGA.Kompressor.App.ViewModels;
using IBEGA.Kompressor.Infrastructure;
using System.IO;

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
                services.AddSingleton<MainViewModel>();
                services.AddSingleton<SettingsViewModel>();
                services.AddTransient<Views.MainPage>();
                services.AddTransient<Views.SettingsPage>();
            })
            .Build();

        Services = _host.Services;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var settingsService = Services.GetRequiredService<ISettingsService>();
            await settingsService.LoadAsync();

            var tempManager = Services.GetRequiredService<ITempFileManager>();
            tempManager.CleanupOrphans();

            MainWindow = new MainWindow();
            MainWindow.Activate();
        }
        catch (Exception ex)
        {
            try
            {
                var logDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "IBEGA-Kompressor");
                Directory.CreateDirectory(logDir);
                File.WriteAllText(Path.Combine(logDir, "startup_crash.log"), ex.ToString());
            }
            catch
            {
                // Last-resort: do not rethrow from the crash logger.
            }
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
