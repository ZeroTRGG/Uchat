using System.Collections.ObjectModel;
using AeroChat.Models;
using Avalonia.Threading;
using AeroChat.Datainfo;
namespace AeroChat.Services;

/// <summary>
/// Mock implementation of <see cref="ICallService"/> simulating calling states and timers.
/// </summary>
public sealed class MockCallService : ICallService
{
    private readonly DispatcherTimer _callTickTimer;
    private readonly DispatcherTimer _connectTimer;

    public CallSession? ActiveCall { get; private set; }

    public bool IsInCall => ActiveCall is not null && ActiveCall.State != CallState.Ended;

    public ObservableCollection<CallHistoryItem> CallHistory { get; } = new();

    public event EventHandler<CallSession?>? ActiveCallChanged;

    public MockCallService()
    {
        _connectTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _connectTimer.Tick += OnConnectTimerTick;

        _callTickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _callTickTimer.Tick += OnCallTickTimerTick;

        SeedCallHistory();
    }

    private void SeedCallHistory()
    {
        CallHistory.Add(new CallHistoryItem
        {
            ContactName = "Alex Chen",
            AvatarInitials = "AC",
            AvatarColor = "#4FA8E8",
            CallType = CallType.Audio,
            Direction = CallDirection.Incoming,
            Timestamp = "Today, 11:20",
            DurationText = "14m 32s"
        });

        CallHistory.Add(new CallHistoryItem
        {
            ContactName = "Maya",
            AvatarInitials = "MA",
            AvatarColor = "#F07FB0",
            CallType = CallType.Video,
            Direction = CallDirection.Outgoing,
            Timestamp = "Yesterday, 16:45",
            DurationText = "32m 08s"
        });

        CallHistory.Add(new CallHistoryItem
        {
            ContactName = "Taylor",
            AvatarInitials = "TA",
            AvatarColor = "#63C46B",
            CallType = CallType.Audio,
            Direction = CallDirection.Missed,
            Timestamp = "Sunday, 20:10",
            DurationText = "Missed"
        });

        CallHistory.Add(new CallHistoryItem
        {
            ContactName = "Casey",
            AvatarInitials = "CA",
            AvatarColor = "#F07A4F",
            CallType = CallType.Video,
            Direction = CallDirection.Incoming,
            Timestamp = "Friday, 14:15",
            DurationText = "08m 19s"
        });
    }

    public Task<CallSession> StartCallAsync(Chat targetChat, CallType callType, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // End any existing call
        if (ActiveCall is not null)
        {
            EndCallInternal(recordHistory: false);
        }

        var session = new CallSession(targetChat, callType)
        {
            State = CallState.Ringing
        };

        ActiveCall = session;
        ActiveCallChanged?.Invoke(this, ActiveCall);

        _connectTimer.Stop();
        _connectTimer.Start();

        return Task.FromResult(session);
    }

    private void OnConnectTimerTick(object? sender, EventArgs e)
    {
        _connectTimer.Stop();

        if (ActiveCall is null || ActiveCall.State == CallState.Ended)
        {
            return;
        }

        ActiveCall.State = CallState.Connected;
        ActiveCall.StartTime = DateTime.Now;
        ActiveCallChanged?.Invoke(this, ActiveCall);

        _callTickTimer.Stop();
        _callTickTimer.Start();
    }

    private void OnCallTickTimerTick(object? sender, EventArgs e)
    {
        if (ActiveCall is null || ActiveCall.State != CallState.Connected)
        {
            _callTickTimer.Stop();
            return;
        }

        ActiveCall.Duration = ActiveCall.Duration.Add(TimeSpan.FromSeconds(1));
        ActiveCall.DurationText = ActiveCall.Duration.ToString(
            ActiveCall.Duration.TotalHours >= 1 ? @"hh\:mm\:ss" : @"mm\:ss");
    }

    public Task EndCallAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EndCallInternal(recordHistory: true);
        return Task.CompletedTask;
    }

    private void EndCallInternal(bool recordHistory)
    {
        _connectTimer.Stop();
        _callTickTimer.Stop();

        if (ActiveCall is null)
        {
            return;
        }

        var endedSession = ActiveCall;
        endedSession.State = CallState.Ended;

        if (recordHistory)
        {
            var historyItem = new CallHistoryItem
            {
                ContactName = endedSession.TargetChat.DisplayName,
                AvatarInitials = endedSession.TargetChat.AvatarInitials,
                AvatarColor = endedSession.TargetChat.AvatarColor,
                CallType = endedSession.CallType,
                Direction = CallDirection.Outgoing,
                Timestamp = "Just now",
                DurationText = endedSession.Duration > TimeSpan.Zero
                    ? endedSession.DurationText
                    : "Cancelled"
            };

            CallHistory.Insert(0, historyItem);
        }

        ActiveCall = null;
        ActiveCallChanged?.Invoke(this, null);
    }

    public Task ToggleMuteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ActiveCall is not null)
        {
            ActiveCall.IsMuted = !ActiveCall.IsMuted;
        }

        return Task.CompletedTask;
    }

    public Task ToggleVideoAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ActiveCall is not null)
        {
            ActiveCall.IsVideoEnabled = !ActiveCall.IsVideoEnabled;
        }

        return Task.CompletedTask;
    }
}
