using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using IBEGA.Kompressor.Core.Services;

namespace IBEGA.Kompressor.App;

/// <summary>
/// Una sola ventana. La segunda instancia le pasa sus archivos a la primera y se cierra.
/// </summary>
internal static class SingleInstance
{
    private const string AppUserModelId = "IBEGA.Development.IBEGA.Kompressor";
    private const string InstanceKey = "IBEGA.Kompressor";

    private static AppInstance? _instance;

    internal static bool RedirectSecondaryInstance()
    {
        try
        {
            var hr = NativeMethods.SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
            if (hr != 0)
            {
                StartupLog.Write("AUMID hresult " + hr);
            }
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "AUMID");
        }

        AppInstance keyInstance;
        try
        {
            keyInstance = AppInstance.FindOrRegisterForKey(InstanceKey);
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "FindOrRegisterForKey");
            return false;
        }

        if (keyInstance.IsCurrent)
        {
            _instance = keyInstance;
            _instance.Activated += OnActivated;
            StartupLog.Write("primary instance");
            return false;
        }

        try
        {
            var files = CurrentProcessFiles();
            InstanceFileHandoff.Send(files);
            var args = AppInstance.GetCurrent().GetActivatedEventArgs();
            keyInstance.RedirectActivationToAsync(args).AsTask().Wait();
            StartupLog.Write("redirected " + files.Count + " path(s)");
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "RedirectActivationToAsync");
            try
            {
                UserNotice.Show(
                    "IBEGA Kompressor ya está abierto, pero no se pudieron enviar los archivos a esa ventana.\n\n"
                    + ex.Message,
                    NoticeKind.Warning);
            }
            catch (Exception noticeEx)
            {
                StartupLog.Write(noticeEx, "redirect notice");
            }
        }

        return true;
    }

    internal static IReadOnlyList<string> CurrentProcessFiles()
    {
        var files = new List<string>();
        foreach (var arg in Environment.GetCommandLineArgs().Skip(1))
        {
            if (string.IsNullOrWhiteSpace(arg) || arg.StartsWith('-'))
            {
                continue;
            }

            if (!TryNormalizeExistingPath(arg, out var full))
            {
                continue;
            }

            files.Add(full);
        }

        return files;
    }

    internal static bool TryNormalizeExistingPath(string path, out string fullPath)
    {
        fullPath = string.Empty;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        return File.Exists(fullPath) || Directory.Exists(fullPath);
    }

    private static void OnActivated(object? sender, AppActivationArguments args)
    {
        try
        {
            var files = new List<string>();
            files.AddRange(FromActivation(args));
            files.AddRange(InstanceFileHandoff.ReceiveAll());
            App.DeliverExternalFiles(files);
            App.BringMainWindowToFront();
        }
        catch (Exception ex)
        {
            StartupLog.Write(ex, "AppInstance.Activated");
        }
    }

    private static IReadOnlyList<string> FromActivation(AppActivationArguments args)
    {
        var files = new List<string>();
        switch (args.Kind)
        {
            case ExtendedActivationKind.File when args.Data is IFileActivatedEventArgs fileArgs:
                foreach (var item in fileArgs.Files)
                {
                    if (item is StorageFile file && !string.IsNullOrWhiteSpace(file.Path))
                    {
                        files.Add(file.Path);
                    }
                }

                break;
            case ExtendedActivationKind.Launch
                when args.Data is global::Windows.ApplicationModel.Activation.LaunchActivatedEventArgs launch:
                files.AddRange(CommandLineFiles.Parse(launch.Arguments));
                break;
            case ExtendedActivationKind.CommandLineLaunch when args.Data is CommandLineActivatedEventArgs command:
                files.AddRange(CommandLineFiles.Parse(command.Operation?.Arguments));
                break;
        }

        return files;
    }
}
