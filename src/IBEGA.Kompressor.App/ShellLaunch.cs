using IBEGA.Kompressor.Core.Services;

namespace IBEGA.Kompressor.App;

/// <summary>
/// Rutas recibidas al arrancar desde el menú contextual del Explorador.
/// </summary>
public static class ShellLaunch
{
    private static readonly ShellLaunchInbox Inbox = new();

    public static IReadOnlyList<string> TakeCompressTargets()
        => Inbox.Take(Environment.GetCommandLineArgs());
}
