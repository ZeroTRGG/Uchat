using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Options;

namespace server.Auth.SigningKeys;

internal sealed class SigningKeyProvider(
    TimeProvider timeProvider,
    LocalSigningKeyStore keyStore, IOptions<JwtOptions> options)
{
    private const int KeySizeBytes = 32;
    private Dictionary<string, SigningKey> _keys = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private SigningKey GenerateKey()
    {
        return new SigningKey
        {
            KeyId = Guid.NewGuid().ToString("N"),
            Secret = RandomNumberGenerator.GetBytes(KeySizeBytes),
            Status = SigningKeyStatus.Active,
            CreatedAt = timeProvider.GetUtcNow().UtcDateTime
        };
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        List<SigningKey> keys;

        try
        {
            keys = await keyStore.LoadAsync(cancellationToken);
        }
        catch (DirectoryNotFoundException)
        {
            keys = [GenerateKey()];

            await keyStore.SaveAsync(keys, cancellationToken);
        }

        ValidateKeys(keys);

        Volatile.Write(ref _keys, keys.ToDictionary(key => key.KeyId));
    }

    private static void ValidateKeys(
    IReadOnlyCollection<SigningKey> keys)
    {
        var uniqueIds = new HashSet<string>();
        var activeCount = 0;

        foreach (var key in keys)
        {
            if (key is null ||
            string.IsNullOrWhiteSpace(key.KeyId) ||
            !uniqueIds.Add(key.KeyId) ||
            key.Secret?.Length != KeySizeBytes)
            {
                throw new InvalidDataException("Invalid signing key.");
            }
            switch (key.Status)
            {
                case SigningKeyStatus.Active when key.RetiredAt is null && key.RevokedAt is null:
                    activeCount++;
                    break;

                case SigningKeyStatus.Retired when key.RetiredAt is not null && key.RevokedAt is null:
                    break;

                case SigningKeyStatus.Revoked when key.RevokedAt is not null:
                    break;

                default:
                    throw new InvalidDataException("Invalid signing key state.");
            }
        }

        if (activeCount != 1)
        {
            throw new InvalidDataException("Invalid signing key store.");
        }
    }

    public SigningCredentials GetSigningCredentials()
    {
        var keys = Volatile.Read(ref _keys);

        var activeKey = keys.Values.Single(key => key.Status == SigningKeyStatus.Active);

        var securityKey = new SymmetricSecurityKey(activeKey.Secret)
        {
            KeyId = activeKey.KeyId
        };

        return new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);
    }

    public SecurityKey? ResolveKey(string? keyId)
    {
        var keys = Volatile.Read(ref _keys);

        if (string.IsNullOrWhiteSpace(keyId) || !keys.TryGetValue(keyId, out var key)) return null;

        var now = timeProvider.GetUtcNow().UtcDateTime;


        if (!CanValidate(key, now))
        {
            return null;
        }

        return new SymmetricSecurityKey(key.Secret)
        {
            KeyId = key.KeyId
        };
    }

    public async Task RotateAsync(CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken);

        try
        {
            var currentKeys = Volatile.Read(ref _keys);

            var activeKey = currentKeys.Values.Single(key => key.Status == SigningKeyStatus.Active);

            var now = timeProvider.GetUtcNow().UtcDateTime;

            if (now < activeKey.CreatedAt.Add(options.Value.KeyRotationInterval))
            {
                return;
            }

            var updatedKeys = new Dictionary<string, SigningKey>(currentKeys);

            var retiredKey = new SigningKey
            {
                KeyId = activeKey.KeyId,
                Secret = activeKey.Secret,
                CreatedAt = activeKey.CreatedAt,
                Status = SigningKeyStatus.Retired,
                RetiredAt = now
            };

            updatedKeys[retiredKey.KeyId] = retiredKey;

            var newKey = GenerateKey();

            updatedKeys.Add(newKey.KeyId, newKey);

            await PublishKeysAsync(updatedKeys, cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task PublishKeysAsync(
    Dictionary<string, SigningKey> updatedKeys,
    CancellationToken cancellationToken)
    {
        ValidateKeys(updatedKeys.Values);

        await keyStore.SaveAsync(
            updatedKeys.Values, cancellationToken);

        Volatile.Write(ref _keys, updatedKeys);
    }

    private bool CanValidate(SigningKey key, DateTime now)
    {
        var validationWindow = options.Value.AccessTokenLifetime
            + options.Value.ClockSkew;

        return key.Status switch
        {
            SigningKeyStatus.Active => true,

            SigningKeyStatus.Retired =>
                key.RetiredAt is not null &&
                now < key.RetiredAt.Value.Add(validationWindow),

            _ => false
        };
    }

    public async Task RevokeAsync(
    string keyId,
    CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken);

        try
        {
            var currentKeys = Volatile.Read(ref _keys);

            if (!currentKeys.TryGetValue(keyId, out var key))
            {
                throw new KeyNotFoundException("Signing key not found.");
            }

            if (key.Status == SigningKeyStatus.Revoked)
            {
                return;
            }

            var updatedKeys = new Dictionary<string, SigningKey>(currentKeys);

            updatedKeys[keyId] = new SigningKey
            {
                KeyId = key.KeyId,
                Secret = key.Secret,
                CreatedAt = key.CreatedAt,
                RetiredAt = key.RetiredAt,
                RevokedAt = timeProvider.GetUtcNow().UtcDateTime,
                Status = SigningKeyStatus.Revoked
            };

            if (key.Status == SigningKeyStatus.Active)
            {
                var newKey = GenerateKey();

                updatedKeys.Add(newKey.KeyId, newKey);
            }

            await PublishKeysAsync(updatedKeys, cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task CleanupAsync(CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken);

        try
        {
            var currentKeys = Volatile.Read(ref _keys);

            var now = timeProvider.GetUtcNow().UtcDateTime;

            var updatedKeys = currentKeys.Values
                .Where(key => CanValidate(key, now))
                .ToDictionary(key => key.KeyId);

            if (updatedKeys.Count == currentKeys.Count)
            {
                return;
            }

            await PublishKeysAsync(updatedKeys, cancellationToken);

        }
        finally
        {
            _writeLock.Release();
        }
    }
}