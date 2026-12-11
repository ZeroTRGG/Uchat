namespace AeroChat.Services;

public record UserDto(
    int Id, string Username, string Email,
    string? DisplayName = null,
    string? Bio = null,
    string? AvatarUrl = null);

public record UpdateProfileRequest(string? DisplayName, string Username, string? Bio);

public record ChatDto(int Id, string? Title, IReadOnlyList<UserDto> Members);

public record MessageDto(
    int Id, int ChatId, int SenderId, string SenderName, string Body,
    DateTimeOffset SentAt, DateTimeOffset? EditedAt, bool IsDeleted, long Version,
    int? ReplyToId = null);

public record CreateChatRequest(string? Title, List<string> Usernames);

public record AddMembersRequest(List<string> Usernames);
