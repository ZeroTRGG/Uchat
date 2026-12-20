using System.Security.Cryptography;
using System.Text;

namespace AeroChat.Services;

internal static class LocalStorageKey
{
    public static string ForDevice(string serverAddress, Guid deviceId)
    {
        return ComputeHash($"{serverAddress}\n{deviceId:N}");
    }

    public static string ForAccount(string serverAddress, string email)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();

        return ComputeHash($"{serverAddress}\n{normalizedEmail}");
    }

    private static string ComputeHash(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));

        return Convert.ToHexString(hash);
    }
}