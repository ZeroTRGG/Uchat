using System.Text;
using Org.BouncyCastle.Math.EC.Rfc8032;

namespace AeroChat.Shared.Crypto;

public static class MlsInvitationProof
{
    private static readonly byte[] s_purpose = Encoding.UTF8.GetBytes("Uchat.Mls.Invitation.v1\n");

    public const int MaxPayloadSizeBytes = 512 * 1024;

    public static byte[] CreatePayload(byte[] invitation)
    {
        ArgumentNullException.ThrowIfNull(invitation);

        if (invitation.Length is 0 or > MaxPayloadSizeBytes)
        {
            throw new ArgumentException("Invalid invitation size.");
        }

        return [.. s_purpose, .. invitation];
    }

    public static bool Verify(byte[] invitation, byte[] publicKey, byte[] signature)
    {
        if (invitation is null ||
            invitation.Length is 0 or > MaxPayloadSizeBytes ||
            publicKey?.Length != Ed25519.PublicKeySize ||
            signature?.Length != Ed25519.SignatureSize)
        {
            return false;
        }

        if (!Ed25519.ValidatePublicKeyFull(publicKey, 0))
        {
            return false;
        }

        var payload = CreatePayload(invitation);

        return Ed25519.Verify(signature, 0, publicKey, 0, payload, 0, payload.Length);
    }
}