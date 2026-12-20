namespace server.Datainfo;

public sealed class MlsDevice
{
    public int UserId { get; set; }
    public Guid DeviceId { get; set; }

    public required byte[] IdentityPublicKey { get; set; }

    public DateTime RegisteredAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}