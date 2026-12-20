namespace AeroChat.Shared.Crypto;

public sealed class ClaimKeyPackageRequest
{
    public required int TargetUserId { get; init; }

    public required Guid TargetDeviceId { get; init; }

    public required Guid RequestId { get; init; }
}