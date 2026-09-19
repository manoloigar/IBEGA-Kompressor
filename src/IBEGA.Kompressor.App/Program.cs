using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace IBEGA.Kompressor.App;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        StartupLog.Write("Main enter " + AppContext.BaseDirectory);
        try
        {
            ComWrappersSupport.InitializeComWrappers();
            Application.Start(_ =>
            {
                var context = new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                StartupLog.Write("creating App");
                _ = new App();
            });
            StartupLog.Write("Application.Start returned");
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "Main");
            throw;
        }
    }
}
