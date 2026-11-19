using System.Formats.Tar;
using System.Text;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;
using ZstdSharp;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class IbkExtractionPathTraversalTests : IDisposable
{
    private const int IbkHeaderSize = 28;

    private readonly IbkContainerCompressionService _service = new();
    private readonly string _testDir;

    public IbkExtractionPathTraversalTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_IbkSlip_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, true);
        }
    }

    [Fact]
    public async Task CraftedIbk_RoundTripsRegularFile()
    {
        var dest = Path.Combine(_testDir, "okdest");
        var ibk = Path.Combine(_testDir, "ok.ibk");
        await WriteIbkAsync(ibk, new TarEntrySpec(TarEntryType.RegularFile, "nested/ok.txt", "hola"u8.ToArray()));

        await _service.ExtractAsync(ibk, dest, CompressionOptions.Default);

        Assert.Equal("hola", await File.ReadAllTextAsync(Path.Combine(dest, "nested", "ok.txt")));
    }

    [Fact]
    public async Task Extract_AllowsDirectoryNamedLikeASibling_InsideDestination()
    {
        var dest = Path.Combine(_testDir, "dest");
        var ibk = Path.Combine(_testDir, "inside-sibling-name.ibk");
        await WriteIbkAsync(
            ibk,
            new TarEntrySpec(TarEntryType.RegularFile, "dest-evil/pwned.txt", "inside"u8.ToArray()),
            new TarEntrySpec(TarEntryType.RegularFile, "later.txt", "ok"u8.ToArray()));

        await _service.ExtractAsync(ibk, dest, CompressionOptions.Default);

        Assert.Equal("inside", await File.ReadAllTextAsync(Path.Combine(dest, "dest-evil", "pwned.txt")));
        Assert.Equal("ok", await File.ReadAllTextAsync(Path.Combine(dest, "later.txt")));
        Assert.False(File.Exists(Path.Combine(_testDir, "dest-evil", "pwned.txt")));
    }

    [Fact]
    public async Task Extract_PrefixSiblingViaParentSegment_AbortsAndStaysInside()
    {
        var dest = Path.Combine(_testDir, "dest");
        var escaped = Path.Combine(_testDir, "dest-evil", "pwned.txt");
        await AssertRejectsAsync(dest, "../dest-evil/pwned.txt", escaped);
        Assert.False(Directory.Exists(Path.Combine(_testDir, "dest-evil")));
    }

    [Fact]
    public async Task Extract_AbsolutePrefixSibling_AbortsAndStaysInside()
    {
        var dest = Path.Combine(_testDir, "dest");
        var escaped = Path.Combine(_testDir, "dest-evil", "pwned.txt");
        var entryName = Path.GetFullPath(escaped).Replace('\\', '/');
        await AssertRejectsAsync(dest, entryName, Path.GetFullPath(escaped));
        Assert.False(Directory.Exists(Path.Combine(_testDir, "dest-evil")));
    }

    [Fact]
    public async Task Extract_AbsolutePrefixSibling_DifferentCase_Aborts()
    {
        var dest = Path.Combine(_testDir, "Dest");
        var escaped = Path.Combine(_testDir, "Dest-evil", "pwned.txt");
        var entryName = SwapCase(Path.GetFullPath(escaped)).Replace('\\', '/');
        await AssertRejectsAsync(dest, entryName, Path.GetFullPath(escaped));
    }

    [Fact]
    public async Task Extract_ParentTraversal_AbortsWithoutWritingOutside()
    {
        var dest = Path.Combine(_testDir, "extract", "dest");
        var escaped = Path.Combine(_testDir, "escaped.txt");
        await AssertRejectsAsync(dest, "../../escaped.txt", escaped);
        await AssertRejectsAsync(dest, @"..\..\escaped-bs.txt", Path.Combine(_testDir, "escaped-bs.txt"));
    }

    [Fact]
    public async Task Extract_DotDotWithTrailingSpaceOrExtraDots_Aborts()
    {
        var dest = Path.Combine(_testDir, "dest");
        var spaced = "subdir/.. /../../spaced-escape.txt";
        await AssertRejectsAsync(dest, spaced, VulnerableDestination(dest, spaced));
        await AssertRejectsAsync(dest, ".../pwned.txt", VulnerableDestination(dest, ".../pwned.txt"));
        await AssertRejectsAsync(dest, "folder/..../pwned.txt", VulnerableDestination(dest, "folder/..../pwned.txt"));
    }

    [Fact]
    public async Task Extract_AllowsFileNameThatContainsDotsButIsNotParent()
    {
        var dest = Path.Combine(_testDir, "dest");
        var ibk = Path.Combine(_testDir, "dots.ibk");
        await WriteIbkAsync(ibk, new TarEntrySpec(TarEntryType.RegularFile, "notes/file..txt", "ok"u8.ToArray()));

        await _service.ExtractAsync(ibk, dest, CompressionOptions.Default);

        Assert.Equal("ok", await File.ReadAllTextAsync(Path.Combine(dest, "notes", "file..txt")));
    }

    [Fact]
    public async Task Extract_DoesNotWriteThroughASymlinkPlantedInDestination()
    {
        var dest = Path.Combine(_testDir, "dest");
        var outside = Path.Combine(_testDir, "outside");
        Directory.CreateDirectory(dest);
        Directory.CreateDirectory(outside);
        var link = Path.Combine(dest, "linked");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
        }
        catch (Exception linkError) when (OperatingSystem.IsWindows()
            && linkError is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // El runner de Windows puede no tener el privilegio de crear enlaces.
            return;
        }

        var leaked = Path.Combine(outside, "pwned.txt");
        var ibk = Path.Combine(_testDir, "through-link.ibk");
        await WriteIbkAsync(ibk, new TarEntrySpec(TarEntryType.RegularFile, "linked/pwned.txt", "PWNED"u8.ToArray()));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.ExtractAsync(ibk, dest, CompressionOptions.Default));

        Assert.Contains("enlace", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(leaked));
    }

    [Fact]
    public async Task Extract_AbsoluteUnixPath_Aborts()
    {
        var dest = Path.Combine(_testDir, "dest");
        var absolute = Path.Combine(Path.GetTempPath(), "ibk-abs-" + Guid.NewGuid().ToString("N") + ".txt");
        var entryName = "/" + absolute.TrimStart('/', '\\').Replace('\\', '/');
        await AssertRejectsAsync(dest, entryName, VulnerableDestination(dest, entryName));
    }

    [Fact]
    public async Task Extract_DriveLetterAndDriveRelativePaths_Abort()
    {
        var dest = Path.Combine(_testDir, "dest");
        var token = Guid.NewGuid().ToString("N");
        await AssertRejectsAsync(dest, $"C:/Windows/Temp/ibk-drive-{token}.txt", VulnerableDestination(dest, $"C:/Windows/Temp/ibk-drive-{token}.txt"));
        await AssertRejectsAsync(dest, $"C:ibk-rel-{token}.txt", VulnerableDestination(dest, $"C:ibk-rel-{token}.txt"));
        await AssertRejectsAsync(dest, $"safe.txt:stream-{token}", VulnerableDestination(dest, $"safe.txt:stream-{token}"));
    }

    [Fact]
    public async Task Extract_UncPaths_Abort()
    {
        var dest = Path.Combine(_testDir, "dest");
        var token = Guid.NewGuid().ToString("N");
        var forward = $"//server/share/ibk-unc-{token}.txt";
        var backward = $@"\\server\share\ibk-unc-bs-{token}.txt";
        await AssertRejectsAsync(dest, forward, VulnerableDestination(dest, forward));
        await AssertRejectsAsync(dest, backward, VulnerableDestination(dest, backward));
    }

    [Fact]
    public async Task Extract_SymbolicLinkEntry_AbortsBeforeWriting()
    {
        var dest = Path.Combine(_testDir, "dest");
        var ex = await AssertRejectsAsync(
            dest,
            "inside-link",
            Path.Combine(dest, "inside-link"),
            TarEntryType.SymbolicLink,
            "../dest-evil");

        Assert.Contains("enlace simbólico", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(_testDir, "dest-evil")));
    }

    [Fact]
    public async Task Extract_HardLinkEntry_AbortsBeforeWriting()
    {
        var dest = Path.Combine(_testDir, "dest");
        var ex = await AssertRejectsAsync(
            dest,
            "inside-hard",
            Path.Combine(dest, "inside-hard"),
            TarEntryType.HardLink,
            "../outside-target");

        Assert.Contains("enlace duro", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Extract_StopsAtFirstUnsafeEntry_AndDoesNotWriteLaterEntries()
    {
        var dest = Path.Combine(_testDir, "dest");
        var ibk = Path.Combine(_testDir, "ordered.ibk");
        var escaped = Path.Combine(_testDir, "dest-evil", "first.txt");
        await WriteIbkAsync(
            ibk,
            new TarEntrySpec(TarEntryType.RegularFile, "../dest-evil/first.txt", "pwn"u8.ToArray()),
            new TarEntrySpec(TarEntryType.RegularFile, "later.txt", "no"u8.ToArray()));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.ExtractAsync(ibk, dest, CompressionOptions.Default));

        Assert.Contains("insegura", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(escaped));
        Assert.False(File.Exists(Path.Combine(dest, "later.txt")));
    }

    private async Task<InvalidOperationException> AssertRejectsAsync(
        string destination,
        string entryName,
        string leakedPath,
        TarEntryType entryType = TarEntryType.RegularFile,
        string? linkName = null)
    {
        var ibk = Path.Combine(_testDir, "malicious-" + Guid.NewGuid().ToString("N") + ".ibk");
        await WriteIbkAsync(
            ibk,
            new TarEntrySpec(entryType, entryName, "PWNED"u8.ToArray(), linkName),
            new TarEntrySpec(TarEntryType.RegularFile, "later.txt", "should-not-extract"u8.ToArray()));

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.ExtractAsync(ibk, destination, CompressionOptions.Default));

            Assert.False(File.Exists(leakedPath), $"Se escribió fuera del destino: {leakedPath}");
            Assert.False(File.Exists(Path.Combine(destination, "later.txt")));
            if (entryType == TarEntryType.RegularFile)
            {
                Assert.Contains("insegura", ex.Message, StringComparison.OrdinalIgnoreCase);
            }

            return ex;
        }
        finally
        {
            if (File.Exists(leakedPath))
            {
                File.Delete(leakedPath);
            }
        }
    }

    private static string VulnerableDestination(string destination, string entryName)
    {
        try
        {
            var relative = entryName.Replace('\\', '/');
            return Path.GetFullPath(Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return Path.Combine(destination, "unresolved-" + Guid.NewGuid().ToString("N"));
        }
    }

    private static string SwapCase(string value)
    {
        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (char.IsLetter(c))
            {
                chars[i] = char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c);
            }
        }

        return new string(chars);
    }

    private static async Task WriteIbkAsync(string path, params TarEntrySpec[] entries)
    {
        var payload = new MemoryStream();
        await using (var zstd = new CompressionStream(payload, 3))
        {
            await using (var tar = new TarWriter(zstd, leaveOpen: true))
            {
                foreach (var spec in entries)
                {
                    var entry = new PaxTarEntry(spec.EntryType, spec.Name);
                    if (spec.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                    {
                        entry.LinkName = spec.LinkName ?? throw new InvalidOperationException("El enlace de prueba no tiene destino.");
                    }
                    else if (spec.Data is not null)
                    {
                        entry.DataStream = new MemoryStream(spec.Data);
                    }

                    await tar.WriteEntryAsync(entry);
                }
            }
        }

        payload.Position = 0;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        var header = new byte[IbkHeaderSize];
        Encoding.ASCII.GetBytes("IBK1").CopyTo(header, 0);
        header[4] = 1;
        await output.WriteAsync(header);
        await payload.CopyToAsync(output);
    }

    private sealed record TarEntrySpec(TarEntryType EntryType, string Name, byte[]? Data = null, string? LinkName = null);
}
