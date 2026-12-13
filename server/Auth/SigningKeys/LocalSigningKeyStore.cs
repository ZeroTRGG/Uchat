using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;

namespace server.Auth.SigningKeys;

internal sealed class LocalSigningKeyStore(IDataProtectionProvider dataProtectionProvider, string? storageDirectory = null)
{
    private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector("Uchat.Jwt.SigningKeys.v1");
    private static readonly string s_defaultStorageDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Uchat",
        "Server",
        "Security"
    );

    private readonly string _filePath = Path.Combine(storageDirectory ?? s_defaultStorageDirectory, "signing-keys.dat");

    public async Task<List<SigningKey>> LoadAsync(CancellationToken cancellationToken)
    {
        var encryptedData = await File.ReadAllBytesAsync(_filePath, cancellationToken);

        var decryptedData = _protector.Unprotect(encryptedData);

        return JsonSerializer.Deserialize<List<SigningKey>>(decryptedData) ?? throw new InvalidDataException("Invalid signing key store.");
    }

    public async Task SaveAsync(IReadOnlyCollection<SigningKey> keys, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);

        var serializedData = JsonSerializer.SerializeToUtf8Bytes(keys);

        var protectedData = _protector.Protect(serializedData);

        var tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllBytesAsync(tempPath, protectedData, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}