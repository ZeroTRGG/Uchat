namespace AeroChat.Shared.Crypto;

public sealed record MlsGroupMember(
    int UserId,
    Guid DeviceId,
    byte[] SigningPublicKey
);

public sealed record MlsGroupUpdatePayload(
    Guid OperationId,
    int ChatId,
    int AuthorUserId,
    Guid AuthorDeviceId,
    byte[] GroupId,
    ulong PreviousEpoch,
    ulong Epoch,
    byte[] Commit,
    byte[]? Welcome,
    MlsRecipient[] AddedRecipients,
    MlsGroupMember[] Members
);

public sealed record PublishMlsGroupUpdateRequest(
    byte[] Payload,
    byte[] Signature
);

public sealed record MlsGroupUpdateResponse(
    byte[] Payload,
    byte[] Signature
);