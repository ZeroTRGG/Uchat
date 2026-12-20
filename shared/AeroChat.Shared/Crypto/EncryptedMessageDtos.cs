namespace AeroChat.Shared.Crypto;

public sealed record EncryptedAttachmentReference(
    string EncryptedHash,
    long EncryptedSize
);

public sealed record SendEncryptedMessageRequest(
    int ChatId,
    Guid ClientMessageId,
    string Body,
    int? EditMessageId = null,
    long? ExpectedVersion = null,
    IReadOnlyList<EncryptedAttachmentReference>? Attachments = null
);

public sealed record MessageAcknowledgement(
    int MessageId,
    Guid ClientMessageId,
    long Version
)
{
    public bool RequiresMlsSync { get; init; }
}

public static class MlsMessageDefaults
{
    public const string Prefix = "mls:v1:";

    public const int MaxBodyLength = 4000;

    public const int MaxEncodedLength = 128 * 1024;

    public const int MaxHubMessageSize = 192 * 1024;

    public const int MaxAttachments = 20;
}