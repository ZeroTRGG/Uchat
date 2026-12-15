namespace AeroChat.Models;

/// <summary>
/// Represents a past voice or video call shown in the Calls tab.
/// </summary>
public sealed class CallHistoryItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required Chat Contact { get; init; }
    public string Timestamp { get; init; } = string.Empty;
    public string Direction { get; init; } = "Outgoing";
    public string CallType { get; init; } = "Audio";
    public string DurationText { get; init; } = "00:00";
}
