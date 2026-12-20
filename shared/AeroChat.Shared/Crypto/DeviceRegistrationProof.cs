// Challenge
using System.Text;

namespace AeroChat.Shared.Crypto;

public static class DeviceRegistrationProof
{
    public const int ChallengeSizeBytes = 32;

    private const string Purpose = "Uchat.Mls.DeviceRegistration.v1";

    public static byte[] CreatePayload(int userId, Guid deviceId, byte[] identityPublicKey, byte[] challenge)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentNullException.ThrowIfNull(identityPublicKey);
        ArgumentNullException.ThrowIfNull(challenge);


        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("Device identifier cannot be empty.", nameof(deviceId));
        }

        if (challenge.Length != ChallengeSizeBytes)
        {
            throw new ArgumentException("Invalid challenge size.", nameof(challenge));
        }

        var publicKeyHex = Convert.ToHexString(identityPublicKey);
        var challengeHex = Convert.ToHexString(challenge);

        var payload = FormattableString.Invariant($"{Purpose}\n{userId}\n{deviceId:N}\n{publicKeyHex}\n{challengeHex}");

        return Encoding.UTF8.GetBytes(payload);
    }

}