using System.Security.Cryptography;
using AeroChat.Services;
using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using DotnetMls.Types;
using Latchkey;

namespace AeroChat.Crypto;

internal sealed class MlsKeyPackageStore
{
    private const string ServiceName = "Uchat.Client.Crypto.KeyPackages.v1";

    private const int PrivateKeySizeBytes = 32;
    private const int PrivateKeysSizeBytes = PrivateKeySizeBytes * 3;
    private const int ReferenceHexLength = 64;
    private const int MaxStorageEntrySizeBytes = 2560; // taken from Windows. Unknown if the same with Linux/macOS

    private readonly string _storageKey;
    private readonly Guid _deviceId;
    private readonly TimeProvider _timeProvider;

    private readonly Lazy<ILatchkey> _store = new(() => LatchkeyFactory.Create(ServiceName));

    public MlsKeyPackageStore(string serverAddress, Guid deviceId, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverAddress);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Device identifier cannot be empty.", nameof(deviceId));
        }

        _deviceId = deviceId;
        _timeProvider = timeProvider;

        _storageKey = LocalStorageKey.ForDevice(serverAddress, deviceId);
    }

    private string GetStorageName(string reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);

        if (reference.Length != ReferenceHexLength || !reference.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("Invalid KeyPackage reference.", nameof(reference));
        }

        return $"{_storageKey}.{reference.ToUpperInvariant()}";
    }

    private static byte[] Serialize(MlsKeyPackage package)
    {
        if (package.SigningPrivateKey.Length != PrivateKeySizeBytes ||
            package.InitPrivateKey.Length != PrivateKeySizeBytes ||
            package.HpkePrivateKey.Length != PrivateKeySizeBytes)
        {
            throw new CryptographicException("Invalid MLS private key length.");
        }

        var publicPackage = package.ExportPublic();

        if (publicPackage.Length > MaxStorageEntrySizeBytes - PrivateKeysSizeBytes)
        {
            throw new InvalidDataException("MLS KeyPackage exceeds the storage size limit.");
        }

        var data = new byte[PrivateKeysSizeBytes + publicPackage.Length];
        package.SigningPrivateKey.CopyTo(data, 0);

        package.InitPrivateKey.CopyTo(data, PrivateKeySizeBytes);

        package.HpkePrivateKey.CopyTo(data, PrivateKeySizeBytes * 2);

        publicPackage.CopyTo(data, PrivateKeysSizeBytes);

        return data;
    }

    private static MlsKeyPackage Deserialize(byte[] data, string reference)
    {
        if (data.Length <= PrivateKeysSizeBytes || data.Length > MaxStorageEntrySizeBytes)
        {
            throw new InvalidDataException("Invalid stored KeyPackage length.");
        }


        var publicData = data[PrivateKeysSizeBytes..];

        var reader = new TlsReader(publicData);

        var package = KeyPackage.ReadFrom(reader);

        if (!reader.IsEmpty)
        {
            throw new InvalidDataException("Unexpected trailing KeyPackage data.");
        }

        var cipherSuite = new CipherSuite0x0001();

        MlsGroup.ValidateKeyPackage(cipherSuite, package);

        var computedReference = KeyPackageRef.Compute(cipherSuite, publicData);

        var actualReference = Convert.ToHexString(computedReference.Value);

        if (!string.Equals(actualReference, reference, StringComparison.OrdinalIgnoreCase))
        {
            throw new CryptographicException("MLS KeyPackage reference mismatch.");
        }

        var lifetime = package.LeafNode.Lifetime ?? throw new InvalidDataException("Missing KeyPackage lifetime.");

        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(checked((long)lifetime.NotAfter));

        var signingPrivateKey = data[..PrivateKeySizeBytes];

        var initPrivateKey = data[PrivateKeySizeBytes..(PrivateKeySizeBytes * 2)];

        var hpkePrivateKey = data[(PrivateKeySizeBytes * 2)..PrivateKeysSizeBytes];

        return new MlsKeyPackage(actualReference, expiresAt, package, signingPrivateKey, initPrivateKey, hpkePrivateKey);
    }

    public async Task<(string Reference, byte[] PublicPackage, DateTimeOffset ExpiresAt)>
        CreateAndSaveAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var package = MlsKeyPackage.Create(_deviceId, _timeProvider);

        var storageName = GetStorageName(package.Reference);

        var data = Serialize(package);

        try
        {
            await _store.Value.SetAsync(storageName, data, cancellationToken);

            return (package.Reference, package.ExportPublic(), package.ExpiresAt);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public async Task<MlsKeyPackage?> LoadAsync(string reference, CancellationToken cancellationToken = default)
    {
        var storageName = GetStorageName(reference);

        var data = await _store.Value.GetBytesAsync(storageName, cancellationToken);

        if (data is null)
        {
            return null;
        }

        try
        {
            return Deserialize(data, reference);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public async Task<bool> DeleteAsync(string reference, CancellationToken cancellationToken = default)
    {
        var storageName = GetStorageName(reference);

        return await _store.Value.DeleteAsync(storageName, cancellationToken);
    }
}