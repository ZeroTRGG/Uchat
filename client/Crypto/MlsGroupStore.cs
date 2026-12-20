using System.Security.Cryptography;
using System.Text;
using AeroChat.Services;
using Latchkey;

namespace AeroChat.Crypto;

class MlsGroupStore
{
    private const string ServiceName = "Uchat.Client.Crypto.Storage.v1";

    private const int KeySizeBytes = 32;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;
    private const byte FormatVersion = 1;

    private const int HeaderSizeBytes = sizeof(byte) + NonceSizeBytes + TagSizeBytes;

    private readonly string _storageKey;
    private readonly string _storageDirectory;

    private readonly Lock _gate = new();

    private readonly Lazy<ILatchkey> _store = new(() => LatchkeyFactory.Create(ServiceName));

    public MlsGroupStore(string serverAddress, Guid deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverAddress);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Device identifier cannot be empty.", nameof(deviceId));
        }

        _storageKey = LocalStorageKey.ForDevice(serverAddress, deviceId);

        _storageDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Uchat",
            "Client",
            "Crypto",
            "Groups",
            _storageKey
        );
    }

    private byte[] GetOrCreateStorageKey()
    {
        var key = _store.Value.GetBytes(_storageKey);

        if (key is not null)
        {
            if (key.Length != KeySizeBytes)
            {
                CryptographicOperations.ZeroMemory(key);

                throw new CryptographicException("Invalid MLS storage key.");
            }

            return key;
        }

        if (Directory.EnumerateFiles(_storageDirectory, "*.mls").Any())
        {
            throw new CryptographicException("MLS storage key is missing.");
        }

        key = RandomNumberGenerator.GetBytes(KeySizeBytes);

        try
        {
            _store.Value.Set(_storageKey, key);

            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    private byte[] GetAssociatedData(int chatId)
    {
        var identity = FormattableString.Invariant($"Uchat.Mls.v{FormatVersion}:{_storageKey}:{chatId}");

        return Encoding.UTF8.GetBytes(identity);
    }

    private byte[] Encrypt(byte[] plaintext, byte[] key, int chatId)
    {
        var result = new byte[HeaderSizeBytes + plaintext.Length];

        result[0] = FormatVersion;

        var nonce = result.AsSpan(1, NonceSizeBytes);

        var tag = result.AsSpan(1 + NonceSizeBytes, TagSizeBytes);

        var ciphertext = result.AsSpan(HeaderSizeBytes);

        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(key, TagSizeBytes);

        aes.Encrypt(nonce, plaintext, ciphertext, tag, GetAssociatedData(chatId));

        return result;
    }

    private byte[] Decrypt(byte[] data, byte[] key, int chatId)
    {
        if (data.Length <= HeaderSizeBytes)
        {
            throw new InvalidDataException("Invalid MLS state length.");
        }

        if (data[0] != FormatVersion)
        {
            throw new InvalidDataException("Unsupported MLS state version.");
        }

        var nonce = data.AsSpan(1, NonceSizeBytes);

        var tag = data.AsSpan(1 + NonceSizeBytes, TagSizeBytes);

        var ciphertext = data.AsSpan(HeaderSizeBytes);

        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, TagSizeBytes);

        aes.Decrypt(nonce, ciphertext, tag, plaintext, GetAssociatedData(chatId));

        return plaintext;
    }

    private static void SaveFile(string filePath, byte[] data)
    {
        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data);
                file.Flush(flushToDisk: true);
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
    public Task<TResult> UpdateAsync<TResult>(int chatId, Func<byte[]?, (byte[] NewState, TResult Result)> update, CancellationToken cancellationToken = default)
    {
        return AccessAsync<TResult>(chatId, state =>
            {
                var result = update(state);

                return (result.NewState, result.Result);
            },
            true, cancellationToken);
    }

    public Task<TResult> ReadAsync<TResult>(int chatId, Func<byte[]?, TResult> read, CancellationToken cancellationToken = default)
    {
        return AccessAsync<TResult>(chatId, state => (null, read(state)), false, cancellationToken);
    }

    private Task<TResult> AccessAsync<TResult>(int chatId, Func<byte[]?, (byte[]? NewState, TResult Result)> update, bool saveChanges, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chatId);
        ArgumentNullException.ThrowIfNull(update);

        return Task.Run(() =>
        {
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(_storageDirectory);

                var lockPath = Path.Combine(_storageDirectory, "storage.lock");
                using var fileLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

                var filePath = Path.Combine(_storageDirectory, FormattableString.Invariant($"{chatId}.mls"));

                var key = GetOrCreateStorageKey();

                byte[]? currentState = null;
                byte[]? newState = null;

                try
                {
                    byte[]? encryptedState;

                    try
                    {
                        encryptedState = File.ReadAllBytes(filePath);
                    }
                    catch (FileNotFoundException)
                    {
                        encryptedState = null;
                    }

                    if (encryptedState is not null)
                    {
                        currentState = Decrypt(encryptedState, key, chatId);
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    var result = update(currentState);

                    newState = result.NewState;

                    if (!saveChanges)
                    {
                        return result.Result;
                    }


                    if (newState is null || newState.Length == 0)
                    {
                        throw new InvalidDataException("MLS state cannot be empty.");
                    }

                    var protectedState = Encrypt(newState, key, chatId);

                    SaveFile(filePath, protectedState);

                    return result.Result;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);

                    if (currentState is not null)
                    {
                        CryptographicOperations.ZeroMemory(currentState);
                    }

                    if (newState is not null)
                    {
                        CryptographicOperations.ZeroMemory(newState);
                    }
                }
            }
        }, cancellationToken);
    }
}