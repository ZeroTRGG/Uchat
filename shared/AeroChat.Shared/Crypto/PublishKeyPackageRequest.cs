namespace AeroChat.Shared.Crypto;

public sealed class PublishKeyPackageRequest
{
    public required byte[] PublicPackage { get; init; }

    public required byte[] IdentitySignature { get; init; }
}