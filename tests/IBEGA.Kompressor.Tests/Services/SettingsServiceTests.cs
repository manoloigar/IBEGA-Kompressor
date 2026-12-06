using System.Text.Json;
using IBEGA.Kompressor.Core.Services;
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

    [Fact]
    public async Task SaveAsync_ReplacesExistingFileWithoutLeavingTempOrOldBytes()
    {
        await File.WriteAllTextAsync(_path, "contenido-anterior-no-valido");

        var service = new SettingsService(_path)
        {
            OutputDirectory = "C:\\destino",
            DefaultQuality = 40,
            Language = "es",
            OpenOutputFolderWhenDone = true
        };

        await service.SaveAsync();

        var saved = await File.ReadAllTextAsync(_path);
        Assert.DoesNotContain("contenido-anterior", saved);
        Assert.StartsWith("{", saved.TrimStart());
        Assert.EndsWith("}", saved.TrimEnd());
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));

        var reader = new SettingsService(_path);
        await reader.LoadAsync();
        Assert.Null(reader.LoadWarning);
        Assert.Equal("C:\\destino", reader.OutputDirectory);
        Assert.Equal(40, reader.DefaultQuality);
        Assert.True(reader.OpenOutputFolderWhenDone);
    }

    [Fact]
    public async Task SaveAsync_WhenDestinationIsLocked_KeepsThePreviousFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            // En Linux el reemplazo no respeta FileShare.None; el bloqueo sí importa en el CI de Windows.
            return;
        }

        var service = new SettingsService(_path)
        {
            OutputDirectory = "primero",
            DefaultQuality = 20
        };
        await service.SaveAsync();

        await using var locked = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.None);
        service.OutputDirectory = "segundo";
        service.DefaultQuality = 30;
        var error = await Record.ExceptionAsync(() => service.SaveAsync());
        Assert.NotNull(error);
        await locked.DisposeAsync();

        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        var reader = new SettingsService(_path);
        await reader.LoadAsync();
        Assert.Null(reader.LoadWarning);
        Assert.Equal("primero", reader.OutputDirectory);
        Assert.Equal(20, reader.DefaultQuality);
    }

    [Fact]
    public async Task LoadAsync_CorruptFile_BacksUpAsBakAndUsesDefaults()
    {
        const string corrupt = "{ esto no es json";
        await File.WriteAllTextAsync(_path, corrupt);

        var service = new SettingsService(_path)
        {
            OutputDirectory = "deberia-resetearse",
            DefaultQuality = 15,
            Language = "en",
            OpenOutputFolderWhenDone = true,
            GrokModelId = "grok-4.5",
            RecommendProfileWithGrok = false,
            SummarizeSavingsWithGrok = false
        };

        await service.LoadAsync();

        Assert.Null(service.OutputDirectory);
        Assert.Equal("es", service.Language);
        Assert.Equal(55, service.DefaultQuality);
        Assert.False(service.OpenOutputFolderWhenDone);
        Assert.Equal(GrokModelIds.Default, service.GrokModelId);
        Assert.True(service.RecommendProfileWithGrok);
        Assert.True(service.SummarizeSavingsWithGrok);
        Assert.False(string.IsNullOrWhiteSpace(service.LoadWarning));
        Assert.Contains(".bak", service.LoadWarning!);
        Assert.False(File.Exists(_path));
        Assert.Equal(corrupt, await File.ReadAllTextAsync(_path + ".bak"));

        var again = new SettingsService(_path);
        await again.LoadAsync();
        Assert.Null(again.LoadWarning);
        Assert.Equal(55, again.DefaultQuality);
    }

    [Fact]
    public async Task LoadAsync_CorruptFile_ReplacesPreviousBak()
    {
        var bak = _path + ".bak";
        await File.WriteAllTextAsync(bak, "bak-viejo");
        await File.WriteAllTextAsync(_path, "nuevo-corrupto");

        var service = new SettingsService(_path);
        await service.LoadAsync();

        Assert.Equal("nuevo-corrupto", await File.ReadAllTextAsync(bak));
        Assert.False(File.Exists(_path));
        Assert.Contains(".bak", service.LoadWarning!);
    }

    [Fact]
    public async Task SaveAsync_ConcurrentWriters_LeaveOneConsistentFile()
    {
        var tasks = Enumerable.Range(0, 32).Select(async i =>
        {
            var service = new SettingsService(_path)
            {
                DefaultQuality = 10 + i,
                OutputDirectory = "out-" + i,
                Language = "es",
                OpenOutputFolderWhenDone = i % 2 == 0
            };
            await service.SaveAsync();
        });

        await Task.WhenAll(tasks);

        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        var json = await File.ReadAllTextAsync(_path);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var quality = root.GetProperty("DefaultQuality").GetInt32();
        var directory = root.GetProperty("OutputDirectory").GetString();
        var openFolder = root.GetProperty("OpenOutputFolderWhenDone").GetBoolean();
        Assert.InRange(quality, 10, 41);
        Assert.Equal("out-" + (quality - 10), directory);
        Assert.Equal(quality % 2 == 0, openFolder);

        var reader = new SettingsService(_path);
        await reader.LoadAsync();
        Assert.Null(reader.LoadWarning);
        Assert.Equal(quality, reader.DefaultQuality);
        Assert.Equal(directory, reader.OutputDirectory);
    }

    [Fact]
    public async Task SaveAndLoad_PersistsGrokPreferencesAndOmitsAnyApiKey()
    {
        var writer = new SettingsService(_path)
        {
            GrokModelId = "grok-4.5",
            RecommendProfileWithGrok = false,
            SummarizeSavingsWithGrok = false
        };
        await writer.SaveAsync();

        var json = await File.ReadAllTextAsync(_path);
        Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("XAI_API_KEY", json);
        Assert.DoesNotContain("xai-", json, StringComparison.OrdinalIgnoreCase);

        var reader = new SettingsService(_path);
        await reader.LoadAsync();
        Assert.Equal("grok-4.5", reader.GrokModelId);
        Assert.False(reader.RecommendProfileWithGrok);
        Assert.False(reader.SummarizeSavingsWithGrok);
    }

    [Fact]
    public async Task LoadAsync_MissingGrokFields_UsesDefaults()
    {
        await File.WriteAllTextAsync(
            _path,
            """{"OutputDirectory":"C:\\out","Language":"en","DefaultQuality":40,"OpenOutputFolderWhenDone":true}""");

        var reader = new SettingsService(_path);
        await reader.LoadAsync();

        Assert.Equal("C:\\out", reader.OutputDirectory);
        Assert.Equal(40, reader.DefaultQuality);
        Assert.Equal(GrokModelIds.Default, reader.GrokModelId);
        Assert.True(reader.RecommendProfileWithGrok);
        Assert.True(reader.SummarizeSavingsWithGrok);
    }
}
