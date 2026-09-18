using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IBEGA.Kompressor.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Title = "IBEGA Kompressor";
        ExtendsContentIntoTitleBar = true;
    }

    private void OnNavigationLoaded(object sender, RoutedEventArgs e)
    {
        RootNav.SelectedItem = RootNav.MenuItems[0];
        RootFrame.Navigate(typeof(Views.MainPage));
    }

    private void OnNavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        var tag = args.InvokedItemContainer?.Tag as string;
        if (string.Equals(tag, "settings", StringComparison.Ordinal))
        {
            if (RootFrame.CurrentSourcePageType != typeof(Views.SettingsPage))
            {
                RootFrame.Navigate(typeof(Views.SettingsPage));
            }

            return;
        }

        if (RootFrame.CurrentSourcePageType != typeof(Views.MainPage))
        {
            RootFrame.Navigate(typeof(Views.MainPage));
        }
    }
}
