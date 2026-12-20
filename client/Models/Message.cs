using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;

namespace AeroChat.Models;

/// <summary>
/// A chat message with optional attachments.
/// </summary>
public partial class Message : ObservableObject
{
    private IReadOnlyList<MessageReactionItem>? _quickReactions;

    public ObservableCollection<MessageReactionItem> Reactions { get; } = new();

    public IReadOnlyList<MessageReactionItem> QuickReactions => _quickReactions ??=
    new[] { "👍", "❤️", "😂", "🔥", "😮", "😢" }
        .Select(emoji => new MessageReactionItem(this, emoji))
        .ToArray();

    [ObservableProperty]
    private bool _isReactionPickerOpen;

    [RelayCommand]
    private void ToggleReactionPicker() => IsReactionPickerOpen = !IsReactionPickerOpen;

    [ObservableProperty]
    private string _id = Guid.NewGuid().ToString("N");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBody))]
    private string _body = string.Empty;

    public bool ShowBody => !IsEditing && !string.IsNullOrWhiteSpace(Body);
    public bool ShowActions => IsOutgoing && (IsEditing || IsConfirmingDelete);

    public ObservableCollection<Attachment> Attachments { get; } = new();


    [ObservableProperty]
    private string _timestamp = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowReadReceipt))]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    private bool _isOutgoing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowReadReceipt))]
    private bool _isRead;



    [ObservableProperty]
    private string _senderName = string.Empty;

    [ObservableProperty]
    private Avalonia.Media.Imaging.Bitmap? _senderAvatar;

    [ObservableProperty]
    private string _senderAvatarInitials = string.Empty;

    [ObservableProperty]
    private string? _senderAvatarColor;

    [ObservableProperty]
    private bool _isEdited;

    public long Version { get; set; }

    public int SenderId { get; init; }
    public string? SenderUsername { get; set; }

    public DateTimeOffset SentAt { get; init; }

    [ObservableProperty]
    private bool _showDateHeader;

    [ObservableProperty]
    private string _dateHeaderText = string.Empty;

    [ObservableProperty]
    private bool _joinsPrevious;

    [ObservableProperty]
    private bool _joinsNext;

    [ObservableProperty]
    private bool _showSenderName;

    [ObservableProperty]
    private bool _isSearchMatch;

    [ObservableProperty]
    private bool _isCurrentSearchMatch;

    public bool IsCall { get; set; }

    [ObservableProperty]
    private string _draft = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    [NotifyPropertyChangedFor(nameof(ShowBody))]
    private bool _isEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    private bool _isConfirmingDelete;

    [ObservableProperty]
    private bool _isSaving;

    [RelayCommand]
    private void BeginEdit()
    {
        Draft = Body;
        IsEditing = true;
    }

    [RelayCommand]
    private void BeginDelete() => IsConfirmingDelete = true;

    [RelayCommand]
    public void CancelAction()
    {
        IsEditing = IsConfirmingDelete = false;
        Draft = string.Empty;
        IsReactionPickerOpen = false;
    }

    /// <summary>Outgoing, read messages get the double check mark.</summary>
    public bool ShowReadReceipt => IsOutgoing && IsRead;

    public Message()
    {
    }

    public Message(string body, string timestamp, bool isOutgoing, bool isRead = true)
    {
        Body = body;
        Timestamp = timestamp;
        IsOutgoing = isOutgoing;
        IsRead = isRead;
    }
}

public sealed class MessageReactionItem(Message message, string emoji, int count = 0, bool isMine = false)
{
    public Message Message { get; } = message;
    public string Emoji { get; } = emoji;
    public int Count { get; } = count;
    public bool IsMine { get; } = isMine;
    public string Label => $"{Emoji} {Count}";
}