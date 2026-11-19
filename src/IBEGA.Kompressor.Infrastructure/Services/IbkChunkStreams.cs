using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Cifra un flujo en chunks AES-256-GCM de 1 MiB. Cada chunk lleva un nonce aleatorio
/// de 96 bits y datos asociados con la cabecera, el índice y la bandera de chunk final.
/// </summary>
internal sealed class IbkEncryptingStream : Stream
{
    private readonly Stream _output;
    private readonly AesGcm _aes;
    private readonly byte[] _header;
    private readonly byte[] _buffer = new byte[IbkContainerFormat.ChunkSize];
    private int _buffered;
    private ulong _index;
    private bool _completed;
    private bool _disposed;

    public IbkEncryptingStream(Stream output, byte[] key, ReadOnlySpan<byte> header)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
        {
            throw new ArgumentException("El flujo de salida no admite escritura.", nameof(output));
        }

        if (header.Length != IbkContainerFormat.HeaderSize)
        {
            throw new ArgumentException("La cabecera IBK debe tener 28 bytes.", nameof(header));
        }

        _output = output;
        _header = header.ToArray();
        _aes = new AesGcm(key, IbkContainerFormat.TagSize);
    }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => !_disposed;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) =>
        Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            throw new InvalidOperationException("El flujo cifrado IBK ya se cerró.");
        }

        while (buffer.Length > 0)
        {
            var space = IbkContainerFormat.ChunkSize - _buffered;
            var take = Math.Min(space, buffer.Length);
            buffer[..take].CopyTo(_buffer.AsSpan(_buffered));
            _buffered += take;
            buffer = buffer[take..];
            if (_buffered == IbkContainerFormat.ChunkSize)
            {
                WriteChunk(final: false);
            }
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _output.Flush();
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _output.FlushAsync(cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            try
            {
                if (!_completed)
                {
                    WriteChunk(final: true);
                }
            }
            finally
            {
                _aes.Dispose();
                _disposed = true;
            }
        }
        else
        {
            _disposed = true;
        }

        base.Dispose(disposing);
    }

    private void WriteChunk(bool final)
    {
        var plainLength = _buffered;
        var nonce = new byte[IbkContainerFormat.NonceSize];
        RandomNumberGenerator.Fill(nonce);
        var ciphertext = ArrayPool<byte>.Shared.Rent(Math.Max(plainLength, 1));
        var tag = new byte[IbkContainerFormat.TagSize];
        try
        {
            var aad = IbkContainerFormat.BuildChunkAad(_header, _index, final, plainLength);
            _aes.Encrypt(nonce, _buffer.AsSpan(0, plainLength), ciphertext.AsSpan(0, plainLength), tag, aad);

            Span<byte> prefix = stackalloc byte[IbkContainerFormat.ChunkPrefixSize];
            BinaryPrimitives.WriteInt32LittleEndian(prefix, plainLength);
            prefix[4] = final ? IbkContainerFormat.ChunkFlagFinal : (byte)0;
            _output.Write(prefix);
            _output.Write(nonce);
            _output.Write(ciphertext, 0, plainLength);
            _output.Write(tag);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(ciphertext, clearArray: true);
        }

        _index = checked(_index + 1);
        _buffered = 0;
        if (final)
        {
            _completed = true;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>
/// Descifra chunks IBK v2. Falla si faltan chunks, si están repetidos o reordenados,
/// si el tag no coincide o si el flujo termina sin un chunk final.
/// </summary>
internal sealed class IbkDecryptingStream : Stream
{
    private readonly Stream _input;
    private readonly AesGcm _aes;
    private readonly byte[] _header;
    private readonly byte[] _plain = new byte[IbkContainerFormat.ChunkSize];
    private int _plainOffset;
    private int _plainLength;
    private ulong _index;
    private bool _sawFinal;
    private bool _eof;
    private bool _disposed;

    public IbkDecryptingStream(Stream input, byte[] key, ReadOnlySpan<byte> header)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead)
        {
            throw new ArgumentException("El flujo de entrada no admite lectura.", nameof(input));
        }

        if (header.Length != IbkContainerFormat.HeaderSize)
        {
            throw new ArgumentException("La cabecera IBK debe tener 28 bytes.", nameof(header));
        }

        _input = input;
        _header = header.ToArray();
        _aes = new AesGcm(key, IbkContainerFormat.TagSize);
    }

    public override bool CanRead => !_disposed;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.Length == 0)
        {
            return 0;
        }

        while (true)
        {
            if (_plainOffset < _plainLength)
            {
                var n = Math.Min(buffer.Length, _plainLength - _plainOffset);
                _plain.AsSpan(_plainOffset, n).CopyTo(buffer);
                _plainOffset += n;
                return n;
            }

            if (_eof)
            {
                return 0;
            }

            if (_sawFinal)
            {
                EnsureNoTrailingSync();
                _eof = true;
                return 0;
            }

            ReadNextChunkSync();
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.Length == 0)
        {
            return 0;
        }

        while (true)
        {
            if (_plainOffset < _plainLength)
            {
                var n = Math.Min(buffer.Length, _plainLength - _plainOffset);
                _plain.AsMemory(_plainOffset, n).CopyTo(buffer);
                _plainOffset += n;
                return n;
            }

            if (_eof)
            {
                return 0;
            }

            if (_sawFinal)
            {
                await EnsureNoTrailingAsync(cancellationToken).ConfigureAwait(false);
                _eof = true;
                return 0;
            }

            await ReadNextChunkAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            _aes.Dispose();
        }

        _disposed = true;
        base.Dispose(disposing);
    }

    private void ReadNextChunkSync()
    {
        var prefix = new byte[IbkContainerFormat.ChunkPrefixSize];
        var read = _input.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
        if (read == 0)
        {
            throw new InvalidDataException("El contenedor cifrado termina sin un chunk final.");
        }

        if (read < prefix.Length)
        {
            throw new InvalidDataException("Chunk cifrado IBK truncado.");
        }

        DescribePrefix(prefix, out var plainLength, out var final);
        var nonce = new byte[IbkContainerFormat.NonceSize];
        var tag = new byte[IbkContainerFormat.TagSize];
        var ciphertext = ArrayPool<byte>.Shared.Rent(Math.Max(plainLength, 1));
        try
        {
            ReadExactSync(_input, nonce);
            ReadExactSync(_input, ciphertext.AsSpan(0, plainLength));
            ReadExactSync(_input, tag);
            AcceptChunk(plainLength, final, nonce, ciphertext.AsSpan(0, plainLength), tag);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(ciphertext, clearArray: true);
        }
    }

    private async Task ReadNextChunkAsync(CancellationToken cancellationToken)
    {
        var prefix = new byte[IbkContainerFormat.ChunkPrefixSize];
        var read = await _input.ReadAtLeastAsync(prefix, prefix.Length, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false);
        if (read == 0)
        {
            throw new InvalidDataException("El contenedor cifrado termina sin un chunk final.");
        }

        if (read < prefix.Length)
        {
            throw new InvalidDataException("Chunk cifrado IBK truncado.");
        }

        DescribePrefix(prefix, out var plainLength, out var final);
        var nonce = new byte[IbkContainerFormat.NonceSize];
        var tag = new byte[IbkContainerFormat.TagSize];
        var ciphertext = ArrayPool<byte>.Shared.Rent(Math.Max(plainLength, 1));
        try
        {
            await ReadExactAsync(_input, nonce, cancellationToken).ConfigureAwait(false);
            if (plainLength > 0)
            {
                await ReadExactAsync(_input, ciphertext.AsMemory(0, plainLength), cancellationToken).ConfigureAwait(false);
            }

            await ReadExactAsync(_input, tag, cancellationToken).ConfigureAwait(false);
            AcceptChunk(plainLength, final, nonce, ciphertext.AsSpan(0, plainLength), tag);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(ciphertext, clearArray: true);
        }
    }

    private void AcceptChunk(int plainLength, bool final, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag)
    {
        var aad = IbkContainerFormat.BuildChunkAad(_header, _index, final, plainLength);
        try
        {
            _aes.Decrypt(nonce, ciphertext, tag, _plain.AsSpan(0, plainLength), aad);
        }
        catch (CryptographicException)
        {
            throw new InvalidDataException("No se pudo descifrar el contenedor. Contraseña incorrecta o archivo dañado.");
        }

        _plainOffset = 0;
        _plainLength = plainLength;
        _index = checked(_index + 1);
        if (final)
        {
            _sawFinal = true;
        }
    }

    private void EnsureNoTrailingSync()
    {
        var probe = new byte[1];
        var read = _input.ReadAtLeast(probe, 1, throwOnEndOfStream: false);
        if (read > 0)
        {
            throw new InvalidDataException("Hay datos después del chunk final del contenedor IBK.");
        }
    }

    private async Task EnsureNoTrailingAsync(CancellationToken cancellationToken)
    {
        var probe = new byte[1];
        var read = await _input.ReadAtLeastAsync(probe, 1, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false);
        if (read > 0)
        {
            throw new InvalidDataException("Hay datos después del chunk final del contenedor IBK.");
        }
    }

    private static void DescribePrefix(ReadOnlySpan<byte> prefix, out int plainLength, out bool final)
    {
        plainLength = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        var flag = prefix[4];
        if (flag > IbkContainerFormat.ChunkFlagFinal)
        {
            throw new InvalidDataException("Chunk cifrado IBK inválido.");
        }

        final = flag == IbkContainerFormat.ChunkFlagFinal;
        if (plainLength < 0 || plainLength > IbkContainerFormat.ChunkSize)
        {
            throw new InvalidDataException("Chunk cifrado IBK inválido.");
        }

        if (!final && plainLength != IbkContainerFormat.ChunkSize)
        {
            throw new InvalidDataException("Chunk cifrado IBK inválido.");
        }
    }

    private static void ReadExactSync(Stream input, Span<byte> buffer)
    {
        try
        {
            input.ReadExactly(buffer);
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException("Chunk cifrado IBK truncado.");
        }
    }

    private static async Task ReadExactAsync(Stream input, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            await input.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException("Chunk cifrado IBK truncado.");
        }
    }

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
