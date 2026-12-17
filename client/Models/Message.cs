using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;

namespace AeroChat.Models;

/// <summary>
/// A single chat message. Attachments are intentionally out of scope for the sample.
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
    private string _body = string.Empty;

    /// <summary>Display time, e.g. "09:18".</summary>
    [ObservableProperty]
    private string _timestamp = string.Empty;

    /// <summary>True for messages written by the local user (right aligned).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowReadReceipt))]
    private bool _isOutgoing;

    /// <summary>Read state, meaningful for outgoing messages.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowReadReceipt))]
    private bool _isRead;

    [ObservableProperty]
    private string _senderName = string.Empty;

    [ObservableProperty]
    private bool _isEdited;

    public long Version { get; set; }

    /// <summary>Server id of the author; used to group consecutive messages.</summary>
    public int SenderId { get; init; }

    /// <summary>When the server accepted the message; drives day separators and grouping.</summary>
    public DateTimeOffset SentAt { get; init; }

    // ---- Layout, filled in by MessageLayout whenever the chat's message list changes ----

    /// <summary>True for the first message of a calendar day: a date separator is drawn above it.</summary>
    [ObservableProperty]
    private bool _showDateHeader;

    /// <summary>"Today", "Yesterday" or a date; empty when <see cref="ShowDateHeader"/> is false.</summary>
    [ObservableProperty]
    private string _dateHeaderText = string.Empty;

    /// <summary>Continues the previous message of the same author: tighter spacing, joined corners.</summary>
    [ObservableProperty]
    private bool _joinsPrevious;

    /// <summary>The next message continues this one.</summary>
    [ObservableProperty]
    private bool _joinsNext;

    /// <summary>The author's name is shown on the first incoming message of a group in group chats.</summary>
    [ObservableProperty]
    private bool _showSenderName;

    public bool IsCall { get; set; }

    [ObservableProperty]
    private string _draft = string.Empty;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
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