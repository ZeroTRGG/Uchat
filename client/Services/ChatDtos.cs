namespace AeroChat.Services;

using AeroChat.Crypto;
using System.Text.Json.Serialization;

public record ReactionDto(string Emoji, int UserId);


public record UserDto(
    int Id, string Username, string Email,
    string? DisplayName = null,
    string? Bio = null,
    string? AvatarUrl = null, PresenceDto? Presence = null);

public record PresenceDto(int UserId, bool Online, long Revision);

public record UpdateProfileRequest(string? DisplayName, string Username, string? Bio);

public record ChatDto(int Id, string? Title, IReadOnlyList<UserDto> Members, string? AvatarUrl = null);

public record MessageDto(
    int Id,
    int ChatId,
    int SenderId,
    string SenderName,
    string Body,
    DateTimeOffset SentAt,
    DateTimeOffset? EditedAt,
    bool IsDeleted,
    long Version,
    int? CallId = null,
    Guid? ClientMessageId = null,
    Guid? SenderDeviceId = null,
    IReadOnlyList<AttachmentDto>? Attachments = null,
    List<ReactionDto>? Reactions = null
);

public record CreateChatRequest(string? Title, List<string> Usernames);

public record AddMembersRequest(List<string> Usernames);

public record CallDto(
    int Id, int ChatId, int CallerId, string CallerName, int CalleeId, string CalleeName,
    DateTimeOffset StartedAt, DateTimeOffset? AnsweredAt, DateTimeOffset? EndedAt, string Status);


public record AttachmentDto(
    int Id,
    int message_id,
    string file_name,
    long file_size,
    string mime_type,
    string file_hash
)
{
    [JsonIgnore]
    internal EncryptedAttachmentInfo? Encryption { get; init; }
}