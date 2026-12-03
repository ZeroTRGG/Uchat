using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroChat.Models;

public enum CallType
{
    Audio,
    Video
}

public enum CallState
{
    Idle,
    Ringing,
    Connected,
    Ended
}

/// <summary>
/// Active call session state.
/// </summary>
public partial class CallSession : ObservableObject
{
    [ObservableProperty]
    private string _id = Guid.NewGuid().ToString("N");

    [ObservableProperty]
    private Chat _targetChat;

    [ObservableProperty]
    private CallType _callType;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CallStatusText))]
    private CallState _state = CallState.Idle;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isVideoEnabled;

    [ObservableProperty]
    private DateTime? _startTime;

    [ObservableProperty]
    private TimeSpan _duration = TimeSpan.Zero;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CallStatusText))]
    private string _durationText = "00:00";

    public string ContactName => TargetChat?.DisplayName ?? "Contact";
    public string AvatarInitials => TargetChat?.AvatarInitials ?? "AC";
    public string? AvatarColor => TargetChat?.AvatarColor;
    public string CallTypeName => CallType == CallType.Video ? "Video" : "Audio";
    public string CallStatusText => State == CallState.Ringing ? "Ringing…" : DurationText;

    public CallSession(Chat targetChat, CallType callType)
    {
        _targetChat = targetChat;
        _callType = callType;
        _isVideoEnabled = callType == CallType.Video;
    }
}
