namespace IBEGA.Kompressor.Tests.Services;

public class InstallerShellVerbTests
{
    [Fact]
    public void Installer_RegistersCompressVerbForFilesAndFolders()
    {
        var iss = File.ReadAllText(FindRepoFile(Path.Combine("installer", "ibega-kompressor.iss")));

        Assert.Contains(@"Software\Classes\*\shell\Kompressor", iss);
        Assert.Contains(@"Software\Classes\Directory\shell\Kompressor", iss);
        Assert.Contains("Comprimir con Kompressor", iss);
        Assert.Contains("--compress:%1", iss);
        Assert.Contains(@"Software\Classes\.ibk", iss);
    }

    private static string FindRepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException(relative);
    }
}
