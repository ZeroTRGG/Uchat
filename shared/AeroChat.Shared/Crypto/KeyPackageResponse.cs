namespace AeroChat.Shared.Crypto;

public sealed class KeyPackageResponse
{
    public required int UserId { get; init; }

    public required Guid DeviceId { get; init; }

    public required string Reference { get; init; }

    public required byte[] PublicPackage { get; init; }

    public required byte[] IdentitySignature { get; init; }
}