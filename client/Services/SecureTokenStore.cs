using System.Security.Cryptography;
using System.Text;
using Latchkey;

namespace AeroChat.Services;

internal sealed class SecureTokenStore
{
    private const string ServiceName = "Uchat.Client.Auth";

    private readonly Lazy<ILatchkey> _store = new(() => LatchkeyFactory.Create(ServiceName));

    private static string GetStorageKey(string serverAddress, Guid deviceId)
    {
        var identity = $"{serverAddress}\n{deviceId:N}";

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));

        return Convert.ToHexString(hash);
    }

    public Task SaveAsync(string serverAddress, Guid deviceId, string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

        var key = GetStorageKey(serverAddress, deviceId);

        return Task.Run(() => _store.Value.Set(key, refreshToken), cancellationToken);
    }

    public Task<string?> LoadAsync(string serverAddress, Guid deviceId, CancellationToken cancellationToken)
    {
        var key = GetStorageKey(serverAddress, deviceId);

        return Task.Run(() => _store.Value.Get(key), cancellationToken);
    }

    public Task<bool> DeleteAsync(string serverAddress, Guid deviceId, CancellationToken cancellationToken)
    {
        var key = GetStorageKey(serverAddress, deviceId);

        return Task.Run(() => _store.Value.Delete(key), cancellationToken);
    }

    public Task SaveLastAccountAsync(string serverAddress, string email, CancellationToken cancellationToken)
    {
        var key = GetStorageKey(serverAddress, Guid.Empty);

        return Task.Run(() => _store.Value.Set(key, email), cancellationToken);
    }

    public Task<string?> LoadLastAccountAsync(string serverAddress, CancellationToken cancellationToken)
    {
        var key = GetStorageKey(serverAddress, Guid.Empty);

        return Task.Run(() => _store.Value.Get(key), cancellationToken);
    }

    public Task<bool> DeleteLastAccountAsync(string serverAddress, CancellationToken cancellationToken)
    {
        var key = GetStorageKey(serverAddress, Guid.Empty);

        return Task.Run(() => _store.Value.Delete(key), cancellationToken);
    }
}
