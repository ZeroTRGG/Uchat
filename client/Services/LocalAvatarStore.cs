using System.Security.Cryptography;
using System.Text;

namespace AeroChat.Services;

/// <summary>
/// Keeps each user's chosen avatar image in the app data folder.
/// Local only for now: the server has no avatar endpoint yet.
/// </summary>
public static class LocalAvatarStore
{
    private static string Directory_ => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AeroChat", "avatars");

    private static string Key(string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())))[..16];

    /// <summary>Path of the saved avatar for this user, or null if none.</summary>
    public static string? Get(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || !Directory.Exists(Directory_))
        {
            return null;
        }

        return Directory.EnumerateFiles(Directory_, Key(email) + ".*").FirstOrDefault();
    }

    /// <summary>Copies the picked image into app data and returns the new path.</summary>
    public static string Save(string email, string sourcePath)
    {
        Remove(email);
        Directory.CreateDirectory(Directory_);
        var target = Path.Combine(Directory_, Key(email) + Path.GetExtension(sourcePath).ToLowerInvariant());
        File.Copy(sourcePath, target, overwrite: true);
        return target;
    }

    /// <summary>Stores avatar bytes downloaded from the server (a cache of the server copy).</summary>
    public static string SaveBytes(string email, byte[] bytes)
    {
        Remove(email);
        Directory.CreateDirectory(Directory_);
        var target = Path.Combine(Directory_, Key(email) + ".jpg");
        File.WriteAllBytes(target, bytes);
        return target;
    }

    public static void Remove(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || !Directory.Exists(Directory_))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(Directory_, Key(email) + ".*"))
        {
            File.Delete(file);
        }
    }
}
