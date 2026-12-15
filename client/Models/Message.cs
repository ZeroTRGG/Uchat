using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AeroChat.Models;

/// <summary>
/// A single chat message. Attachments are intentionally out of scope for the sample.
/// </summary>
public partial class Message : ObservableObject
{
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

    public int SenderId { get; set; }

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
