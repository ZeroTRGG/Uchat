using System.Security.Cryptography;
using Latchkey;
using Org.BouncyCastle.Math.EC.Rfc8032;
using AeroChat.Services;
using AeroChat.Shared.Crypto;

/// <summary>
/// Dear programmer:
/// When I wrote this code, only God and
/// I knew how it worked.
/// Now, only God knows it!
/// Therefore, if you are trying to optimize 
/// This routine and it fails (most surely),
/// Please increase this counter as a
/// Warning for the next person:
/// total_hours_wasted_here = 48
/// </summary>
namespace AeroChat.Crypto;

internal sealed class DeviceKeyStore
{
    private const string ServiceName = "Uchat.Client.Crypto.Identity.v1";
    private static readonly string s_storageDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Uchat",
        "Client",
        "Crypto",
        "Devices"
    );
    private readonly Lazy<ILatchkey> _store = new(() => LatchkeyFactory.Create(ServiceName));

    public Task<byte[]> GetOrCreatePublicKeyAsync(string serverAddress, Guid deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverAddress);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Device identifier cannot be empty.", nameof(deviceId));
        }

        return Task.Run(
            () => WithIdentityKey(serverAddress, deviceId, static (_, publicKey) => publicKey, cancellationToken),
            cancellationToken);
    }

    private TResult WithIdentityKey<TResult>(
        string serverAddress,
        Guid deviceId,
        Func<byte[], byte[], TResult> operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(s_storageDirectory);

        var storageKey = LocalStorageKey.ForDevice(serverAddress, deviceId);

        var filePath = Path.Combine(s_storageDirectory, storageKey);

        using var file = new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var privateKey = _store.Value.GetBytes(storageKey);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (privateKey is null)
            {
                if (file.Length != 0)
                {
                    throw new CryptographicException("Device private key is missing.");
                }
                privateKey = RandomNumberGenerator.GetBytes(Ed25519.SecretKeySize);

                _store.Value.Set(storageKey, privateKey);
            }

            if (privateKey.Length != Ed25519.SecretKeySize)
            {
                throw new CryptographicException("Invalid device private key.");
            }

            var publicKey = new byte[Ed25519.PublicKeySize];

            Ed25519.GeneratePublicKey(privateKey, 0, publicKey, 0);

            ValidateOrSavePublicKey(file, publicKey);

            return operation(privateKey, publicKey);
        }
        finally
        {
            if (privateKey is not null)
            {
                CryptographicOperations.ZeroMemory(privateKey);
            }
        }
    }

    private static void ValidateOrSavePublicKey(FileStream file, byte[] publicKey)
    {
        if (file.Length == 0)
        {
            file.Write(publicKey);
            file.Flush(flushToDisk: true);

            return;
        }

        if (file.Length != Ed25519.PublicKeySize)
        {
            throw new InvalidDataException("Invalid stored device public key.");
        }

        var storedPublicKey = new byte[Ed25519.PublicKeySize];
        file.ReadExactly(storedPublicKey);

        if (!CryptographicOperations.FixedTimeEquals(storedPublicKey, publicKey))
        {
            throw new CryptographicException("Device identity key mismatch.");
        }
    }

    public Task<RegisterMlsDeviceRequest> CreateRegistrationAsync(
        string serverAddress,
        int userId,
        Guid deviceId,
        byte[] challenge,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverAddress);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentNullException.ThrowIfNull(challenge);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Invalid device identifier.", nameof(deviceId));
        }

        if (challenge.Length != DeviceRegistrationProof.ChallengeSizeBytes)
        {
            throw new ArgumentException("Invalid challenge size.", nameof(challenge));
        }

        return Task.Run(
            () => WithIdentityKey(
                serverAddress,
                deviceId,
                (privateKey, publicKey) =>
                {
                    var payload = DeviceRegistrationProof.CreatePayload(userId, deviceId, publicKey, challenge);

                    var signature = new byte[Ed25519.SignatureSize];

                    Ed25519.Sign(privateKey, 0, payload, 0, payload.Length, signature, 0);

                    return new RegisterMlsDeviceRequest
                    {
                        IdentityPublicKey = publicKey,
                        Challenge = challenge,
                        Signature = signature
                    };
                },
                cancellationToken),
            cancellationToken
        );
    }

    public Task<byte[]> SignKeyPackageAsync(string serverAddress, int userId, Guid deviceId, byte[] publicPackage, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverAddress);

        var payload = KeyPackageProof.CreatePayload(userId, deviceId, publicPackage);

        return Task.Run(
            () => WithIdentityKey(
                serverAddress,
                deviceId,
                (privateKey, _) =>
                {
                    var signature = new byte[Ed25519.SignatureSize];

                    Ed25519.Sign(privateKey, 0, payload, 0, payload.Length, signature, 0);

                    return signature;
                },
                cancellationToken),
            cancellationToken);
    }

    public Task<byte[]> SignInvitationAsync(string serverAddress, Guid deviceId, byte[] invitation, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverAddress);

        var payload = MlsInvitationProof.CreatePayload(invitation);

        return Task.Run(
            () => WithIdentityKey(serverAddress, deviceId, (privateKey, _) =>
                {
                    var signature = new byte[Ed25519.SignatureSize];

                    Ed25519.Sign(privateKey, 0, payload, 0, payload.Length, signature, 0);

                    return signature;
                },
                cancellationToken),
            cancellationToken);
    }

    public Task<byte[]> SignGroupUpdateAsync(string serverAddress, Guid deviceId, byte[] update, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverAddress);

        var payload = MlsGroupUpdateProof.CreatePayload(update);

        return Task.Run(
            () => WithIdentityKey(serverAddress, deviceId, (privateKey, _) =>
                {
                    var signature = new byte[Ed25519.SignatureSize];

                    Ed25519.Sign(privateKey, 0, payload, 0, payload.Length, signature, 0);

                    return signature;
                },
                cancellationToken),
            cancellationToken
        );
    }
}