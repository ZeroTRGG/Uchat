using server.Datainfo;

namespace server.Chats;

public record UserDto(int Id, string Username, string Email, string? AvatarUrl = null, string? DisplayName = null);
public record UpdateProfileRequest(string Username, string? DisplayName);

public record ChatDto(int Id, string? Title, IReadOnlyList<UserDto> Members, string? AvatarUrl = null);

public record MessageDto(
    int Id, int ChatId, int SenderId, string SenderName, string Body,
    DateTimeOffset SentAt, DateTimeOffset? EditedAt, bool IsDeleted, long Version
);

public record CreateChatRequest(string? Title, List<string> Usernames);

public record RenameGroupRequest(string? Title);

public record AddMembersRequest(List<string> Usernames);

public interface IChatClient
{
    Task ProfileChanged(UserDto profile);
    Task MessageChanged(MessageDto message);
    Task ChatCreated(ChatDto chat);
    Task ChatUpdated(ChatDto chat);
    Task ChatRemoved(int ChatId);
}
