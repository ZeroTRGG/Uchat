
using server.path;
using System.Security.Cryptography;

namespace server.attachments;

public class AttachmentService
{
    public string GetPath(int userId, string fileHash)
    {
        if (fileHash is not { Length: 64 } || !fileHash.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("Invalid file hash.");
        }

        return Path.Combine(ServerPaths.AttachmentsDirectory,userId.ToString(),fileHash.ToUpperInvariant());
    }

    public bool Exists(int userId, string fileHash)
    {
        var path = GetPath(userId, fileHash);

        return File.Exists(path);
    }


    public async Task SaveAsync(int userId, string fileHash, Stream fileStream, CancellationToken cancellationToken = default)
    {
        var path = GetPath(userId, fileHash);

        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, Path.GetRandomFileName());

        try
        {
            await using (var output = new FileStream( tempPath,FileMode.Create,FileAccess.Write,FileShare.None))
            {
                await fileStream.CopyToAsync(output, cancellationToken);
            }

            await using (var input = File.OpenRead(tempPath))
            {
                var hash = await SHA256.HashDataAsync(input, cancellationToken);
                var actualHash = Convert.ToHexString(hash);

                if (!actualHash.Equals(fileHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("File hash mismatch");
                }
            }

            File.Move(tempPath, path, overwrite: true);
            }
            
        finally
        {
            File.Delete(tempPath);
        }
    }


    public FileStream OpenRead(int userId, string fileHash)
    {
        var path = GetPath(userId, fileHash);
        return File.OpenRead(path);
    }

    public void Delete(int userId, string fileHash)
    {
        var path = GetPath(userId, fileHash);

        File.Delete(path);
    }
    
}
