using System.Security.Cryptography;

namespace AeroChat.Services;

public static class LocalAttachmentStore
{
    private static string StorageDirectory(int user, bool sent) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AeroChat",
        "attachments", user.ToString(), sent ? "sent" : "received"
    );

    public static async Task<string> ComputeHashAsync(string filePath)
    {
        await using var stream = File.OpenRead(filePath);

        var hash = await SHA256.HashDataAsync(stream);

        return Convert.ToHexString(hash);
    }

    public static string GetPath(int user, string fileHash, bool sent)
    {
        if (fileHash is not { Length: 64 } || !fileHash.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Invalid file hash.");
        }

        return Path.Combine(StorageDirectory(user, sent), fileHash.ToUpperInvariant());
    }

    // Copy and hash the same bytes once, even for large videos.
    public static async Task<(string Hash, string Path)> StageAsync(int user, string sourcePath)
    {
        var directory = StorageDirectory(user, sent: true);
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = File.OpenRead(sourcePath))
            await using (var output = File.Create(temp))
            {
                var buffer = new byte[81920];
                int count;
                while ((count = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
                }
            }

            var key = Convert.ToHexString(hash.GetHashAndReset());
            var destination = GetPath(user, key, sent: true);
            if (!File.Exists(destination))
            {
                File.Move(temp, destination, overwrite: true);
            }
            return (key, destination);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
