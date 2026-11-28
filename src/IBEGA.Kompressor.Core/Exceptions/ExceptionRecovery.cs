using System.Runtime.InteropServices;
using System.Text.Json;

namespace IBEGA.Kompressor.Core.Exceptions;

/// <summary>
/// Decide si un fallo de la interfaz se puede contener sin cerrar el proceso.
/// Solo son recuperables los errores de operación (archivos, cancelación, compresión).
/// Un fallo de programación o de runtime sigue siendo fatal.
/// </summary>
public static class ExceptionRecovery
{
    public static bool IsRecoverable(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (ContainsFatal(exception))
        {
            return false;
        }

        return IsBenign(exception);
    }

    private static bool ContainsFatal(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is AggregateException aggregate)
            {
                if (aggregate.InnerExceptions.Any(ContainsFatal))
                {
                    return true;
                }

                continue;
            }

            if (current is OutOfMemoryException
                or AccessViolationException
                or SEHException
                or BadImageFormatException
                or TypeInitializationException
                or InvalidProgramException
                or AppDomainUnloadedException)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBenign(Exception exception)
    {
        switch (exception)
        {
            case OperationCanceledException:
            case IOException:
            case UnauthorizedAccessException:
            case TimeoutException:
            case JsonException:
            case CompressionException:
            case ValidationException:
                return true;
            case COMException com when IsCancelledCom(com.HResult):
                return true;
            case AggregateException aggregate:
                return aggregate.InnerExceptions.Count > 0
                    && aggregate.InnerExceptions.All(IsRecoverable);
            default:
                return false;
        }
    }

    private static bool IsCancelledCom(int hresult)
        => hresult is unchecked((int)0x800704C7) or unchecked((int)0x80004004);
}
