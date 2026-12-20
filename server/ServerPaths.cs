using System;
using System.Text;

namespace server.path;

public static class ServerPaths
{
    public static readonly string StorageDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Uchat",
        "Server");

    public static readonly string AvatarsDirectory = Path.Combine(StorageDirectory, "Avatars");
    public static readonly string GroupAvatarsDirectory = Path.Combine(AvatarsDirectory, "Groups");

    public static readonly string AttachmentsDirectory = Path.Combine(StorageDirectory, "Attachments");



    public static void Initialize()
    {
        Directory.CreateDirectory(AvatarsDirectory);
        Directory.CreateDirectory(GroupAvatarsDirectory);
        Directory.CreateDirectory(AttachmentsDirectory);

    }
}