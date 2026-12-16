using System.Security.Cryptography;
using System.Text;

namespace AeroChat.Services;

internal static class DeviceIdentity
{
    private static readonly string s_storageDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Uchat",
            "Client",
            "Devices");

    public static async Task<Guid> GetOrCreateAsync(
        string serverAddress,
        string email,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(s_storageDirectory);

        var normalizedEmail = email.Trim().ToLowerInvariant();

        var identity = $"{serverAddress}\n{normalizedEmail}";

        var fileName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));

        var filePath = Path.Combine(s_storageDirectory, $"{fileName}.id");

        if (!File.Exists(filePath))
        {
            var deviceId = Guid.NewGuid();
            var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

            try
            {
                await File.WriteAllTextAsync(
                    tempPath,
                    deviceId.ToString(),
                    cancellationToken);

                File.Move(tempPath, filePath, overwrite: false);
            }
            catch (IOException) when (File.Exists(filePath))
            {
                // Another client instance created the file.
            }
            finally
            {
                File.Delete(tempPath);
            }
        }

        var storedId = await File.ReadAllTextAsync(
            filePath,
            cancellationToken);

        if (!Guid.TryParse(storedId, out var result) ||
            result == Guid.Empty)
        {
            throw new InvalidDataException("Invalid device identifier.");
        }

        return result;
    }
}