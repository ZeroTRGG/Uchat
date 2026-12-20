using System.Buffers.Binary;
using System.Security.Cryptography;

namespace AeroChat.Crypto;

internal sealed record EncryptedAttachmentInfo(
    Guid FileId,
    byte[] Key,
    long OriginalSize,
    long EncryptedSize,
    string EncryptedHash
);

internal static class AttachmentCryptoService
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int ChunkSize = 1024 * 1024;

    private const long MaxEncryptedSize = 500_000_000;

    public static async Task<EncryptedAttachmentInfo> EncryptAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
    {
        await using var input = File.OpenRead(sourcePath);

        var originalSize = input.Length;
        var encryptedSize = GetEncryptedSize(originalSize);

        var fileId = Guid.NewGuid();
        var key = RandomNumberGenerator.GetBytes(KeySize);

        var plaintext = new byte[ChunkSize];
        var ciphertext = new byte[ChunkSize];
        var tag = new byte[TagSize];

        var completed = false;
        var created = false;

        try
        {
            using var aes = new AesGcm(key, TagSize);
            using var hash = IncrementalHash.CreateHash(
                HashAlgorithmName.SHA256);

            await using (var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true))
            {
                created = true;

                long remaining = originalSize;
                long chunkIndex = 0;

                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var count = (int)Math.Min(remaining, ChunkSize);

                    await input.ReadExactlyAsync(plaintext.AsMemory(0, count), cancellationToken);

                    var nonce = CreateNonce(chunkIndex);

                    var associatedData = CreateAssociatedData(fileId, chunkIndex, originalSize);

                    aes.Encrypt(nonce, plaintext.AsSpan(0, count), ciphertext.AsSpan(0, count), tag, associatedData);

                    await output.WriteAsync(ciphertext.AsMemory(0, count), cancellationToken);
                    await output.WriteAsync(tag, cancellationToken);

                    hash.AppendData(ciphertext, 0, count);
                    hash.AppendData(tag);

                    remaining -= count;
                    chunkIndex++;
                }

                if (input.Length != originalSize)
                {
                    throw new IOException("Source file size changed during encryption.");
                }
            }

            var encryptedHash = Convert.ToHexString(hash.GetHashAndReset());

            var result = new EncryptedAttachmentInfo(fileId, key, originalSize, encryptedSize, encryptedHash);

            completed = true;

            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);

            if (!completed)
            {
                CryptographicOperations.ZeroMemory(key);

                if (created)
                {
                    File.Delete(destinationPath);
                }
            }
        }
    }

    public static async Task DecryptAsync(string sourcePath, string destinationPath, EncryptedAttachmentInfo info, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(info);

        if (info.FileId == Guid.Empty || info.Key is not { Length: KeySize } || info.EncryptedHash is not { Length: 64 })
        {
            throw new InvalidDataException("Invalid attachment metadata.");
        }

        var expectedSize = GetEncryptedSize(info.OriginalSize);

        await using var input = File.OpenRead(sourcePath);

        if (input.Length != expectedSize || info.EncryptedSize != expectedSize)
        {
            throw new InvalidDataException("Invalid encrypted attachment size.");
        }

        using var aes = new AesGcm(info.Key, TagSize);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var plaintext = new byte[ChunkSize];
        var ciphertext = new byte[ChunkSize];
        var tag = new byte[TagSize];

        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";

        var created = false;

        try
        {
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true))
            {
                created = true;

                long remaining = info.OriginalSize;
                long chunkIndex = 0;

                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var count = (int)Math.Min(remaining, ChunkSize);

                    await input.ReadExactlyAsync(ciphertext.AsMemory(0, count), cancellationToken);

                    await input.ReadExactlyAsync(tag, cancellationToken);

                    hash.AppendData(ciphertext, 0, count);
                    hash.AppendData(tag);

                    var nonce = CreateNonce(chunkIndex);

                    var associatedData = CreateAssociatedData(info.FileId, chunkIndex, info.OriginalSize);

                    aes.Decrypt(nonce, ciphertext.AsSpan(0, count), tag, plaintext.AsSpan(0, count), associatedData);

                    await output.WriteAsync(plaintext.AsMemory(0, count), cancellationToken);

                    remaining -= count;
                    chunkIndex++;
                }

                if (input.Position != input.Length)
                {
                    throw new InvalidDataException("Unexpected attachment data.");
                }
            }

            var actualHash = Convert.ToHexString(hash.GetHashAndReset());

            if (!string.Equals(actualHash, info.EncryptedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new CryptographicException("Attachment hash mismatch.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);

            if (created)
            {
                File.Delete(tempPath);
            }
        }
    }

    internal static long GetEncryptedSize(long originalSize)
    {
        if (originalSize <= 0 || originalSize > MaxEncryptedSize)
        {
            throw new InvalidDataException("Invalid attachment size.");
        }

        var chunkCount = (originalSize + ChunkSize - 1) / ChunkSize;

        var encryptedSize = originalSize + chunkCount * TagSize;

        if (encryptedSize > MaxEncryptedSize)
        {
            throw new InvalidDataException("Encrypted attachment is too large.");
        }

        return encryptedSize;
    }

    private static byte[] CreateNonce(long chunkIndex)
    {
        var nonce = new byte[NonceSize];

        BinaryPrimitives.WriteInt64BigEndian(nonce.AsSpan(4), chunkIndex);

        return nonce;
    }

    private static byte[] CreateAssociatedData(Guid fileId, long chunkIndex, long originalSize)
    {
        var domain = "Uchat.Attachment.v1"u8;

        var data = new byte[domain.Length + 16 + sizeof(long) * 2];

        domain.CopyTo(data);

        var offset = domain.Length;

        fileId.TryWriteBytes(data.AsSpan(offset, 16));

        offset += 16;

        BinaryPrimitives.WriteInt64BigEndian(data.AsSpan(offset), chunkIndex);

        offset += sizeof(long);

        BinaryPrimitives.WriteInt64BigEndian(data.AsSpan(offset), originalSize);

        return data;
    }
}