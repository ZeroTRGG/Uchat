namespace AeroChat.Shared.Crypto;

public sealed class MlsDeviceResponse
{
    public required int UserId { get; init; }

    public required Guid DeviceId { get; init; }

    public required byte[] IdentityPublicKey { get; init; }
}