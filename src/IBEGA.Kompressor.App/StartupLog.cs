using System.IO;

namespace IBEGA.Kompressor.App;

internal static class StartupLog
{
    internal static void Write(string message)
    {
        var line = DateTime.Now.ToString("o") + " " + message + Environment.NewLine;
        TryWrite(Path.Combine(Path.GetTempPath(), "IBEGA-Kompressor-startup.log"), line);
        TryWrite(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "IBEGA-Kompressor",
                "startup.log"),
            line);
    }

    internal static void Write(Exception ex, string context)
    {
        Write(context + Environment.NewLine + ex);
    }

    private static void TryWrite(string path, string line)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.AppendAllText(path, line);
        }
        catch
        {
            // Logging must never take the process down.
        }
    }
}
