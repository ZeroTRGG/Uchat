using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroChat.Models;

public enum CallDirection
{
    Incoming,
    Outgoing,
    Missed
}

/// <summary>
/// Historical call entry for the Calls tab.
/// </summary>
public partial class CallHistoryItem : ObservableObject
{
    [ObservableProperty]
    private string _id = Guid.NewGuid().ToString("N");

    [ObservableProperty]
    private string _contactName = string.Empty;

    [ObservableProperty]
    private string _avatarInitials = string.Empty;

    [ObservableProperty]
    private string? _avatarColor;

    [ObservableProperty]
    private CallType _callType;

    [ObservableProperty]
    private CallDirection _direction;

    [ObservableProperty]
    private string _timestamp = string.Empty;

    [ObservableProperty]
    private string _durationText = string.Empty;
}
