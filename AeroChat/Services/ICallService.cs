using System.Collections.ObjectModel;
using AeroChat.Models;
using AeroChat.Datainfo;
namespace AeroChat.Services;

/// <summary>
/// VoIP and video call service contract.
/// </summary>
public interface ICallService
{
    /// <summary>Currently active or ringing call, if any.</summary>
    CallSession? ActiveCall { get; }

    /// <summary>Whether a call is actively ringing or connected.</summary>
    bool IsInCall { get; }

    /// <summary>Call log for recent incoming and outgoing calls.</summary>
    ObservableCollection<CallHistoryItem> CallHistory { get; }

    /// <summary>Raised whenever the active call session changes or ends.</summary>
    event EventHandler<CallSession?>? ActiveCallChanged;

    /// <summary>Starts an audio or video call to the specified conversation.</summary>
    Task<CallSession> StartCallAsync(Chat targetChat, CallType callType, CancellationToken cancellationToken = default);

    /// <summary>Ends the currently active call session.</summary>
    Task EndCallAsync(CancellationToken cancellationToken = default);

    /// <summary>Toggles microphone mute state.</summary>
    Task ToggleMuteAsync(CancellationToken cancellationToken = default);

    /// <summary>Toggles video transmission state.</summary>
    Task ToggleVideoAsync(CancellationToken cancellationToken = default);
}
