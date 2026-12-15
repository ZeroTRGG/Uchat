namespace server.Avatars;

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

using server.path;

public class AvatarService
{
    const int compressNumber = 85;

    private static string GetAvatarPath(int id, bool isGroup)
    {
        string directory;

        if (isGroup)
        {
            directory = ServerPaths.GroupAvatarsDirectory;
        }
        else
        {
            directory = ServerPaths.AvatarsDirectory;
        }

        return Path.Combine(directory, $"{id}.webp");
    }

    public static string? GetAvatarUrl(int id, bool isGroup)
    {
        if (!File.Exists(GetAvatarPath(id, isGroup)))
        {
            return null;
        }

        if (isGroup)
        {
            return $"/chats/{id}/avatar";
        }
        else
        {
            return $"/users/{id}/avatar";
        }
    }


    public async Task SaveAvatarAsync(int userId, Stream file,bool isGroup)
    {
        var filePath = GetAvatarPath(userId,isGroup);

        using var image = await Image.LoadAsync(file);

        image.Mutate(x => x
            .AutoOrient()
            .Resize(new ResizeOptions
            {
                Size = new Size(512, 512),
                Mode = ResizeMode.Crop
            }));


        await image.SaveAsWebpAsync(filePath, new WebpEncoder
        {
            Quality = compressNumber
        });
    }

    public async Task<byte[]?> GetAvatarAsync(int userId,bool isGroup)
    {
        var filePath = GetAvatarPath(userId,isGroup);

        if (!File.Exists(filePath))
            return null;

        return await File.ReadAllBytesAsync(filePath);
    }


    public void DeleteAvatar(int userId,bool isGroup)
    {
        var filePath = GetAvatarPath(userId, isGroup);
        File.Delete(filePath);
    }

}