namespace server.Datainfo;

public sealed class MlsGroupUpdate
{
    public int ChatId { get; set; }

    public long Epoch { get; set; }

    public Guid OperationId { get; set; }

    public int AuthorUserId { get; set; }

    public Guid AuthorDeviceId { get; set; }

    public required byte[] Payload { get; set; }

    public required byte[] Signature { get; set; }

    public DateTime CreatedAt { get; set; }
}