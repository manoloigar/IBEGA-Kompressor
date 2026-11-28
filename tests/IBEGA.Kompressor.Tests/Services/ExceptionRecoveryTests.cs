using System.Runtime.InteropServices;
using System.Text.Json;
using IBEGA.Kompressor.Core.Exceptions;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class ExceptionRecoveryTests
{
    [Fact]
    public void FileAndCancellationErrors_AreRecoverable()
    {
        Assert.True(ExceptionRecovery.IsRecoverable(new IOException("disco")));
        Assert.True(ExceptionRecovery.IsRecoverable(new FileNotFoundException("no está")));
        Assert.True(ExceptionRecovery.IsRecoverable(new OperationCanceledException()));
        Assert.True(ExceptionRecovery.IsRecoverable(new JsonException("json")));
        Assert.True(ExceptionRecovery.IsRecoverable(new CompressionException("compresión")));
        Assert.True(ExceptionRecovery.IsRecoverable(new ValidationException("validación", "a.pdf")));
        Assert.True(ExceptionRecovery.IsRecoverable(new COMException("cancelado", unchecked((int)0x800704C7))));
        Assert.True(ExceptionRecovery.IsRecoverable(new AggregateException(new IOException("uno"), new TimeoutException())));
    }

    [Fact]
    public void ProgrammingAndRuntimeFailures_AreNotRecoverable()
    {
        Assert.False(ExceptionRecovery.IsRecoverable(new NullReferenceException()));
        Assert.False(ExceptionRecovery.IsRecoverable(new InvalidOperationException("estado")));
        Assert.False(ExceptionRecovery.IsRecoverable(new OutOfMemoryException()));
        Assert.False(ExceptionRecovery.IsRecoverable(new IOException("envuelve", new OutOfMemoryException())));
        Assert.False(ExceptionRecovery.IsRecoverable(new AggregateException(new IOException("uno"), new NullReferenceException())));
    }
}