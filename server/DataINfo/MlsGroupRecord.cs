namespace server.Datainfo;

public sealed class MlsGroupRecord
{
    public int ChatId { get; set; }

    public Guid OperationId { get; set; }

    public int CreatorUserId { get; set; }

    public Guid CreatorDeviceId { get; set; }

    public byte[]? Payload { get; set; }

    public byte[]? Signature { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? PublishedAt { get; set; }
}