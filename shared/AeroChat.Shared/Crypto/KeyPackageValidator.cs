using System.Security.Cryptography;
using System.Text;
using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using DotnetMls.Types;

namespace AeroChat.Shared.Crypto;

public static class KeyPackageValidator
{
    public const int MaxPackageSizeBytes = 2464;

    private const int PublicKeySizeBytes = 32;

    private static readonly TimeSpan MaxPackageLifetime = TimeSpan.FromDays(7);

    public static (string Reference, DateTime ExpiresAt) Validate(
        byte[] data,
        Guid deviceId,
        DateTimeOffset now)
    {
        if (data is null || data.Length == 0 || data.Length > MaxPackageSizeBytes)
        {
            throw new InvalidDataException("Invalid KeyPackage size.");
        }

        var cipherSuite = new CipherSuite0x0001();
        try
        {
            var reader = new TlsReader(data);

            var package = KeyPackage.ReadFrom(reader);

            if (!reader.IsEmpty)
            {
                throw new InvalidDataException("Unexpected trailing KeyPackage data.");
            }

            var leaf = package.LeafNode;

            if (package.InitKey.Length != PublicKeySizeBytes ||
               leaf.EncryptionKey.Length != PublicKeySizeBytes ||
               leaf.SignatureKey.Length != PublicKeySizeBytes)
            {
                throw new InvalidDataException("Invalid public key size.");
            }

            MlsGroup.ValidateKeyPackage(cipherSuite, package);

            var expectedIdentity = Encoding.UTF8.GetBytes(deviceId.ToString("N"));

            if (leaf.Credential is not BasicCredential credential || !credential.Identity.SequenceEqual(expectedIdentity))
            {
                throw new InvalidDataException("Device identity mismatch.");
            }

            if (package.InitKey.SequenceEqual(leaf.EncryptionKey))
            {
                throw new InvalidDataException("Init and encryption keys must differ.");
            }

            var lifetime = leaf.Lifetime ?? throw new InvalidDataException("Missing KeyPackage lifetime.");
            var notBefore = DateTimeOffset.FromUnixTimeSeconds(checked((long)lifetime.NotBefore));
            var notAfter = DateTimeOffset.FromUnixTimeSeconds(checked((long)lifetime.NotAfter));

            if (notBefore > now ||
               notAfter <= now ||
               notAfter <= notBefore ||
               notAfter - notBefore > MaxPackageLifetime)
            {
                throw new InvalidDataException("Invalid KeyPackage lifetime.");
            }

            var reference = KeyPackageRef.Compute(cipherSuite, data);

            return (Convert.ToHexString(reference.Value), notAfter.UtcDateTime);
        }
        catch (Exception exception) when (
            exception is TlsDecodingException
            or CryptographicException
            or InvalidOperationException
            or ArgumentException
            or OverflowException)
        {
            throw new InvalidDataException("Invalid MLS KeyPackage.", exception);
        }
    }
}