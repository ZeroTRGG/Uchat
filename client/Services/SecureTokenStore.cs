using Latchkey;

namespace AeroChat.Services;

internal sealed class SecureTokenStore
{
    private const string ServiceName = "Uchat.Client.Auth";

    private readonly Lazy<ILatchkey> _store = new(() => LatchkeyFactory.Create(ServiceName));


    public Task SaveAsync(string serverAddress, Guid deviceId, string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

        var key = LocalStorageKey.ForDevice(serverAddress, deviceId);

        return Task.Run(() => _store.Value.Set(key, refreshToken), cancellationToken);
    }

    public Task<string?> LoadAsync(string serverAddress, Guid deviceId, CancellationToken cancellationToken)
    {
        var key = LocalStorageKey.ForDevice(serverAddress, deviceId);

        return Task.Run(() => _store.Value.Get(key), cancellationToken);
    }

    public Task<bool> DeleteAsync(string serverAddress, Guid deviceId, CancellationToken cancellationToken)
    {
        var key = LocalStorageKey.ForDevice(serverAddress, deviceId);

        return Task.Run(() => _store.Value.Delete(key), cancellationToken);
    }

    public Task SaveLastAccountAsync(string serverAddress, string email, CancellationToken cancellationToken)
    {
        var key = LocalStorageKey.ForDevice(serverAddress, Guid.Empty);

        return Task.Run(() => _store.Value.Set(key, email), cancellationToken);
    }

    public Task<string?> LoadLastAccountAsync(string serverAddress, CancellationToken cancellationToken)
    {
        var key = LocalStorageKey.ForDevice(serverAddress, Guid.Empty);

        return Task.Run(() => _store.Value.Get(key), cancellationToken);
    }

    public Task<bool> DeleteLastAccountAsync(string serverAddress, CancellationToken cancellationToken)
    {
        var key = LocalStorageKey.ForDevice(serverAddress, Guid.Empty);

        return Task.Run(() => _store.Value.Delete(key), cancellationToken);
    }
}
