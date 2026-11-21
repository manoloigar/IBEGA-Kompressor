using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace IBEGA.Kompressor.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        StartupLog.Write("MainWindow ctor");
        InitializeComponent();
        StartupLog.Write("MainWindow InitializeComponent");
        var versionLabel = AssemblyVersionLabel();
        Title = $"IBEGA Kompressor {versionLabel}";
        VersionText.Text = versionLabel;
        TrySetWindowIcon();
        Activated += OnWindowActivated;
        TitleLogo.IsHitTestVisible = false;
        FooterLogo.IsHitTestVisible = false;
        RootFrame.Loaded += OnRootFrameLoaded;
        StartupLog.Write("MainWindow ctor done");
    }

    private static string AssemblyVersionLabel()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version;
        return version is null
            ? "0.0.0"
            : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    private void TrySetWindowIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "window icon");
        }
    }

    private void OnRootFrameLoaded(object sender, RoutedEventArgs e)
    {
        RootFrame.Loaded -= OnRootFrameLoaded;
        if (RootFrame.Content is null)
        {
            RootFrame.Navigate(typeof(Views.MainPage));
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs e)
    {
        Activated -= OnWindowActivated;
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            ApplyIbegaTitleBar();
            TryLoadBrandMarks();
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "title bar");
        }
    }

    private void TryLoadBrandMarks()
    {
        try
        {
            TitleLogo.Source = App.LoadBrandImage("ibega_stacked.png");
            FooterLogo.Source = App.LoadBrandImage("ibega_lockup.png");
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "brand marks");
        }
    }

    private void ApplyIbegaTitleBar()
    {
        var titleBar = AppWindow?.TitleBar;
        if (titleBar is null)
        {
            return;
        }

        var black = Color.FromArgb(255, 0, 0, 0);
        var white = Color.FromArgb(255, 255, 255, 255);
        var red = Color.FromArgb(255, 0xD0, 0x10, 0x10);
        var redDark = Color.FromArgb(255, 0xA0, 0x0C, 0x0C);
        var muted = Color.FromArgb(255, 0xB3, 0xB3, 0xB3);

        titleBar.ForegroundColor = white;
        titleBar.BackgroundColor = black;
        titleBar.ButtonBackgroundColor = black;
        titleBar.ButtonForegroundColor = white;
        titleBar.ButtonHoverBackgroundColor = red;
        titleBar.ButtonHoverForegroundColor = white;
        titleBar.ButtonPressedBackgroundColor = redDark;
        titleBar.ButtonPressedForegroundColor = white;
        titleBar.ButtonInactiveBackgroundColor = black;
        titleBar.ButtonInactiveForegroundColor = muted;
        titleBar.InactiveBackgroundColor = black;
        titleBar.InactiveForegroundColor = muted;
    }

    private void OnCompressNavClick(object sender, RoutedEventArgs e)
    {
        if (RootFrame.CurrentSourcePageType != typeof(Views.MainPage))
        {
            RootFrame.Navigate(typeof(Views.MainPage));
        }
    }

    private void OnSettingsNavClick(object sender, RoutedEventArgs e)
    {
        if (RootFrame.CurrentSourcePageType != typeof(Views.SettingsPage))
        {
            RootFrame.Navigate(typeof(Views.SettingsPage));
        }
    }
}
