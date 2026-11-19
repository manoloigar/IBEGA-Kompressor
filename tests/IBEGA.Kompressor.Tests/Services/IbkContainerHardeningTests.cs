using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class IbkContainerHardeningTests : IDisposable
{
    private const string Password = "clave-v2";
    private readonly IbkContainerCompressionService _service = new();
    private readonly string _testDir;

    public IbkContainerHardeningTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "IBEGA_IbkHardening_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDir))
        {
            Directory.Delete(_testDir, true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Password)]
    public async Task V2RoundTrip_WithAndWithoutPassword(string? password)
    {
        var input = Path.Combine(_testDir, "nota.txt");
        var payload = string.Concat(Enumerable.Repeat("ibk v2 ", 3000));
        await File.WriteAllTextAsync(input, payload);
        var output = Path.Combine(_testDir, password == null ? "plano.ibk" : "cifrado.ibk");
        var options = password == null
            ? CompressionOptions.Default
            : CompressionOptions.FromPower(CompressionPower.Fast, password);

        var result = await _service.CompressAsync([input], output, options);
        Assert.True(result.Success, result.ErrorMessage);

        var file = await File.ReadAllBytesAsync(output);
        Assert.Equal("IBK1"u8.ToArray(), file[..4]);
        Assert.Equal(IbkContainerFormat.CurrentVersion, file[4]);

        await using (var stream = File.OpenRead(output))
        {
            var header = IbkContainerFormat.ReadHeader(stream);
            Assert.Equal(IbkContainerFormat.CurrentVersion, header.Version);
            Assert.Equal(password != null, header.Encrypted);
            Assert.Equal(password == null ? 0 : IbkContainerFormat.DefaultPbkdf2Iterations, header.Iterations);
        }

        var extractDir = Path.Combine(_testDir, "out-" + (password ?? "plain"));
        await _service.ExtractAsync(output, extractDir, options);
        Assert.Equal(payload, await File.ReadAllTextAsync(Path.Combine(extractDir, "nota.txt")));
    }

    [Fact]
    public async Task ChunkRoundTrip_SurvivesSeveralChunks()
    {
        var plain = new byte[(IbkContainerFormat.ChunkSize * 2) + 32];
        plain.AsSpan().Fill(0x5A);
        var file = Encrypt(plain);
        var chunks = SplitChunks(file);
        Assert.Equal(3, chunks.Count);

        var restored = await DecryptAsync(file);
        Assert.Equal(plain, restored);
    }

    [Fact]
    public async Task FlippedTag_FailsCleanly()
    {
        var file = Encrypt(new byte[(IbkContainerFormat.ChunkSize * 2) + 32]);
        file[^1] ^= 0xFF;
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync(file));
        Assert.Contains("descifrar", ex.Message);
    }

    [Fact]
    public async Task DroppedChunk_FailsCleanly()
    {
        var file = Encrypt(new byte[(IbkContainerFormat.ChunkSize * 2) + 32]);
        var chunks = SplitChunks(file);
        chunks.RemoveAt(1);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync(Join(file, chunks)));
        Assert.Contains("descifrar", ex.Message);
    }

    [Fact]
    public async Task ReorderedChunks_FailCleanly()
    {
        var file = Encrypt(new byte[(IbkContainerFormat.ChunkSize * 2) + 32]);
        var chunks = SplitChunks(file);
        (chunks[0], chunks[1]) = (chunks[1], chunks[0]);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync(Join(file, chunks)));
        Assert.Contains("descifrar", ex.Message);
    }

    [Fact]
    public async Task DuplicatedChunk_FailsCleanly()
    {
        var file = Encrypt(new byte[(IbkContainerFormat.ChunkSize * 2) + 32]);
        var chunks = SplitChunks(file);
        chunks.Insert(1, chunks[0].ToArray());
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync(Join(file, chunks)));
        Assert.Contains("descifrar", ex.Message);
    }

    [Fact]
    public async Task TruncatedFile_FailsCleanly()
    {
        var file = Encrypt(new byte[(IbkContainerFormat.ChunkSize * 2) + 32]);
        var truncated = file[..^8];
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync(truncated));
        Assert.Contains("truncado", ex.Message);
    }

    [Fact]
    public async Task MissingFinalChunk_FailsCleanly()
    {
        var file = Encrypt(new byte[(IbkContainerFormat.ChunkSize * 2) + 32]);
        var chunks = SplitChunks(file);
        chunks.RemoveAt(chunks.Count - 1);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync(Join(file, chunks)));
        Assert.Contains("final", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(99_999)]
    [InlineData(5_000_001)]
    public void ReadHeader_RejectsIterationCountsOutsideRange(int iterations)
    {
        var header = BuildHeader(version: IbkContainerFormat.CurrentVersion, flags: IbkContainerFormat.FlagEncrypted, iterations);
        using var input = new MemoryStream(header);
        var started = Stopwatch.GetTimestamp();
        var ex = Assert.Throws<InvalidDataException>(() => IbkContainerFormat.ReadHeader(input));
        var elapsed = Stopwatch.GetElapsedTime(started);
        Assert.Contains("PBKDF2", ex.Message);
        Assert.True(elapsed < TimeSpan.FromSeconds(1), $"La cabecera inválida no debe ejecutar PBKDF2 ({elapsed}).");
    }

    [Fact]
    public void ReadHeader_RejectsEncryptedV1()
    {
        var header = BuildHeader(
            version: IbkContainerFormat.LegacyReadableVersion,
            flags: IbkContainerFormat.FlagEncrypted,
            iterations: IbkContainerFormat.DefaultPbkdf2Iterations);
        using var input = new MemoryStream(header);
        var ex = Assert.Throws<InvalidDataException>(() => IbkContainerFormat.ReadHeader(input));
        Assert.Contains("versión 1", ex.Message);
    }

    [Fact]
    public async Task UnencryptedV1_StillExtracts()
    {
        var input = Path.Combine(_testDir, "viejo.txt");
        var text = string.Concat(Enumerable.Repeat("formato anterior ", 200));
        await File.WriteAllTextAsync(input, text);
        var output = Path.Combine(_testDir, "viejo.ibk");
        var result = await _service.CompressAsync([input], output, CompressionOptions.Default);
        Assert.True(result.Success, result.ErrorMessage);

        var bytes = await File.ReadAllBytesAsync(output);
        bytes[4] = IbkContainerFormat.LegacyReadableVersion;
        await File.WriteAllBytesAsync(output, bytes);

        var extractDir = Path.Combine(_testDir, "viejo-out");
        await _service.ExtractAsync(output, extractDir, CompressionOptions.Default);
        Assert.Equal(text, await File.ReadAllTextAsync(Path.Combine(extractDir, "viejo.txt")));
    }

    [Fact]
    public async Task EncryptedV1_IsRejectedBeforeKdf()
    {
        var input = Path.Combine(_testDir, "secreto.txt");
        await File.WriteAllTextAsync(input, string.Concat(Enumerable.Repeat("dato ", 400)));
        var output = Path.Combine(_testDir, "secreto.ibk");
        var options = CompressionOptions.FromPower(CompressionPower.Fast, Password);
        Assert.True((await _service.CompressAsync([input], output, options)).Success);

        var bytes = await File.ReadAllBytesAsync(output);
        bytes[4] = IbkContainerFormat.LegacyReadableVersion;
        await File.WriteAllBytesAsync(output, bytes);

        Assert.False(_service.RequiresPassword(output));
        var started = Stopwatch.GetTimestamp();
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            _service.ExtractAsync(output, Path.Combine(_testDir, "v1-out"), options));
        Assert.Contains("versión 1", ex.Message);
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task EncryptedRun_DoesNotCreatePlaintextTemps_IncludingFailure()
    {
        var input = Path.Combine(_testDir, "flujo.txt");
        await File.WriteAllTextAsync(input, string.Concat(Enumerable.Repeat("sin temporal ", 8000)));
        var output = Path.Combine(_testDir, "flujo.ibk");
        var options = CompressionOptions.FromPower(CompressionPower.Fast, Password);
        var before = SnapshotPlaintextTemps(output);
        var leakedDuring = false;

        var progress = new SyncProgress(_ =>
        {
            if (SnapshotPlaintextTemps(output).Except(before).Any())
            {
                leakedDuring = true;
            }
        });

        var result = await _service.CompressAsync([input], output, options, progress: progress);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(leakedDuring);
        Assert.Empty(SnapshotPlaintextTemps(output).Except(before));

        var extractDir = Path.Combine(_testDir, "flujo-out");
        var stopWatch = 0;
        var sawDuringExtract = 0;
        var watcher = Task.Run(() =>
        {
            while (Volatile.Read(ref stopWatch) == 0)
            {
                if (SnapshotPlaintextTemps(output).Except(before).Any())
                {
                    Volatile.Write(ref sawDuringExtract, 1);
                }
            }
        });

        try
        {
            await _service.ExtractAsync(output, extractDir, options);
        }
        finally
        {
            Volatile.Write(ref stopWatch, 1);
        }

        await watcher;
        Assert.Equal(0, sawDuringExtract);
        Assert.Empty(SnapshotPlaintextTemps(output).Except(before));
        Assert.Equal(await File.ReadAllTextAsync(input), await File.ReadAllTextAsync(Path.Combine(extractDir, "flujo.txt")));

        var cancelOutput = Path.Combine(_testDir, "cancelado.ibk");
        using var cts = new CancellationTokenSource();
        var cancelProgress = new SyncProgress(p =>
        {
            if (SnapshotPlaintextTemps(cancelOutput).Except(before).Any())
            {
                leakedDuring = true;
            }

            if (p.ProcessedFiles >= 1)
            {
                cts.Cancel();
            }
        });
        var cancelled = await _service.CompressAsync(
            [input],
            cancelOutput,
            options,
            cts.Token,
            cancelProgress);
        Assert.False(cancelled.Success);
        Assert.Contains("cancelada", cancelled.ErrorMessage);
        Assert.False(File.Exists(cancelOutput));
        Assert.False(leakedDuring);
        Assert.Empty(SnapshotPlaintextTemps(cancelOutput).Except(before));

        var broken = await File.ReadAllBytesAsync(output);
        broken[^4] ^= 0xFF;
        var brokenPath = Path.Combine(_testDir, "roto.ibk");
        await File.WriteAllBytesAsync(brokenPath, broken);
        var brokenDir = Path.Combine(_testDir, "roto-out");
        await Assert.ThrowsAsync<InvalidDataException>(() => _service.ExtractAsync(brokenPath, brokenDir, options));
        Assert.Empty(SnapshotPlaintextTemps(brokenPath).Except(before));
        Assert.False(Directory.Exists(brokenDir) && Directory.EnumerateFileSystemEntries(brokenDir).Any());
    }

    [Fact]
    public async Task ExtractionBudget_RejectsOversizedArchive_AndCleansPartialOutput()
    {
        var small = Path.Combine(_testDir, "primero.txt");
        await File.WriteAllTextAsync(small, "cabe");
        var huge = Path.Combine(_testDir, "bomba.bin");
        var hugeLength = (IbkExtractionLimits.MaxExpansionRatio * 512) + (8 * 1024 * 1024);
        await File.WriteAllBytesAsync(huge, new byte[hugeLength]);
        var output = Path.Combine(_testDir, "bomba.ibk");
        var result = await _service.CompressAsync(
            [small, huge],
            output,
            CompressionOptions.FromPower(CompressionPower.Fast));
        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(new FileInfo(output).Length * IbkExtractionLimits.MaxExpansionRatio < hugeLength);

        var extractDir = Path.Combine(_testDir, "bomba-out");
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            _service.ExtractAsync(output, extractDir, CompressionOptions.Default));
        Assert.Contains("expande", ex.Message);
        Assert.False(File.Exists(Path.Combine(extractDir, "primero.txt")));
        Assert.False(File.Exists(Path.Combine(extractDir, "bomba.bin")));
        Assert.False(Directory.EnumerateFiles(Path.GetTempPath(), "ibk-extract-*.zst").Any());
    }

    private static byte[] Encrypt(byte[] plaintext)
    {
        var salt = RandomNumberGenerator.GetBytes(IbkContainerFormat.SaltSize);
        var iterations = IbkContainerFormat.MinPbkdf2Iterations;
        var key = IbkContainerFormat.DeriveKey(Password, salt, iterations);
        try
        {
            using var output = new MemoryStream();
            var header = IbkContainerFormat.WriteHeader(output, encrypted: true, iterations, salt);
            using (var crypto = new IbkEncryptingStream(output, key, header))
            {
                crypto.Write(plaintext);
            }

            return output.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static async Task<byte[]> DecryptAsync(byte[] file)
    {
        await using var input = new MemoryStream(file);
        var header = IbkContainerFormat.ReadHeader(input);
        var key = IbkContainerFormat.DeriveKey(Password, header.Salt, header.Iterations);
        try
        {
            await using var crypto = new IbkDecryptingStream(input, key, header.RawHeader);
            await using var output = new MemoryStream();
            await crypto.CopyToAsync(output);
            return output.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static List<byte[]> SplitChunks(byte[] file)
    {
        var chunks = new List<byte[]>();
        var pos = IbkContainerFormat.HeaderSize;
        while (pos < file.Length)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(pos));
            var size = IbkContainerFormat.ChunkPrefixSize + IbkContainerFormat.NonceSize + length + IbkContainerFormat.TagSize;
            if (length < 0 || pos + size > file.Length)
            {
                throw new InvalidOperationException("El fixture no respeta el encuadre de chunks.");
            }

            chunks.Add(file[pos..(pos + size)]);
            pos += size;
        }

        return chunks;
    }

    private static byte[] Join(byte[] original, IReadOnlyList<byte[]> chunks)
    {
        using var output = new MemoryStream();
        output.Write(original, 0, IbkContainerFormat.HeaderSize);
        foreach (var chunk in chunks)
        {
            output.Write(chunk);
        }

        return output.ToArray();
    }

    private static byte[] BuildHeader(byte version, byte flags, int iterations)
    {
        var header = new byte[IbkContainerFormat.HeaderSize];
        "IBK1"u8.CopyTo(header);
        header[4] = version;
        header[5] = flags;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(6, 4), iterations);
        return header;
    }

    private sealed class SyncProgress(Action<CompressionProgress> report) : IProgress<CompressionProgress>
    {
        public void Report(CompressionProgress value) => report(value);
    }

    private static HashSet<string> SnapshotPlaintextTemps(string outputPath)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var side = outputPath + ".zstpayload";
        if (File.Exists(side))
        {
            found.Add(side);
        }

        var temp = Path.GetTempPath();
        foreach (var path in Directory.EnumerateFiles(temp, "ibk-extract-*.zst"))
        {
            found.Add(path);
        }

        foreach (var path in Directory.EnumerateFiles(temp, "*.zstpayload"))
        {
            found.Add(path);
        }

        return found;
    }
}
