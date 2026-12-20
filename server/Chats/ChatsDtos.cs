using server.Datainfo;


namespace server.Chats;

public record ReactionDto(string Emoji, int UserId);
public record UserDto(int Id, string Username, string Email, string? AvatarUrl = null, string? DisplayName = null, PresenceDto? Presence = null);

public record PresenceDto(int UserId, bool Online, long Revision);
public record UpdateProfileRequest(string Username, string? DisplayName);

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

public record RenameGroupRequest(string? Title);

public record AddMembersRequest(List<string> Usernames);

public record CallDto(
    int Id, int ChatId, int CallerId, string CallerName, int CalleeId, string CalleeName,
    DateTimeOffset StartedAt, DateTimeOffset? AnsweredAt, DateTimeOffset? EndedAt, string Status);

public interface IChatClient
{
    Task PresenceChanged(PresenceDto presence);
    Task ProfileChanged(UserDto profile);
    Task MessageChanged(MessageDto message);
    Task ChatCreated(ChatDto chat);
    Task ChatUpdated(ChatDto chat);
    Task ChatRemoved(int ChatId);
    Task CallChanged(CallDto call);
}
