namespace IBEGA.Kompressor.App;

internal enum NoticeKind
{
    Warning,
    Error
}

/// <summary>
/// Aviso modal que no depende de que la ventana WinUI exista.
/// </summary>
internal static class UserNotice
{
    internal static void Show(string message, NoticeKind kind)
    {
        var text = string.IsNullOrWhiteSpace(message) ? "Error inesperado." : message;
        var icon = kind == NoticeKind.Error ? NativeMethods.MbIconError : NativeMethods.MbIconWarning;
        var caption = kind == NoticeKind.Error ? "IBEGA Kompressor — error" : "IBEGA Kompressor";
        _ = NativeMethods.MessageBoxW(0, text, caption, icon);
    }
}
