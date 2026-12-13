using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;

namespace server.Auth.SigningKeys;

internal sealed class LocalSigningKeyStore(
    IDataProtectionProvider dataProtectionProvider)
{
    private readonly IDataProtector _protector =
        dataProtectionProvider.CreateProtector("Uchat.Jwt.SigningKeys.v1");
    private static readonly string s_storageDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Uchat",
        "Server",
        "Security");

    private static readonly string s_filePath = Path.Combine(
        s_storageDirectory,
        "signing-keys.dat");

    public async Task<List<SigningKey>> LoadAsync(
    CancellationToken cancellationToken)
    {
        var encryptedData = await File.ReadAllBytesAsync(
            s_filePath, cancellationToken);

        var decryptedData = _protector.Unprotect(encryptedData);

        return JsonSerializer.Deserialize<List<SigningKey>>(decryptedData) ?? throw new InvalidDataException("Invalid signing key store.");
    }

    public async Task SaveAsync(
    IReadOnlyCollection<SigningKey> keys,
    CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(s_storageDirectory);

        var serializedData = JsonSerializer.SerializeToUtf8Bytes(keys);

        var protectedData = _protector.Protect(serializedData);

        var tempPath = $"{s_filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllBytesAsync(tempPath, protectedData, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            File.Move(tempPath, s_filePath, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}