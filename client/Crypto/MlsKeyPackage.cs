using System.Security.Cryptography;
using System.Text;
using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using DotnetMls.Types;

namespace AeroChat.Crypto;

internal sealed class MlsKeyPackage : IDisposable
{
    private static readonly TimeSpan PackageLifetime = TimeSpan.FromDays(7);
    public string Reference { get; }

    public DateTimeOffset ExpiresAt { get; }

    internal KeyPackage Package { get; }

    internal byte[] SigningPrivateKey { get; }
    internal byte[] InitPrivateKey { get; }
    internal byte[] HpkePrivateKey { get; }

    internal MlsKeyPackage(string reference, DateTimeOffset expiresAt, KeyPackage package, byte[] signingPrivateKey, byte[] initPrivateKey, byte[] hpkePrivateKey)
    {
        Reference = reference;
        ExpiresAt = expiresAt;
        Package = package;
        SigningPrivateKey = signingPrivateKey;
        InitPrivateKey = initPrivateKey;
        HpkePrivateKey = hpkePrivateKey;
    }

    public static MlsKeyPackage Create(Guid deviceId, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException(
                "Device identifier cannot be empty.",
                nameof(deviceId));
        }

        var now = timeProvider.GetUtcNow();
        var expiresAt = now.Add(PackageLifetime);

        var lifetime = new Lifetime(checked((ulong)now.ToUnixTimeSeconds()), checked((ulong)expiresAt.ToUnixTimeSeconds()));

        var identity = Encoding.UTF8.GetBytes(deviceId.ToString("N"));

        var cipherSuite = new CipherSuite0x0001();
        var (signingPrivateKey, signingPublicKey) = cipherSuite.GenerateSignatureKeyPair();

        byte[] initPrivateKey = [];
        byte[] hpkePrivateKey = [];

        try
        {
            var package = MlsGroup.CreateKeyPackage(
                cipherSuite,
                identity,
                signingPrivateKey,
                signingPublicKey,
                out initPrivateKey,
                out hpkePrivateKey,
                lifetime: lifetime
            );

            var serializedPackage = TlsCodec.Serialize(package.WriteTo);

            var packageReference = KeyPackageRef.Compute(cipherSuite, serializedPackage);

            return new MlsKeyPackage(Convert.ToHexString(packageReference.Value), expiresAt, package, signingPrivateKey, initPrivateKey, hpkePrivateKey);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(signingPrivateKey);
            CryptographicOperations.ZeroMemory(initPrivateKey);
            CryptographicOperations.ZeroMemory(hpkePrivateKey);

            throw;
        }
    }
    public byte[] ExportPublic()
    {
        return TlsCodec.Serialize(Package.WriteTo);
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(SigningPrivateKey);
        CryptographicOperations.ZeroMemory(InitPrivateKey);
        CryptographicOperations.ZeroMemory(HpkePrivateKey);
    }
}