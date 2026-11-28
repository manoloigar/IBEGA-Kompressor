using IBEGA.Kompressor.Core.Services;

namespace IBEGA.Kompressor.Tests.Services;

public class OutputPathAllocatorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "IBEGA_Paths_" + Guid.NewGuid().ToString("N"));

    public OutputPathAllocatorTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void NextAvailable_SkipsExistingFile()
    {
        var taken = Path.Combine(_dir, "foto_compressed.png");
        File.WriteAllText(taken, "x");

        var next = OutputPathAllocator.NextAvailable(taken, File.Exists);

        Assert.Equal(Path.Combine(_dir, "foto_compressed_1.png"), next);
    }

    [Fact]
    public async Task Reserve_ParallelClaims_DoNotCollide()
    {
        var allocator = new OutputPathAllocator();
        var desired = Path.Combine(_dir, "mismo.pdf");
        var claims = new string[8];

        await Parallel.ForEachAsync(Enumerable.Range(0, claims.Length), async (index, _) =>
        {
            await Task.Yield();
            claims[index] = allocator.Reserve(desired);
        });

        Assert.Equal(claims.Length, claims.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var claim in claims)
        {
            allocator.Release(claim);
        }
    }
}
