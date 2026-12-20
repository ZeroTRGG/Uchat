using System.Security.Cryptography;
using AeroChat.Shared.Crypto;
using Microsoft.Extensions.Caching.Memory;

namespace server.Crypto;

internal sealed class MlsDeviceChallenges : IDisposable
{
    private const int MaxPendingChallenges = 4096;

    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(2);

    private readonly Lock _gate = new();

    private readonly MemoryCache _cache = new(
        new MemoryCacheOptions
        {
            SizeLimit = MaxPendingChallenges
        });

    public byte[] Create(int userId, Guid deviceId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Device identifier cannot be empty.", nameof(deviceId));
        }

        var challenge = RandomNumberGenerator.GetBytes(DeviceRegistrationProof.ChallengeSizeBytes);

        var key = (userId, deviceId, Convert.ToHexString(challenge));

        var options = new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ChallengeLifetime,
            Size = 1
        };

        lock (_gate)
        {
            _cache.Set(key, true, options);

            if (!_cache.TryGetValue(key, out _))
            {
                throw new ChallengeCapacityException();
            }
        }

        return challenge;
    }

    public bool TryConsume(int userId, Guid deviceId, byte[] challenge)
    {
        if (challenge is null || challenge.Length != DeviceRegistrationProof.ChallengeSizeBytes)
        {
            return false;
        }

        var key = (userId, deviceId, Convert.ToHexString(challenge));

        lock (_gate)
        {
            if (!_cache.TryGetValue(key, out _))
            {
                return false;
            }

            _cache.Remove(key);

            return true;
        }
    }
    public void Dispose()
    {
        _cache.Dispose();
    }
}