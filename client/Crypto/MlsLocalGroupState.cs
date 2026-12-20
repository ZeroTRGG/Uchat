using AeroChat.Shared.Crypto;

namespace AeroChat.Crypto;

internal sealed record MlsLocalMessage(
    Guid MessageId,
    Guid SenderDeviceId,
    string Body,
    string EncryptedBody,
    DateTime CreatedAt,
    bool Pending,
    int? EditMessageId = null,
    long? ExpectedVersion = null
);

internal sealed record MlsLocalGroupState(byte[] GroupState, MlsGroupInvitation? PendingInvitation)
{
    public List<MlsLocalMessage> Messages { get; init; } = [];

    public Dictionary<Guid, int> DeviceOwners { get; init; } = [];
}