using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using IBEGA.Kompressor.Core.Services.Interfaces;
using IBEGA.Kompressor.App.ViewModels;
using IBEGA.Kompressor.Infrastructure;
using System.IO;
using Windows.UI;

namespace IBEGA.Kompressor.App;

/// <summary>
/// Application entry point. Configures DI host and creates the main window.
/// </summary>
public partial class App : Application
{
    private readonly IHost _host;
    public static Window? MainWindow { get; private set; }

    public static IServiceProvider Services { get; private set; } = null!;

    public static string? PendingIbkPath { get; private set; }

    public App()
    {
        StartupLog.Write("App constructor");
        try
        {
            InitializeComponent();
            UnhandledException += OnAppUnhandledException;

            _host = Host.CreateDefaultBuilder()
                .ConfigureServices((_, services) =>
                {
                    services.AddIBEGAKompressor();
                    services.AddSingleton<MainViewModel>();
                    services.AddSingleton<SettingsViewModel>();
                    services.AddTransient<Views.MainPage>();
                    services.AddTransient<Views.SettingsPage>();
                })
                .Build();

            Services = _host.Services;
            StartupLog.Write("App constructor done");
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "App constructor");
            throw;
        }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        StartupLog.Write("OnLaunched");
        try
        {
            CaptureLaunchIbk();
            var settingsService = Services.GetRequiredService<ISettingsService>();
            await settingsService.LoadAsync();

            var tempManager = Services.GetRequiredService<ITempFileManager>();
            tempManager.CleanupOrphans();
            StartupLog.Write("settings ready");

            StartupLog.Write("creating MainWindow");
            MainWindow = new MainWindow();
            MainWindow.Activate();
            StartupLog.Write("MainWindow activated");
            TryApplyIbegaBrand();
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "OnLaunched");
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

    public static string? TakePendingIbkPath()
    {
        var path = PendingIbkPath;
        PendingIbkPath = null;
        return path;
    }

    private static void CaptureLaunchIbk()
    {
        foreach (var arg in Environment.GetCommandLineArgs().Skip(1))
        {
            if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                continue;
            }

            if (File.Exists(arg) && arg.EndsWith(".ibk", StringComparison.OrdinalIgnoreCase))
            {
                PendingIbkPath = Path.GetFullPath(arg);
                StartupLog.Write("launch ibk " + PendingIbkPath);
                return;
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

    public static BitmapImage LoadBrandImage(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
        if (!File.Exists(path))
        {
            StartupLog.Write("missing brand asset: " + path);
            return new BitmapImage();
        }

        return new BitmapImage(new Uri(Path.GetFullPath(path), UriKind.Absolute));
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        StartupLog.Write(e.Exception, "UnhandledException " + e.Message);
        e.Handled = true;
    }

    private void TryApplyIbegaBrand()
    {
        try
        {
            ApplyIbegaBrand();
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "ApplyIbegaBrand");
        }
    }

    private void ApplyIbegaBrand()
    {
        var red = Color.FromArgb(255, 0xD0, 0x10, 0x10);
        var black = Color.FromArgb(255, 0, 0, 0);
        var redHover = Color.FromArgb(255, 0xE0, 0x3A, 0x3A);
        var redDark = Color.FromArgb(255, 0xA0, 0x0C, 0x0C);

        Resources["SystemAccentColor"] = red;
        Resources["SystemAccentColorLight1"] = redHover;
        Resources["SystemAccentColorLight2"] = redHover;
        Resources["SystemAccentColorLight3"] = redHover;
        Resources["SystemAccentColorDark1"] = redDark;
        Resources["SystemAccentColorDark2"] = redDark;
        Resources["SystemAccentColorDark3"] = redDark;
        Resources["AccentFillColorDefaultBrush"] = new SolidColorBrush(red);
        Resources["AccentFillColorSecondaryBrush"] = new SolidColorBrush(redHover);
        Resources["AccentFillColorTertiaryBrush"] = new SolidColorBrush(redDark);
        Resources["ApplicationPageBackgroundThemeBrush"] = new SolidColorBrush(black);
        Resources["SolidBackgroundFillColorBaseBrush"] = new SolidColorBrush(black);
        Resources["LayerFillColorDefaultBrush"] = new SolidColorBrush(black);
        Resources["NavigationViewDefaultPaneBackground"] = new SolidColorBrush(black);
        Resources["NavigationViewExpandedPaneBackground"] = new SolidColorBrush(black);
        Resources["NavigationViewContentBackground"] = new SolidColorBrush(black);
    }
}
