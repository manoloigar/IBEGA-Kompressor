using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using IBEGA.Kompressor.Core.Exceptions;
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
    private static readonly object PendingGate = new();
    private static readonly List<string> PendingFiles = [];

    private readonly IHost _host;

    public static Window? MainWindow { get; private set; }

    public static IServiceProvider Services { get; private set; } = null!;

    public static event Action? ExternalFilesArrived;

    public static string? PendingIbkPath
    {
        get
        {
            lock (PendingGate)
            {
                return PendingFiles.FirstOrDefault(IsIbkPath);
            }
        }
    }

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
            DeliverExternalFiles(SingleInstance.CurrentProcessFiles());
            DeliverExternalFiles(InstanceFileHandoff.ReceiveAll());

            var settingsService = Services.GetRequiredService<ISettingsService>();
            await settingsService.LoadAsync();
            var settingsWarning = settingsService.LoadWarning;

            var tempManager = Services.GetRequiredService<ITempFileManager>();
            tempManager.CleanupOrphans();
            StartupLog.Write("settings ready");

            StartupLog.Write("creating MainWindow");
            MainWindow = new MainWindow();
            MainWindow.Activate();
            StartupLog.Write("MainWindow activated");
            TryApplyIbegaBrand();

            if (!string.IsNullOrEmpty(settingsWarning))
            {
                StartupLog.Write(settingsWarning);
                UserNotice.Show(settingsWarning, NoticeKind.Warning);
            }
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "OnLaunched");
            WriteStartupCrashLog(ex);
            try
            {
                UserNotice.Show(
                    "IBEGA Kompressor no pudo iniciar y se va a cerrar.\n\n"
                    + ex.Message
                    + "\n\nDetalle: "
                    + StartupCrashLogPath(),
                    NoticeKind.Error);
            }
            catch (Exception noticeEx)
            {
                StartupLog.Write(noticeEx, "OnLaunched notice");
            }

            ShutdownAfterLaunchFailure();
        }
    }

    public static string? TakePendingIbkPath()
    {
        lock (PendingGate)
        {
            var index = PendingFiles.FindIndex(IsIbkPath);
            if (index < 0)
            {
                return null;
            }

            var path = PendingFiles[index];
            PendingFiles.RemoveAt(index);
            return path;
        }
    }

    public static IReadOnlyList<string> TakePendingLaunchFiles()
    {
        lock (PendingGate)
        {
            if (PendingFiles.Count == 0)
            {
                return [];
            }

            var copy = PendingFiles.ToArray();
            PendingFiles.Clear();
            return copy;
        }
    }

    public static void DeliverExternalFiles(IEnumerable<string> paths)
    {
        var added = false;
        lock (PendingGate)
        {
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !SingleInstance.TryNormalizeExistingPath(path, out var full))
                {
                    continue;
                }

                if (PendingFiles.Contains(full, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                PendingFiles.Add(full);
                added = true;
                StartupLog.Write("queued " + full);
            }
        }

        if (added)
        {
            RaiseExternalFiles();
        }
    }

    public static void BringMainWindowToFront()
    {
        var window = MainWindow;
        if (window is null)
        {
            return;
        }

        void Activate()
        {
            try
            {
                window.Activate();
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                NativeMethods.ShowWindow(hwnd, NativeMethods.SwRestore);
                NativeMethods.SetForegroundWindow(hwnd);
            }
            catch (Exception ex)
            {
                StartupLog.Write(ex, "foreground");
            }
        }

        var queue = window.DispatcherQueue;
        if (queue.HasThreadAccess)
        {
            Activate();
            return;
        }

        queue.TryEnqueue(Activate);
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

    private static void RaiseExternalFiles()
    {
        void Raise()
        {
            try
            {
                ExternalFilesArrived?.Invoke();
            }
            catch (Exception ex)
            {
                StartupLog.Write(ex, "ExternalFilesArrived");
            }
        }

        var window = MainWindow;
        if (window is null)
        {
            Raise();
            return;
        }

        var queue = window.DispatcherQueue;
        if (queue.HasThreadAccess)
        {
            Raise();
            return;
        }

        queue.TryEnqueue(Raise);
    }

    private static bool IsIbkPath(string path)
        => path.EndsWith(".ibk", StringComparison.OrdinalIgnoreCase);

    private void ShutdownAfterLaunchFailure()
    {
        Environment.ExitCode = 1;
        StartupLog.Write("OnLaunched failed; closing");
        try
        {
            MainWindow?.Close();
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "close after launch failure");
        }

        try
        {
            Exit();
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "Application.Exit");
        }

        // Si Exit() no llega a vaciar la cola de mensajes, el proceso no puede quedarse sin ventana.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            Environment.Exit(Environment.ExitCode == 0 ? 1 : Environment.ExitCode);
        });
    }

    private static string StartupCrashLogPath()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IBEGA-Kompressor",
            "startup_crash.log");

    private static void WriteStartupCrashLog(Exception ex)
    {
        try
        {
            var path = StartupCrashLogPath();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, ex.ToString());
        }
        catch
        {
            // Last-resort: do not rethrow from the crash logger.
        }
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        var exception = e.Exception;
        StartupLog.Write(exception, "UnhandledException " + e.Message);
        WriteStartupCrashLog(exception);

        var recoverable = ExceptionRecovery.IsRecoverable(exception);
        try
        {
            var text = recoverable
                ? "Algo falló, pero se puede seguir usando la aplicación.\n\n" + exception.Message
                : "Error irrecuperable. IBEGA Kompressor se va a cerrar.\n\n" + exception.Message;
            UserNotice.Show(text, recoverable ? NoticeKind.Warning : NoticeKind.Error);
        }
        catch (Exception noticeEx)
        {
            StartupLog.Write(noticeEx, "UnhandledException notice");
        }

        e.Handled = recoverable;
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
