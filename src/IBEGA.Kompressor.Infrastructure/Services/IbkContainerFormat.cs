using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Contenedor IBK. El magic sigue siendo <c>IBK1</c> (familia del formato).
/// La versión de cabecera 2 autentica cada chunk AES-256-GCM con datos asociados:
/// cabecera, índice y bandera de chunk final. La versión 1 sin cifrar se sigue leyendo;
/// la versión 1 cifrada se rechaza porque no autentica el orden de los chunks.
/// </summary>
internal static class IbkContainerFormat
{
    public static ReadOnlySpan<byte> Magic => "IBK1"u8;

    public const byte CurrentVersion = 2;
    public const byte LegacyReadableVersion = 1;
    public const byte FlagEncrypted = 0x01;
    public const byte ChunkFlagFinal = 0x01;
    public const int HeaderSize = 28;
    public const int SaltSize = 16;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int ChunkPrefixSize = 5;
    public const int MinPbkdf2Iterations = 100_000;
    public const int MaxPbkdf2Iterations = 5_000_000;
    public const int DefaultPbkdf2Iterations = 600_000;
    public const int ChunkSize = 1024 * 1024;

    public static bool HasMagic(ReadOnlySpan<byte> prefix) =>
        prefix.Length >= 4 && prefix[..4].SequenceEqual(Magic);

    public static byte[] DeriveKey(string password, ReadOnlySpan<byte> salt, int iterations)
    {
        if (iterations < MinPbkdf2Iterations || iterations > MaxPbkdf2Iterations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                iterations,
                $"Iteraciones PBKDF2 fuera de rango. Se admiten entre {MinPbkdf2Iterations} y {MaxPbkdf2Iterations}.");
        }

        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            32);
    }

    public static byte[] WriteHeader(Stream output, bool encrypted, int iterations, ReadOnlySpan<byte> salt)
    {
        if (encrypted)
        {
            if (salt.Length < SaltSize)
            {
                throw new ArgumentException("La sal IBK debe tener 16 bytes.", nameof(salt));
            }

            if (iterations < MinPbkdf2Iterations || iterations > MaxPbkdf2Iterations)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(iterations),
                    iterations,
                    $"Iteraciones PBKDF2 fuera de rango. Se admiten entre {MinPbkdf2Iterations} y {MaxPbkdf2Iterations}.");
            }
        }
        else if (iterations != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations), "Un contenedor sin cifrar debe declarar cero iteraciones.");
        }

        var header = new byte[HeaderSize];
        Magic.CopyTo(header);
        header[4] = CurrentVersion;
        header[5] = encrypted ? FlagEncrypted : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(6, 4), encrypted ? iterations : 0);
        if (encrypted)
        {
            salt[..SaltSize].CopyTo(header.AsSpan(10, SaltSize));
        }

        output.Write(header);
        return header;
    }

    public static IbkHeader ReadHeader(Stream input)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        input.ReadExactly(header);
        if (!HasMagic(header))
        {
            throw new InvalidDataException("El archivo no es un contenedor IBK válido.");
        }

        var version = header[4];
        if (version != CurrentVersion && version != LegacyReadableVersion)
        {
            throw new InvalidDataException($"Versión de IBK no soportada: {version}.");
        }

        var flags = header[5];
        if ((flags & ~FlagEncrypted) != 0)
        {
            throw new InvalidDataException($"Flags de IBK no reconocidas: 0x{flags:X2}.");
        }

        if (header[26] != 0 || header[27] != 0)
        {
            throw new InvalidDataException("Los bytes reservados de la cabecera IBK no son cero.");
        }

        var encrypted = (flags & FlagEncrypted) != 0;
        var iterations = BinaryPrimitives.ReadInt32LittleEndian(header[6..10]);
        if (version == LegacyReadableVersion && encrypted)
        {
            throw new InvalidDataException(
                "Los contenedores IBK cifrados de la versión 1 no se pueden abrir: no autentican la posición de cada chunk. Vuelva a comprimir el archivo con la versión actual.");
        }

        if (encrypted)
        {
            if (iterations < MinPbkdf2Iterations || iterations > MaxPbkdf2Iterations)
            {
                throw new InvalidDataException(
                    $"Iteraciones PBKDF2 fuera de rango ({iterations}). Se admiten entre {MinPbkdf2Iterations} y {MaxPbkdf2Iterations}.");
            }
        }
        else if (iterations != 0)
        {
            throw new InvalidDataException("Un contenedor IBK sin cifrar debe declarar cero iteraciones.");
        }

        var salt = header[10..26].ToArray();
        if (!encrypted && salt.AsSpan().ContainsAnyExcept((byte)0))
        {
            throw new InvalidDataException("Un contenedor IBK sin cifrar debe llevar la sal a cero.");
        }

        return new IbkHeader(encrypted, iterations, salt, version, header.ToArray());
    }

    public static byte[] BuildChunkAad(ReadOnlySpan<byte> header, ulong index, bool final, int plainLength)
    {
        var aad = new byte[header.Length + sizeof(ulong) + 1 + sizeof(int)];
        header.CopyTo(aad);
        var offset = header.Length;
        BinaryPrimitives.WriteUInt64LittleEndian(aad.AsSpan(offset, sizeof(ulong)), index);
        offset += sizeof(ulong);
        aad[offset] = final ? ChunkFlagFinal : (byte)0;
        offset++;
        BinaryPrimitives.WriteInt32LittleEndian(aad.AsSpan(offset, sizeof(int)), plainLength);
        return aad;
    }
}

internal readonly record struct IbkHeader(
    bool Encrypted,
    int Iterations,
    byte[] Salt,
    byte Version,
    byte[] RawHeader);
