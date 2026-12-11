using System.Collections.ObjectModel;
using AeroChat.Models;
using AeroChat.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.AspNetCore.SignalR;

namespace AeroChat.ViewModels;

public enum NavigationTab
{
    Chats,
    Calls,
    Contacts,
    Settings
}

public partial class MainViewModel : ObservableObject
{
    private static readonly string[] AvatarColors = ["#4FA8E8", "#F07FB0", "#E8A93C", "#63C46B", "#8A7BE8", "#37BDB4"];

    private readonly IAuthService _authService;
    private readonly ChatConnection _chatConnection;
    private readonly HashSet<string> _loadedChats = new();
    private readonly HashSet<int> _deletedMessages = new();
    private int _currentUserId;
    private readonly SemaphoreSlim _chatRefreshLock = new(1, 1);
    private readonly DispatcherTimer _toastTimer;
    private bool _initialized;

    public MainViewModel(IAuthService authService, ChatConnection chatConnection)
    {
        _authService = authService;
        _chatConnection = chatConnection;
        _chatConnection.MessageChanged += message => Dispatcher.UIThread.Post(() => ApplyMessage(message, isLive: true));
        _chatConnection.ChatCreated += chat => Dispatcher.UIThread.Post(() => AddChat(chat));
        _chatConnection.ChatUpdated += chat => Dispatcher.UIThread.Post(() => AddChat(chat));
        _chatConnection.ChatRemoved += chatId => Dispatcher.UIThread.Post(() => RemoveChat(chatId));
        _chatConnection.OnlineChanged += online => Dispatcher.UIThread.Post(() =>
            ShowToast(online ? "Connected again." : "Connection lost. Reconnecting…"));
        _chatConnection.ChatsRefreshRequested += () => Dispatcher.UIThread.InvokeAsync(
            () => RefreshChatsAsync(throwOnError: true));



        LoginViewModel = new LoginViewModel(_authService);
        SettingsViewModel = new SettingsViewModel(_authService, _chatConnection, () => ActiveTab = NavigationTab.Chats);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
        _toastTimer.Tick += (_, _) =>
        {
            IsToastVisible = false;
            _toastTimer.Stop();
        };

        _authService.AuthStateChanged += OnAuthStateChanged;

        IsAuthenticated = _authService.IsAuthenticated;
        CurrentUser = _authService.CurrentUser;
    }

    /// <summary>Raised whenever the message list should scroll to the newest message.</summary>
    public event EventHandler? ScrollToBottomRequested;

    public IAuthService AuthService => _authService;

    public LoginViewModel LoginViewModel { get; }
    public SettingsViewModel SettingsViewModel { get; }

    [ObservableProperty]
    private bool _isAuthenticated;

    [ObservableProperty]
    private UserProfile? _currentUser;

    /// <summary>Conversations currently visible after applying the search filter.</summary>
    public ObservableCollection<Chat> VisibleChats { get; } = new();
    public ObservableCollection<Chat> Chats { get; } = new();


    [ObservableProperty]
    private string _activeCallName = string.Empty;

    [ObservableProperty]
    private string _activeCallType = "Audio";

    [ObservableProperty]
    private string _activeCallStatus = "Ringing…";

    [ObservableProperty]
    private string? _activeCallAvatarColor;

    [ObservableProperty]
    private string _activeCallAvatarInitials = "AC";

    [ObservableProperty]
    private NavigationTab _activeTab = NavigationTab.Chats;

    [ObservableProperty]
    private Chat? _selectedChat;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _messageText = string.Empty;

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShouldShowToast))]
    private bool _isToastVisible;

    public bool ShouldShowToast => IsToastVisible;

    [ObservableProperty]
    private bool _isChatSettingsOpen;

    [ObservableProperty]
    private bool _isNewChatDialogOpen;

    [ObservableProperty]
    private string _newChatName = string.Empty;

    [ObservableProperty]
    private string _newGroupTitle = string.Empty;

    public bool IsChatsTab => ActiveTab == NavigationTab.Chats;
    public bool IsCallsTab => ActiveTab == NavigationTab.Calls;
    public bool IsContactsTab => ActiveTab == NavigationTab.Contacts;
    public bool IsSettingsTab => ActiveTab == NavigationTab.Settings;

    public bool HasSelectedChat => SelectedChat is not null;

    public bool HasVisibleChats => VisibleChats.Count > 0;

    public string ChatCountLabel => VisibleChats.Count == 1
        ? "1 conversation"
        : $"{VisibleChats.Count} conversations";

    public string ActiveTabTitle => ActiveTab.ToString();

    public string WindowTitle => IsAuthenticated
        ? "AeroChat — People closer"
        : "AeroChat — Welcome";

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;


        Chats.Clear();

    }

    private void OnAuthStateChanged(object? sender, UserProfile? user)
    {
        void Update()
        {
            CurrentUser = user;
            IsAuthenticated = user is not null;
            OnPropertyChanged(nameof(WindowTitle));

            if (IsAuthenticated)
            {
                _ = ConnectAsync();
            }
            else
            {
                _ = DisconnectAsync();
            }

            if (IsAuthenticated && SelectedChat is null && Chats.Count > 0)
            {
                SelectedChat = Chats[0];
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Update();
        }
        else
        {
            Dispatcher.UIThread.Post(Update);
        }
    }


    partial void OnSearchTextChanged(string value) => ApplyFilter();


    partial void OnSelectedChatChanged(Chat? value)
    {
        ReplyTarget = null;
        if (EditingMessage is not null)
        {
            EditingMessage = null;
            MessageText = string.Empty;
        }

        if (value is not null)
        {
            if (ActiveTab != NavigationTab.Chats)
            {
                ActiveTab = NavigationTab.Chats;
            }
        }

        OnPropertyChanged(nameof(HasSelectedChat));
        ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);

        if (value is not null)
        {
            value.UnreadCount = 0;
            _ = LoadHistoryAsync(value);
        }
    }

    partial void OnActiveTabChanged(NavigationTab value)
    {
        OnPropertyChanged(nameof(IsChatsTab));
        OnPropertyChanged(nameof(IsCallsTab));
        OnPropertyChanged(nameof(IsContactsTab));
        OnPropertyChanged(nameof(IsSettingsTab));
        OnPropertyChanged(nameof(ActiveTabTitle));
    }

    [RelayCommand]
    private void SelectChat(Chat? chat)
    {
        if (chat is not null)
        {
            SelectedChat = chat;
        }
    }

    [RelayCommand]
    private void ShowChats()
    {
        ActiveTab = NavigationTab.Chats;
    }

    [RelayCommand]
    private void ShowCalls()
    {
        ActiveTab = NavigationTab.Calls;
    }

    [RelayCommand]
    private void ShowContacts()
    {
        ActiveTab = NavigationTab.Contacts;
    }

    [RelayCommand]
    private void ShowSettings()
    {
        ActiveTab = NavigationTab.Settings;
    }

    [RelayCommand]
    private void OpenConversationMenu()
    {
        IsChatSettingsOpen = !IsChatSettingsOpen;
    }

    [RelayCommand]
    private void CloseConversationMenu()
    {
        IsChatSettingsOpen = false;
    }

    [RelayCommand]
    private void OpenNewChatDialog()
    {
        NewChatName = string.Empty;
        NewGroupTitle = string.Empty;
        IsNewChatDialogOpen = true;
    }

    [RelayCommand]
    private void CloseNewChatDialog()
    {
        IsNewChatDialogOpen = false;
    }

    [RelayCommand]
    private async Task CreateNewChatAsync()
    {
        var names = NewChatName
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (names.Count == 0)
        {
            return;
        }

        var title = NewGroupTitle.Trim();
        try
        {
            var dto = names.Count == 1 && title.Length == 0
                ? await _chatConnection.CreateChatAsync(names[0])
                : await _chatConnection.CreateGroupAsync(title.Length > 0 ? title : string.Join(", ", names), names);
            var chat = AddChat(dto);
            IsNewChatDialogOpen = false;
            SelectedChat = chat;
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException)
        {
            ShowToast(e.Message);
        }
    }

    [RelayCommand]
    private async Task LeaveChatAsync()
    {
        if (SelectedChat is not { IsGroup: true } chat)
        {
            return;
        }

        try
        {
            await _chatConnection.LeaveAsync(int.Parse(chat.Id));
            IsChatSettingsOpen = false;
            RemoveChat(int.Parse(chat.Id));
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException)
        {
            ShowToast(e.Message);
        }
    }

    private void RemoveChat(int chatId)
    {
        var chat = Chats.FirstOrDefault(c => c.Id == chatId.ToString());
        if (chat is null)
        {
            return;
        }

        _loadedChats.Remove(chat.Id);
        Chats.Remove(chat);
        if (SelectedChat == chat)
        {
            SelectedChat = null;
        }
        ApplyFilter();
    }

    /// <summary>Emoji offered by the picker next to the message box.</summary>
    public IReadOnlyList<string> Emojis { get; } = new[]
    {
        "😀", "😁", "😂", "🤣", "😊", "😍", "😘", "😎",
        "🤔", "😢", "😭", "😡", "👍", "👎", "👏", "🙏",
        "🔥", "❤️", "🎉", "✨", "🌿", "☕", "🎵", "💯"
    };

    [ObservableProperty]
    private bool _isEmojiPanelOpen;

    [RelayCommand]
    private void ToggleEmojiPanel()
    {
        IsEmojiPanelOpen = !IsEmojiPanelOpen;
    }

    [RelayCommand]
    private void CloseEmojiPanel()
    {
        IsEmojiPanelOpen = false;
    }

    [RelayCommand]
    private void InsertEmoji(string? emoji)
    {
        if (!string.IsNullOrEmpty(emoji))
        {
            MessageText += emoji;
        }
    }

    // ------------------------------------------------ Reply / edit / delete

    /// <summary>The message being answered; shown as a bar above the composer.</summary>
    [ObservableProperty]
    private Message? _replyTarget;

    /// <summary>The own message being edited; its text sits in the composer.</summary>
    [ObservableProperty]
    private Message? _editingMessage;

    /// <summary>The own message waiting for delete confirmation.</summary>
    [ObservableProperty]
    private Message? _pendingDelete;

    public bool IsReplying => ReplyTarget is not null;
    public bool IsEditing => EditingMessage is not null;
    public bool IsComposerBannerVisible => IsReplying || IsEditing;
    public bool IsDeleteDialogOpen => PendingDelete is not null;

    public string BannerTitle =>
        IsEditing ? "Editing message"
        : IsReplying ? $"Reply to {ReplyTarget!.SenderName}"
        : string.Empty;

    public string BannerText => (EditingMessage ?? ReplyTarget)?.Body ?? string.Empty;

    partial void OnReplyTargetChanged(Message? value) => NotifyBanner();

    partial void OnEditingMessageChanged(Message? value) => NotifyBanner();

    partial void OnPendingDeleteChanged(Message? value) => OnPropertyChanged(nameof(IsDeleteDialogOpen));

    private void NotifyBanner()
    {
        OnPropertyChanged(nameof(IsReplying));
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(IsComposerBannerVisible));
        OnPropertyChanged(nameof(BannerTitle));
        OnPropertyChanged(nameof(BannerText));
    }

    public void StartReply(Message message)
    {
        EditingMessage = null;
        ReplyTarget = message;
    }

    public void StartEdit(Message message)
    {
        if (!message.IsOutgoing)
        {
            return;
        }

        ReplyTarget = null;
        EditingMessage = message;
        MessageText = message.Body;
    }

    public void RequestDelete(Message message)
    {
        if (message.IsOutgoing)
        {
            PendingDelete = message;
        }
    }

    [RelayCommand]
    private void CancelComposerContext()
    {
        if (EditingMessage is not null)
        {
            MessageText = string.Empty;
        }

        EditingMessage = null;
        ReplyTarget = null;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        PendingDelete = null;
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        var message = PendingDelete;
        PendingDelete = null;
        if (message is null)
        {
            return;
        }

        try
        {
            await _chatConnection.DeleteAsync(int.Parse(message.Id));
        }
        catch (Exception e) when (e is HubException or InvalidOperationException)
        {
            ShowToast("The message was not deleted. Check the connection.");
        }
    }

    [RelayCommand]
    private async Task SendMessageAsync()
    {
        var chat = SelectedChat;
        var body = MessageText.Trim();
        if (chat is null || body.Length == 0)
        {
            return;
        }

        var editing = EditingMessage;
        var replyTo = ReplyTarget;

        MessageText = string.Empty;
        IsEmojiPanelOpen = false;
        try
        {
            if (editing is not null)
            {
                EditingMessage = null;
                if (body != editing.Body)
                {
                    var prefix = _markerReplies.Contains(editing.Id) && editing.ReplyToId is { } rid
                        ? ReplyMarker + rid + ReplyMarkerEnd
                        : string.Empty;
                    await _chatConnection.EditAsync(int.Parse(editing.Id), prefix + body);
                }
            }
            else if (replyTo is not null)
            {
                ReplyTarget = null;
                try
                {
                    await _chatConnection.SendReplyAsync(int.Parse(chat.Id), body, int.Parse(replyTo.Id));
                }
                catch (HubException)
                {
                    // Server has no SendReply yet: send a normal message with a hidden marker in front.
                    await _chatConnection.SendAsync(int.Parse(chat.Id), ReplyMarker + replyTo.Id + ReplyMarkerEnd + body);
                }
            }
            else
            {
                await _chatConnection.SendAsync(int.Parse(chat.Id), body);
            }
        }
        catch (Exception e) when (e is HubException or InvalidOperationException)
        {
            MessageText = body;
            EditingMessage = editing;
            ReplyTarget = replyTo;
            ShowToast(
                replyTo is not null ? "The reply was not sent. The server may not support replies yet."
                : editing is not null ? "The change was not saved. Check the connection."
                : "The message was not sent. Check the connection.");
        }
    }

    private async Task ConnectAsync()
    {
        var token = _authService.AccessToken;
        if (token is null)
        {
            return;
        }

        try
        {
            var me = await _chatConnection.ConnectAsync(token);
            _currentUserId = me.Id;
            _ = SettingsViewModel.LoadProfileAsync();
            await RefreshChatsAsync();
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException)
        {
            ShowToast("Cannot connect to the server.");
        }
    }

    private async Task DisconnectAsync()
    {
        _loadedChats.Clear();
        Chats.Clear();
        SelectedChat = null;
        ApplyFilter();
        await _chatConnection.DisconnectAsync();
        _deletedMessages.Clear();
    }

    private async Task RefreshChatsAsync(bool throwOnError = false)
    {
        await _chatRefreshLock.WaitAsync();

        try
        {
            var serverChats = await _chatConnection.GetChatsAsync();

            var serverIds = serverChats.Select(c => c.Id.ToString()).ToHashSet();

            foreach (var chat in Chats.ToList())
            {
                if (!serverIds.Contains(chat.Id) &&
                    int.TryParse(chat.Id, out var chatId))
                {
                    RemoveChat(chatId);
                }
            }

            foreach (var chat in serverChats)
            {
                AddChat(chat);
            }
        }

        catch (HttpRequestException) when (!throwOnError)
        {
            ShowToast("Could not load the chat list.");
        }
        finally
        {
            _chatRefreshLock.Release();
        }
    }

    private async Task LoadHistoryAsync(Chat chat)
    {
        if (!_loadedChats.Add(chat.Id))
        {
            return;
        }

        try
        {
            foreach (var message in await _chatConnection.GetHistoryAsync(int.Parse(chat.Id)))
            {
                ApplyMessage(message, isLive: false);
            }

            ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (HttpRequestException)
        {
            _loadedChats.Remove(chat.Id);
            ShowToast("Could not load the messages.");
        }
    }

    private Chat AddChat(ChatDto dto)
    {
        var id = dto.Id.ToString();
        var existing = Chats.FirstOrDefault(c => c.Id == id);
        if (existing is not null)
        {
            return existing;
        }

        var name = dto.Title
            ?? dto.Members.FirstOrDefault(m => m.Id != _currentUserId)?.Username
            ?? "Chat";
        var chat = new Chat
        {
            Id = id,
            DisplayName = name,
            IsGroup = dto.Title is not null,
            AvatarInitials = name.Length >= 2 ? name[..2].ToUpperInvariant() : name.ToUpperInvariant(),
            AvatarColor = AvatarColors[dto.Id % AvatarColors.Length]
        };
        Chats.Add(chat);
        ApplyFilter();
        return chat;
    }

    private void ApplyMessage(MessageDto dto, bool isLive)
    {
        if (_deletedMessages.Contains(dto.Id))
        {
            return;
        }

        if (dto.IsDeleted)
        {
            _deletedMessages.Add(dto.Id);
        }

        var chat = Chats.FirstOrDefault(c => c.Id == dto.ChatId.ToString());
        if (chat is null)
        {
            _ = RefreshChatsAsync();
            return;
        }

        var id = dto.Id.ToString();
        var existing = chat.Messages.FirstOrDefault(m => m.Id == id);
        if (!dto.IsDeleted && existing is not null && existing.Version >= dto.Version)
        {
            return;
        }

        if (dto.IsDeleted)
        {
            if (existing is not null)
            {
                chat.Messages.Remove(existing);
            }

            RefreshQuotes(chat, dto.Id, null, "Deleted message");
        }
        else if (existing is not null)
        {
            var (editedBody, _) = ParseReplyMarker(dto.Body);
            existing.Body = editedBody;
            existing.IsEdited = dto.EditedAt is not null;
            existing.Version = dto.Version;
            RefreshQuotes(chat, dto.Id, null, editedBody);
        }
        else
        {
            var (plainBody, markerReplyId) = ParseReplyMarker(dto.Body);
            if (markerReplyId is not null)
            {
                _markerReplies.Add(id);
            }

            var message = new Message
            {
                Id = id,
                Body = plainBody,
                SenderName = dto.SenderName,
                Timestamp = dto.SentAt.ToLocalTime().ToString("HH:mm"),
                IsOutgoing = dto.SenderId == _currentUserId,
                IsEdited = dto.EditedAt is not null,
                Version = dto.Version,
                ReplyToId = dto.ReplyToId ?? markerReplyId
            };

            if (message.ReplyToId is { } originalId)
            {
                var original = chat.Messages.FirstOrDefault(m => m.Id == originalId.ToString());
                message.ReplySender = original?.SenderName ?? string.Empty;
                message.ReplyBody = original?.Body ?? "Original message";
            }

            var index = 0;
            while (index < chat.Messages.Count && int.Parse(chat.Messages[index].Id) < dto.Id)
            {
                index++;
            }
            chat.Messages.Insert(index, message);
            RefreshQuotes(chat, dto.Id, dto.SenderName, plainBody);

            if (isLive && !message.IsOutgoing && chat != SelectedChat)
            {
                chat.UnreadCount++;
            }
        }

        var last = chat.Messages.LastOrDefault();
        chat.PreviewText = last?.Body ?? string.Empty;
        chat.LastMessageTime = last?.Timestamp ?? string.Empty;

        if (chat == SelectedChat)
        {
            ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Updates the quote shown in replies when the original message was loaded, edited or deleted.</summary>
    private const string ReplyMarker = "\u200B\u21A9";
    private const string ReplyMarkerEnd = "\u200B";
    private readonly HashSet<string> _markerReplies = new();

    /// <summary>Splits "&lt;marker&gt;id&lt;end&gt;text" into (text, id); plain text is returned unchanged.</summary>
    private static (string Body, int? ReplyId) ParseReplyMarker(string body)
    {
        if (body.StartsWith(ReplyMarker, StringComparison.Ordinal))
        {
            var end = body.IndexOf(ReplyMarkerEnd, ReplyMarker.Length, StringComparison.Ordinal);
            if (end > 0 && int.TryParse(body.AsSpan(ReplyMarker.Length, end - ReplyMarker.Length), out var id))
            {
                return (body[(end + ReplyMarkerEnd.Length)..], id);
            }
        }

        return (body, null);
    }

    private static void RefreshQuotes(Chat chat, int originalId, string? sender, string body)
    {
        foreach (var reply in chat.Messages.Where(m => m.ReplyToId == originalId))
        {
            if (sender is not null)
            {
                reply.ReplySender = sender;
            }

            reply.ReplyBody = body;
        }
    }

    private void ApplyFilter()
    {
        var previousSelection = SelectedChat;
        var query = SearchText.Trim();

        IEnumerable<Chat> matches = Chats;
        if (query.Length > 0)
        {
            matches = Chats.Where(chat =>
                chat.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                chat.PreviewText.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        VisibleChats.Clear();
        foreach (var chat in matches)
        {
            VisibleChats.Add(chat);
        }

        if (previousSelection is not null && VisibleChats.Contains(previousSelection))
        {
            SelectedChat = previousSelection;
        }
        else if (VisibleChats.Count > 0)
        {
            SelectedChat = VisibleChats[0];
        }
        else if (previousSelection is not null)
        {
            // Keep the active conversation visible even when the filter has no matches.
            SelectedChat = previousSelection;
        }

        OnPropertyChanged(nameof(ChatCountLabel));
        OnPropertyChanged(nameof(HasVisibleChats));
    }

    public void ShowToast(string message)
    {
        ToastMessage = message;
        IsToastVisible = true;

        _toastTimer.Stop();
        _toastTimer.Start();
    }
}
