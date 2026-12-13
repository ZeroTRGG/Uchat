namespace AeroChat.Models;

/// <summary>
/// Represents a past voice or video call shown in the Calls tab.
/// </summary>
public sealed class CallHistoryItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string? ChatId { get; init; }
    public string ContactName { get; init; } = string.Empty;
    public string AvatarInitials { get; init; } = string.Empty;
    public string? AvatarColor { get; init; }
    public string Timestamp { get; init; } = string.Empty;
    public string Direction { get; init; } = "Outgoing";
    public string CallType { get; init; } = "Audio";
    public string DurationText { get; init; } = "00:00";
}
