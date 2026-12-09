using System.Collections.ObjectModel;
using AeroChat.Models;
using AeroChat.ViewModels;

namespace AeroChat.Services;

/// <summary>
/// TEMPORARY DEV MOCK DATA.
/// Provides local conversations, messages, call history, and quick-login profiles
/// while chat/presence backend endpoints are not yet integrated into main.
///
/// TODO (before merging real chat/presence backend):
/// 1. Replace calls to DevMockData in MainViewModel.InitializeAsync() with real IChatService calls.
/// 2. Remove or set IsEnabled = false for QuickProfiles in LoginViewModel.
/// 3. Delete this file once backend integration is complete.
/// </summary>
public static class DevMockData
{
    /// <summary>
    /// Global switch for temporary frontend mock data.
    /// Set to false to run with an empty state until backend chat services are connected.
    /// </summary>
    public static bool IsEnabled { get; set; } = false;

    public static IReadOnlyList<DemoUserProfile> CreateQuickProfiles() => new[]
    {
        new DemoUserProfile("Alex Chen", "alex.chen@aero.chat", "AC", "#4FA8E8"),
        new DemoUserProfile("Maya Lin", "maya.lin@aero.chat", "ML", "#F07FB0"),
        new DemoUserProfile("Guest Explorer", "guest@aero.chat", "GE", "#63C46B")
    };

    public static List<Chat> CreateSampleChats()
    {
        var now = DateTimeOffset.Now;

        var maya = new Chat
        {
            Id = "chat-maya",
            DisplayName = "Maya Lin",
            AvatarInitials = "ML",
            AvatarColor = "#F07FB0",
            IsOnline = true,
            IsPinned = true,
            LastMessageTime = "10:42",
            LastMessageAt = now.AddMinutes(-2),
            UnreadCount = 2,
            PreviewText = "Let's test the glossy Aero call banner!",
            Messages = new ObservableCollection<Message>
            {
                new("Hey! Did you get the new AeroChat build running?", "10:38", isOutgoing: false),
                new("Yes, logging in against the local server now.", "10:40", isOutgoing: true, isRead: true),
                new("Awesome! Let's test the glossy Aero call banner!", "10:42", isOutgoing: false)
            }
        };

        var robin = new Chat
        {
            Id = "chat-robin",
            DisplayName = "Robin Banks",
            AvatarInitials = "RB",
            AvatarColor = "#4FA8E8",
            IsOnline = false,
            IsPinned = false,
            LastMessageTime = "Yesterday",
            LastMessageAt = now.AddDays(-1),
            UnreadCount = 0,
            PreviewText = "Catch you once the backend hub is merged.",
            Messages = new ObservableCollection<Message>
            {
                new("Are you online later tonight?", "Yesterday", isOutgoing: true, isRead: true),
                new("Catch you once the backend hub is merged.", "Yesterday", isOutgoing: false)
            }
        };

        var designTeam = new Chat
        {
            Id = "chat-aero",
            DisplayName = "Frutiger Aero Lounge",
            AvatarInitials = "FA",
            AvatarColor = "#63C46B",
            IsOnline = true,
            IsPinned = false,
            LastMessageTime = "09:15",
            LastMessageAt = now.AddHours(-1),
            UnreadCount = 0,
            PreviewText = "Bliss wallpaper + jelly buttons look crisp.",
            Messages = new ObservableCollection<Message>
            {
                new("Bliss wallpaper + jelly buttons look crisp.", "09:15", isOutgoing: false)
            }
        };

        return new List<Chat> { maya, robin, designTeam };
    }

    public static List<CallHistoryItem> CreateSampleCallHistory() => new()
    {
        new CallHistoryItem
        {
            ChatId = "chat-maya",
            ContactName = "Maya Lin",
            AvatarInitials = "ML",
            AvatarColor = "#F07FB0",
            Timestamp = "Today, 10:15",
            Direction = "Incoming",
            CallType = "Video",
            DurationText = "08:24"
        },
        new CallHistoryItem
        {
            ChatId = "chat-robin",
            ContactName = "Robin Banks",
            AvatarInitials = "RB",
            AvatarColor = "#4FA8E8",
            Timestamp = "Yesterday, 19:40",
            Direction = "Missed",
            CallType = "Audio",
            DurationText = "Missed"
        },
        new CallHistoryItem
        {
            ChatId = "chat-aero",
            ContactName = "Frutiger Aero Lounge",
            AvatarInitials = "FA",
            AvatarColor = "#63C46B",
            Timestamp = "Yesterday, 14:05",
            Direction = "Outgoing",
            CallType = "Audio",
            DurationText = "15:02"
        }
    };
}
