using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public SettingsServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "IBEGA_Settings_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "settings.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public async Task SaveAndLoad_PersistsQualityAndOutputDirectory()
    {
        var writer = new SettingsService(_path)
        {
            OutputDirectory = "/tmp/out",
            DefaultQuality = 10,
            Language = "es"
        };
        await writer.SaveAsync();

        var reader = new SettingsService(_path);
        await reader.LoadAsync();

        Assert.Equal("/tmp/out", reader.OutputDirectory);
        Assert.Equal(10, reader.DefaultQuality);
        Assert.Equal("es", reader.Language);
        Assert.False(reader.OpenOutputFolderWhenDone);
    }

    [Fact]
    public async Task SaveAndLoad_PersistsOpenOutputFolderWhenDone()
    {
        var writer = new SettingsService(_path)
        {
            OpenOutputFolderWhenDone = true,
            DefaultQuality = 55
        };
        await writer.SaveAsync();

        var reader = new SettingsService(_path);
        await reader.LoadAsync();

        Assert.True(reader.OpenOutputFolderWhenDone);
    }
}
