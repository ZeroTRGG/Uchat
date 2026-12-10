namespace AeroChat.Services;

public record UserDto(int Id, string Username, string Email);

public record ChatDto(int Id, string? Title, IReadOnlyList<UserDto> Members);

public record MessageDto(
    int Id, int ChatId, int SenderId, string SenderName, string Body,
    DateTimeOffset SentAt, DateTimeOffset? EditedAt, bool IsDeleted, long Version);

public record CreateChatRequest(string? Title, List<string> Usernames);

public record AddMembersRequest(List<string> Usernames);
