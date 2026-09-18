using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Formato contenedor IBK1: cabecera fija + payload Zstd (opcionalmente AES-256-GCM por chunks).
/// </summary>
internal static class IbkContainerFormat
{
    public static ReadOnlySpan<byte> Magic => "IBK1"u8;

    public const byte Version = 1;
    public const byte FlagEncrypted = 0x01;
    public const int HeaderSize = 28;
    public const int SaltSize = 16;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int DefaultPbkdf2Iterations = 210_000;
    public const int ChunkSize = 1024 * 1024;

    public static bool HasMagic(ReadOnlySpan<byte> prefix) =>
        prefix.Length >= 4 && prefix[..4].SequenceEqual(Magic);

    public static byte[] DeriveKey(string password, ReadOnlySpan<byte> salt, int iterations)
    {
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            32);
    }

    public static void WriteHeader(Stream output, bool encrypted, int iterations, ReadOnlySpan<byte> salt)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        Magic.CopyTo(header);
        header[4] = Version;
        header[5] = encrypted ? FlagEncrypted : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(header[6..10], encrypted ? iterations : 0);
        if (encrypted)
        {
            salt[..SaltSize].CopyTo(header[10..26]);
        }
        else
        {
            header[10..26].Clear();
        }
        header[26] = 0;
        header[27] = 0;
        output.Write(header);
    }

    public static IbkHeader ReadHeader(Stream input)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        input.ReadExactly(header);
        if (!HasMagic(header))
        {
            throw new InvalidDataException("El archivo no es un contenedor IBK válido.");
        }

        if (header[4] != Version)
        {
            throw new InvalidDataException($"Versión de IBK no soportada: {header[4]}.");
        }

        var encrypted = (header[5] & FlagEncrypted) != 0;
        var iterations = BinaryPrimitives.ReadInt32LittleEndian(header[6..10]);
        var salt = header[10..26].ToArray();
        return new IbkHeader(encrypted, iterations, salt);
    }

    public static async Task CopyEncryptedAsync(
        Stream plaintext,
        Stream output,
        byte[] key,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[ChunkSize];
        using var aes = new AesGcm(key, TagSize);

        int read;
        while ((read = await plaintext.ReadAsync(buffer.AsMemory(0, ChunkSize), cancellationToken).ConfigureAwait(false)) > 0)
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var ciphertext = new byte[read];
            var tag = new byte[TagSize];
            aes.Encrypt(nonce, buffer.AsSpan(0, read), ciphertext, tag);

            var lengthBytes = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(lengthBytes, read);
            await output.WriteAsync(lengthBytes, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(nonce, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(ciphertext, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(tag, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task CopyDecryptedAsync(
        Stream input,
        Stream plaintext,
        byte[] key,
        CancellationToken cancellationToken)
    {
        using var aes = new AesGcm(key, TagSize);
        var lengthBuffer = new byte[4];

        while (true)
        {
            var read = await input.ReadAsync(lengthBuffer.AsMemory(0, 4), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (read < 4)
            {
                throw new InvalidDataException("Chunk cifrado IBK truncado.");
            }

            var plainLength = BinaryPrimitives.ReadInt32LittleEndian(lengthBuffer);
            if (plainLength <= 0 || plainLength > ChunkSize)
            {
                throw new InvalidDataException("Chunk cifrado IBK inválido.");
            }

            var nonce = new byte[NonceSize];
            var ciphertext = new byte[plainLength];
            var tag = new byte[TagSize];
            await input.ReadExactlyAsync(nonce, cancellationToken).ConfigureAwait(false);
            await input.ReadExactlyAsync(ciphertext, cancellationToken).ConfigureAwait(false);
            await input.ReadExactlyAsync(tag, cancellationToken).ConfigureAwait(false);

            var plain = new byte[plainLength];
            try
            {
                aes.Decrypt(nonce, ciphertext, tag, plain);
            }
            catch (CryptographicException)
            {
                throw new InvalidDataException("No se pudo descifrar el contenedor. Contraseña incorrecta o archivo dañado.");
            }

            await plaintext.WriteAsync(plain, cancellationToken).ConfigureAwait(false);
        }
    }
}

internal readonly record struct IbkHeader(bool Encrypted, int Iterations, byte[] Salt);
