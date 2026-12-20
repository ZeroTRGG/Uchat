using AeroChat.Shared.Crypto;

namespace AeroChat.Crypto;

internal sealed record MlsAttachment(
    string FileName,
    string MimeType,
    EncryptedAttachmentInfo Encryption
);

internal sealed record MlsLocalMessage(
    Guid MessageId,
    Guid SenderDeviceId,
    string Body,
    string EncryptedBody,
    DateTime CreatedAt,
    bool Pending,
    int? EditMessageId = null,
    long? ExpectedVersion = null,
    MlsAttachment[]? Attachments = null
);

internal sealed record PendingMlsGroupUpdate(
    MlsGroupUpdatePayload Update,
    byte[] NextGroupState,
    bool CanDiscard = false
);

internal sealed record MlsLocalGroupState(
    byte[] GroupState,
    MlsGroupInvitation? PendingInvitation)
{
    public List<MlsLocalMessage> Messages { get; init; } = [];

    public Dictionary<Guid, int> DeviceOwners { get; init; } = [];

    public PendingMlsGroupUpdate? PendingUpdate { get; init; }

    public Dictionary<Guid, int> HistoricalDeviceOwners
    {
        get;
        init;
    } = [];
}