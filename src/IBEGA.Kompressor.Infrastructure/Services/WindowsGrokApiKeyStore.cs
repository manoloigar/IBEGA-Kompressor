using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// La variable XAI_API_KEY gana. Si no está, se usa el Administrador de credenciales
/// de Windows y, en último caso, un archivo cifrado con DPAPI.
/// La clave no se escribe en logs ni en settings.json.
/// </summary>
public sealed class WindowsGrokApiKeyStore : IGrokApiKeyStore
{
    public const string EnvironmentVariable = "XAI_API_KEY";
    public const string DefaultCredentialTarget = "IBEGA.Kompressor/XAI_API_KEY";

    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;

    private static readonly byte[] Entropy = "IBEGA.Kompressor.XAI.v1"u8.ToArray();

    private readonly string _dpapiPath;
    private readonly string _credentialTarget;
    private readonly IGrokEnvironment _environment;

    public WindowsGrokApiKeyStore()
        : this(DefaultDpapiPath(), DefaultCredentialTarget, new ProcessGrokEnvironment())
    {
    }

    internal WindowsGrokApiKeyStore(string dpapiFilePath, string credentialTarget, IGrokEnvironment environment)
    {
        _dpapiPath = dpapiFilePath;
        _credentialTarget = credentialTarget;
        _environment = environment;
    }

    public string EnvironmentVariableName => EnvironmentVariable;

    public bool HasEnvironmentKey => !string.IsNullOrWhiteSpace(ReadEnvironmentKey());

    public bool HasStoredKey => TryReadCredential(_credentialTarget) is not null || DpapiFileExists();

    public bool HasApiKey => !string.IsNullOrWhiteSpace(GetApiKey());

    public string? GetApiKey()
    {
        var fromEnvironment = ReadEnvironmentKey();
        if (fromEnvironment is not null)
        {
            return fromEnvironment;
        }

        var fromCredentialManager = TryReadCredential(_credentialTarget);
        if (fromCredentialManager is not null)
        {
            return fromCredentialManager;
        }

        return TryReadDpapi();
    }

    public void SaveApiKey(string apiKey)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        var trimmed = apiKey.Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("La clave de xAI está vacía.", nameof(apiKey));
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException(
                "Guardar la clave de xAI requiere Windows (Administrador de credenciales o DPAPI).");
        }

        var saved = false;
        try
        {
            saved = TryWriteCredential(_credentialTarget, trimmed);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            saved = false;
        }

        try
        {
            WriteDpapi(trimmed);
            saved = true;
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException
            or CryptographicException
            or IOException
            or UnauthorizedAccessException)
        {
            if (!saved)
            {
                throw new InvalidOperationException("No se pudo guardar la clave de xAI en este equipo.", ex);
            }
        }

        if (!saved)
        {
            throw new InvalidOperationException("No se pudo guardar la clave de xAI en este equipo.");
        }
    }

    public void ClearStoredApiKey()
    {
        TryDeleteCredential(_credentialTarget);
        if (!File.Exists(_dpapiPath))
        {
            return;
        }

        try
        {
            File.Delete(_dpapiPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("No se pudo quitar la clave guardada.", ex);
        }
    }

    public static string DefaultDpapiPath()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IBEGA-Kompressor",
            "xai-key.bin");

    private string? ReadEnvironmentKey()
    {
        var value = _environment.GetVariable(EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }

    private bool DpapiFileExists()
    {
        try
        {
            return File.Exists(_dpapiPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void WriteDpapi(string secret)
    {
        var plain = Encoding.UTF8.GetBytes(secret);
        try
        {
            var protectedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            var directory = Path.GetDirectoryName(_dpapiPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(_dpapiPath, protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private string? TryReadDpapi()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(_dpapiPath))
        {
            return null;
        }

        try
        {
            var protectedBytes = File.ReadAllBytes(_dpapiPath);
            var plain = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var value = Encoding.UTF8.GetString(plain).Trim();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception ex) when (ex is CryptographicException
            or IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static bool TryWriteCredential(string target, string secret)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocCoTaskMem(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new CredentialWrite
            {
                Type = CredTypeGeneric,
                TargetName = target,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = Environment.UserName,
                Comment = "IBEGA Kompressor xAI"
            };

            if (!CredWrite(ref credential, 0))
            {
                return false;
            }

            // Si el blob no se lee igual, el almacén de credenciales no es fiable y se descarta.
            var readBack = TryReadCredential(target);
            if (!string.Equals(readBack, secret, StringComparison.Ordinal))
            {
                TryDeleteCredential(target);
                return false;
            }

            return true;
        }
        finally
        {
            Marshal.FreeCoTaskMem(blob);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static string? TryReadCredential(string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        if (!CredRead(target, CredTypeGeneric, 0, out var pointer))
        {
            return null;
        }

        try
        {
            var credential = Marshal.PtrToStructure<CredentialRead>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return null;
            }

            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            try
            {
                var value = Encoding.Unicode.GetString(bytes).TrimEnd('\0').Trim();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException
            or EntryPointNotFoundException
            or PlatformNotSupportedException
            or ArgumentException)
        {
            return null;
        }
        finally
        {
            CredFree(pointer);
        }
    }

    private static void TryDeleteCredential(string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            CredDelete(target, CredTypeGeneric, 0);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            // En un equipo sin advapi32 no hay credencial que borrar.
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CredentialWrite
    {
        public uint Flags;
        public uint Type;
        public string? TargetName;
        public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CredentialRead
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

#pragma warning disable SYSLIB1054 // Cred* no tiene un equivalente manejado. La clave no se registra.
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredWrite(ref CredentialWrite credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredRead(string target, uint type, uint reservedFlag, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree", SetLastError = true)]
    private static extern void CredFree(IntPtr credential);
#pragma warning restore SYSLIB1054
}
