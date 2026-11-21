using ZstdSharp;
using ZstdSharp.Unsafe;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Escribe uno o más frames Zstandard concatenados. El descompresor los lee como un
/// solo flujo, así que el tar no cambia de formato: solo cambia el nivel entre entradas.
/// </summary>
internal sealed class IbkLevelSwitchingZstdStream : Stream
{
    private readonly Stream _destination;
    private readonly int _workerCount;
    private CompressionStream? _frame;
    private int _level = int.MinValue;
    private bool _disposed;

    public IbkLevelSwitchingZstdStream(Stream destination, int workerCount)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
        {
            throw new ArgumentException("El flujo de salida no admite escritura.", nameof(destination));
        }

        _destination = destination;
        _workerCount = Math.Max(1, workerCount);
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

    /// <summary>
    /// Cierra el frame actual si el nivel cambia. El nivel 1 (ya comprimido) va en un hilo;
    /// el resto usa <c>ZSTD_c_nbWorkers</c>.
    /// </summary>
    public void SetLevel(int level)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_frame != null && level == _level)
        {
            return;
        }

        _frame?.Dispose();
        _frame = null;
        _level = level;

        var compressor = new Compressor(level);
        try
        {
            var workers = level > 1 ? _workerCount : 1;
            if (workers > 1)
            {
                compressor.SetParameter(ZSTD_cParameter.ZSTD_c_nbWorkers, workers);
            }

            _frame = new CompressionStream(_destination, compressor, bufferSize: 0, preserveCompressor: false, leaveOpen: true);
        }
        catch
        {
            compressor.Dispose();
            throw;
        }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        EnsureFrame();
        _frame!.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        EnsureFrame();
        _frame!.Write(buffer);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        EnsureFrame();
        return _frame!.WriteAsync(buffer, cancellationToken);
    }

    public override void Flush()
    {
        _frame?.Flush();
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        return _frame?.FlushAsync(cancellationToken) ?? Task.CompletedTask;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _frame?.Dispose();
            _frame = null;
            _disposed = true;
        }

        base.Dispose(disposing);
    }

    private void EnsureFrame()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_frame == null)
        {
            SetLevel(_level == int.MinValue ? 3 : _level);
        }
    }
}
