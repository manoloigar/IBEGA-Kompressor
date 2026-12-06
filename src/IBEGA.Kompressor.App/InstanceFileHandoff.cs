using System.Text.Json;

namespace IBEGA.Kompressor.App;

/// <summary>
/// La redirección de AppInstance no lleva una lista de rutas propia.
/// La instancia nueva deja los archivos aquí y la principal los recoge al activarse.
/// </summary>
internal static class InstanceFileHandoff
{
    private static readonly object Gate = new();

    private static string Inbox => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "IBEGA-Kompressor",
        "instance-inbox");

    internal static void Send(IReadOnlyList<string> files)
    {
        if (files.Count == 0)
        {
            return;
        }

        lock (Gate)
        {
            Directory.CreateDirectory(Inbox);
            var destination = Path.Combine(Inbox, Guid.NewGuid().ToString("N") + ".json");
            var temporary = destination + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(files));
            File.Move(temporary, destination, overwrite: true);
        }
    }

    internal static IReadOnlyList<string> ReceiveAll()
    {
        lock (Gate)
        {
            if (!Directory.Exists(Inbox))
            {
                return [];
            }

            var files = new List<string>();
            foreach (var path in Directory.EnumerateFiles(Inbox, "*.json"))
            {
                try
                {
                    var received = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path));
                    if (received is not null)
                    {
                        files.AddRange(received.Where(static item => !string.IsNullOrWhiteSpace(item))!);
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                {
                    StartupLog.Write(ex, "instance inbox " + path);
                }
                finally
                {
                    try
                    {
                        File.Delete(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        StartupLog.Write(ex, "instance inbox delete " + path);
                    }
                }
            }

            return files;
        }
    }
}
