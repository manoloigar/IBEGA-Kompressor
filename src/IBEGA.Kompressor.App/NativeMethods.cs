using System.Runtime.InteropServices;

namespace IBEGA.Kompressor.App;

internal static class NativeMethods
{
    internal const uint MbIconError = 0x00000010;
    internal const uint MbIconWarning = 0x00000030;
    internal const int SwRestore = 9;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    internal static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
