using System.Text;
using IBEGA.Kompressor.Core.Services.Interfaces;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class WindowsGrokApiKeyStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _file;
    private readonly string _target;
    private readonly MemoryEnvironment _environment = new();

    public WindowsGrokApiKeyStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "IBEGA_GrokKey_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _file = Path.Combine(_dir, "xai-key.bin");
        _target = "IBEGA.Kompressor.Tests/" + Guid.NewGuid().ToString("N");
    }

    public void Dispose()
    {
        try
        {
            Create().ClearStoredApiKey();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // La limpieza no puede fallar el resto de la clase.
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void GetApiKey_NoKey_ReturnsNull()
    {
        var store = Create();
        Assert.Null(store.GetApiKey());
        Assert.False(store.HasApiKey);
        Assert.False(store.HasEnvironmentKey);
        Assert.False(store.HasStoredKey);
    }

    [Fact]
    public void GetApiKey_WhitespaceEnvironment_IsIgnored()
    {
        _environment.Value = "   ";
        Assert.Null(Create().GetApiKey());
    }

    [Fact]
    public void GetApiKey_Environment_ReturnsTrimmedKey()
    {
        _environment.Value = "  xai-from-env  ";
        var store = Create();
        Assert.Equal("xai-from-env", store.GetApiKey());
        Assert.True(store.HasEnvironmentKey);
        Assert.True(store.HasApiKey);
    }

    [Fact]
    public void SaveApiKey_Blank_ThrowsWithoutUsingASecret()
    {
        var error = Assert.Throws<ArgumentException>(() => Create().SaveApiKey("   "));
        Assert.DoesNotContain("xai-", error.Message);
    }

    [Fact]
    public void SaveApiKey_OutsideWindows_FailsWithoutEchoingTheKey()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const string secret = "xai-linux-must-not-store";
        var error = Assert.Throws<InvalidOperationException>(() => Create().SaveApiKey(secret));
        Assert.DoesNotContain(secret, error.Message);
        Assert.DoesNotContain(secret, error.ToString());
        Assert.False(File.Exists(_file));
    }

    [Fact]
    public void SaveAndLoad_OnWindows_RoundTripsWithoutPlaintextAndEnvironmentWins()
    {
        if (!OperatingSystem.IsWindows())
        {
            // DPAPI y el Administrador de credenciales solo existen en el CI de Windows.
            return;
        }

        const string stored = "xai-stored-key";
        const string fromEnvironment = "xai-env-key";
        var store = Create();

        store.SaveApiKey(stored);
        Assert.True(store.HasStoredKey);
        Assert.Equal(stored, store.GetApiKey());
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain(stored, Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        }

        _environment.Value = fromEnvironment;
        Assert.Equal(fromEnvironment, store.GetApiKey());

        _environment.Value = null;
        store.ClearStoredApiKey();
        Assert.Null(store.GetApiKey());
        Assert.False(store.HasStoredKey);
        Assert.False(File.Exists(_file));
    }

    private WindowsGrokApiKeyStore Create()
        => new(_file, _target, _environment);

    private sealed class MemoryEnvironment : IGrokEnvironment
    {
        public string? Value { get; set; }

        public string? GetVariable(string name)
            => name == WindowsGrokApiKeyStore.EnvironmentVariable ? Value : null;
    }
}
