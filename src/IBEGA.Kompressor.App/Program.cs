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
        StartupLog.Write("apt=" + Thread.CurrentThread.GetApartmentState()
            + " x64=" + Environment.Is64BitProcess
            + " host=" + Environment.ProcessPath);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            StartupLog.Write(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()),
                "AppDomain.UnhandledException");
        };
        try
        {
            StartupLog.Write("InitializeComWrappers");
            ComWrappersSupport.InitializeComWrappers();
            StartupLog.Write("Application.Start");
            Application.Start(p =>
            {
                try
                {
                    StartupLog.Write("callback enter");
                    var context = new DispatcherQueueSynchronizationContext(
                        DispatcherQueue.GetForCurrentThread());
                    SynchronizationContext.SetSynchronizationContext(context);
                    StartupLog.Write("creating App");
                    _ = new App();
                    StartupLog.Write("App constructed");
                }
                catch (Exception ex)
                {
                    StartupLog.Write(ex, "Application.Start callback");
                    throw;
                }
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
