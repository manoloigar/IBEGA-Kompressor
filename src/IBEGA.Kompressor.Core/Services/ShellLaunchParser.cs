namespace IBEGA.Kompressor.Core.Services;

/// <summary>
/// Interpreta la línea de comandos del verbo del Explorador
/// "Comprimir con Kompressor". El primer argumento es el ejecutable,
/// salvo que ya sea un modificador <c>--compress</c>.
/// </summary>
public static class ShellLaunchParser
{
    public const string CompressFlag = "--compress";
    public const string CompressPrefix = "--compress:";

    public static IReadOnlyList<string> ParseCompressTargets(IReadOnlyList<string> commandLineArgs)
    {
        if (commandLineArgs.Count == 0)
        {
            return [];
        }

        var targets = new List<string>();
        var start = IsCompressArgument(commandLineArgs[0]) ? 0 : 1;
        for (var i = start; i < commandLineArgs.Count; i++)
        {
            var arg = commandLineArgs[i];
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }

            if (arg.Equals(CompressFlag, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < commandLineArgs.Count)
                {
                    Add(targets, commandLineArgs[++i]);
                }

                continue;
            }

            if (arg.StartsWith(CompressPrefix, StringComparison.OrdinalIgnoreCase))
            {
                Add(targets, arg[CompressPrefix.Length..]);
            }
        }

        return targets;
    }

    private static bool IsCompressArgument(string arg)
        => arg.Equals(CompressFlag, StringComparison.OrdinalIgnoreCase)
           || arg.StartsWith(CompressPrefix, StringComparison.OrdinalIgnoreCase);

    private static void Add(List<string> targets, string rawPath)
    {
        var path = rawPath.Trim().Trim('"');
        if (path.Length == 0)
        {
            return;
        }

        if (targets.Exists(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        targets.Add(path);
    }
}

/// <summary>
/// Entrega una sola vez las rutas de un arranque, para que navegar
/// de vuelta a la pantalla principal no las encole otra vez.
/// </summary>
public sealed class ShellLaunchInbox
{
    private int _delivered;

    public IReadOnlyList<string> Take(IReadOnlyList<string> commandLineArgs)
    {
        if (Interlocked.Exchange(ref _delivered, 1) != 0)
        {
            return [];
        }

        return ShellLaunchParser.ParseCompressTargets(commandLineArgs);
    }
}
