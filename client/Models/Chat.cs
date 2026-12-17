using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroChat.Models;

/// <summary>
/// A conversation shown in the chat list and in the active chat panel.
/// </summary>
public partial class Chat : ObservableObject
{
    [ObservableProperty]
    private string _id = Guid.NewGuid().ToString("N");

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _avatarInitials = string.Empty;

    public string? PeerUsername { get; set; }
    public int? PeerId { get; set; }
    public int AvatarRevision { get; set; }

    [ObservableProperty]
    private Avalonia.Media.Imaging.Bitmap? _avatar;

    /// <summary>Base avatar colour as a HEX string, e.g. "#4FA8E8".</summary>
    [ObservableProperty]
    private string? _avatarColor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOnlineIndicator))]
    private bool _isOnline;

    [ObservableProperty]
    private string _previewText = string.Empty;

    [ObservableProperty]
    private string _lastMessageTime = string.Empty;

    [ObservableProperty]
    private DateTimeOffset _lastMessageAt = DateTimeOffset.MinValue;

    [ObservableProperty]
    private int _unreadCount;

    [ObservableProperty]
    private ObservableCollection<Message> _messages = new();

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOnlineIndicator))]
    private bool _isGroup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MemberCountLabel))]
    private int _memberCount;

    public bool ShowOnlineIndicator => !IsGroup && IsOnline;

    public string MemberCountLabel => MemberCount == 1
        ? "1 member"
        : $"{MemberCount} members";

    [ObservableProperty]
    private string? _customTheme;

    [ObservableProperty]
    private bool _notificationSoundEnabled = true;

    public Chat()
    {
        _messages.CollectionChanged += OnMessagesCollectionChanged;
    }

    /// <summary>
    /// Recomputes day separators and message grouping. Runs by itself on every change of
    /// <see cref="Messages"/>; call it directly only when the date changes (midnight).
    /// </summary>
    public void RefreshMessageLayout() => MessageLayout.Apply(Messages, IsGroup, DateTime.Today);

    partial void OnMessagesChanged(ObservableCollection<Message>? oldValue, ObservableCollection<Message> newValue)
    {
        if (oldValue is not null)
        {
            oldValue.CollectionChanged -= OnMessagesCollectionChanged;
        }

        newValue.CollectionChanged += OnMessagesCollectionChanged;
        RefreshMessageLayout();
    }

    partial void OnIsGroupChanged(bool value) => RefreshMessageLayout();

    private void OnMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        RefreshMessageLayout();
}
