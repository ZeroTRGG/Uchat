namespace AeroChat.Shared.Crypto;

public sealed class RegisterMlsDeviceRequest
{
    public required byte[] IdentityPublicKey { get; init; }

    public required byte[] Challenge { get; init; }

    public required byte[] Signature { get; init; }
}