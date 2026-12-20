using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Math.EC.Rfc8032;

namespace AeroChat.Shared.Crypto;

public static class KeyPackageProof
{
    private const string Purpose = "Uchat.Mls.KeyPackage.v1";

    private const string FingerprintPurpose = "Uchat.Mls.DeviceFingerprint.v1";

    public static byte[] CreatePayload(int userId, Guid deviceId, byte[] publicPackage)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentNullException.ThrowIfNull(publicPackage);

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Invalid device identifier.", nameof(deviceId));
        }

        if (publicPackage.Length == 0 || publicPackage.Length > KeyPackageValidator.MaxPackageSizeBytes)
        {
            throw new ArgumentException("Invalid KeyPackage size.", nameof(publicPackage));
        }

        var packageHex = Convert.ToHexString(publicPackage);

        var payload = FormattableString.Invariant($"{Purpose}\n{userId}\n{deviceId:N}\n{packageHex}");

        return Encoding.UTF8.GetBytes(payload);
    }

    public static bool Verify(int userId, Guid deviceId, byte[] publicPackage, byte[] identityPublicKey, byte[] signature)
    {
        if (userId <= 0 ||
            deviceId == Guid.Empty ||
            identityPublicKey?.Length != Ed25519.PublicKeySize ||
            signature?.Length != Ed25519.SignatureSize ||
            publicPackage is null ||
            publicPackage.Length == 0 ||
            publicPackage.Length > KeyPackageValidator.MaxPackageSizeBytes)
        {
            return false;
        }
        if (!Ed25519.ValidatePublicKeyFull(identityPublicKey, 0))
        {
            return false;
        }

        var payload = CreatePayload(userId, deviceId, publicPackage);

        return Ed25519.Verify(signature, 0, identityPublicKey, 0, payload, 0, payload.Length);
    }

    public static string GetFingerprint(int userId, Guid deviceId, byte[] identityPublicKey)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);

        if (deviceId == Guid.Empty || identityPublicKey?.Length != Ed25519.PublicKeySize)
        {
            throw new ArgumentException("Invalid device identity.");
        }

        var keyHex = Convert.ToHexString(identityPublicKey);

        var data = FormattableString.Invariant($"{FingerprintPurpose}\n{userId}\n{deviceId:N}\n{keyHex}");

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
    }
}