using System.Security.Cryptography;
using System.Text;
using AeroChat.Shared.Crypto;
using Latchkey;

namespace AeroChat.Crypto;

internal sealed class DeviceTrustStore(string serverAddress, Guid localDeviceId)
{
    private const string ServiceName = "Uchat.Client.Crypto.Trust.v1";

    private const int PublicKeySizeBytes = 32;

    private static readonly SemaphoreSlim s_gate = new(1, 1);

    private readonly Lazy<ILatchkey> _store = new(() => LatchkeyFactory.Create(ServiceName));

    private string GetStorageKey(int userId, Guid deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverAddress);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);

        if (deviceId == Guid.Empty || localDeviceId == Guid.Empty)
        {
            throw new ArgumentException("Invalid device identifier.");
        }

        var identity = FormattableString.Invariant($"{serverAddress}\n{localDeviceId:N}\n{userId}\n{deviceId:N}");

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    public async Task<byte[]?> GetTrustedKeyAsync(int userId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        var storageKey = GetStorageKey(userId, deviceId);

        var publicKey = await _store.Value.GetBytesAsync(storageKey, cancellationToken);

        if (publicKey is not null && publicKey.Length != PublicKeySizeBytes)
        {
            throw new InvalidDataException("Invalid stored identity key.");
        }

        return publicKey;
    }

    public async Task TrustOrVerifyAsync(MlsDeviceResponse device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        if (device.IdentityPublicKey?.Length != PublicKeySizeBytes)
        {
            throw new CryptographicException("Invalid device identity key.");
        }

        var storageKey = GetStorageKey(device.UserId, device.DeviceId);

        await s_gate.WaitAsync(cancellationToken);

        try
        {
            var existingKey = await GetTrustedKeyAsync(device.UserId, device.DeviceId, cancellationToken);

            if (existingKey is null)
            {
                await _store.Value.SetAsync(storageKey, device.IdentityPublicKey, cancellationToken);

                return;
            }

            if (!CryptographicOperations.FixedTimeEquals(existingKey, device.IdentityPublicKey))
            {
                throw new CryptographicException("Device identity key has changed.");
            }
        }
        finally
        {
            s_gate.Release();
        }
    }
}