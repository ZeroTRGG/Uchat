namespace server.Datainfo;

public sealed class MlsKeyPackage
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public Guid DeviceId { get; set; }

    public required string Reference { get; set; }
    public required byte[] PublicPackage { get; set; }
    public byte[]? IdentitySignature { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? ClaimedAt { get; set; }

    public int? ClaimedByUserId { get; set; }
    public Guid? ClaimedByDeviceId { get; set; }
    public Guid? ClaimRequestId { get; set; }
}