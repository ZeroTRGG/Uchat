namespace AeroChat.Shared.Crypto;

public sealed record MlsRecipient(
    int UserId,
    Guid DeviceId,
    string Reference,
    byte[] PublicPackage,
    byte[] IdentitySignature
);

public sealed record MlsGroupInvitation(
    Guid OperationId,
    byte[] GroupId,
    ulong Epoch,
    byte[] Welcome,
    byte[] CreatorSigningPublicKey,
    MlsRecipient[] Recipients
);

public sealed record MlsGroupReservation(
    Guid OperationId,
    int CreatorUserId,
    Guid CreatorDeviceId,
    bool Published
);

public sealed record PublishMlsGroupRequest(
    byte[] Payload,
    byte[] Signature
);

public sealed record MlsGroupResponse(
    int CreatorUserId,
    Guid CreatorDeviceId,
    byte[] Payload,
    byte[] Signature
);

public sealed record MlsInvitationPayload(
    int ChatId,
    int CreatorUserId,
    Guid CreatorDeviceId,
    MlsGroupInvitation Invitation
);