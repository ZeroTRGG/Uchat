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
    private readonly DispatcherTimer _callTimer;
    private readonly DispatcherTimer _dayTimer;
    private DateTime _layoutDay = DateTime.Today;
    private int _callSeconds;
    private bool _initialized;

    public MainViewModel(IAuthService authService, ChatConnection chatConnection)
    {
        _authService = authService;
        _chatConnection = chatConnection;
        _chatConnection.MessageChanged += message => Dispatcher.UIThread.Post(() => ApplyMessage(message, isLive: true));
        _chatConnection.ChatCreated += chat => Dispatcher.UIThread.Post(() => AddChat(chat, isNew: true));
        _chatConnection.ChatUpdated += chat => Dispatcher.UIThread.Post(() => AddChat(chat));
        _chatConnection.ChatRemoved += chatId => Dispatcher.UIThread.Post(() => RemoveChat(chatId));
        _chatConnection.OnlineChanged += online => Dispatcher.UIThread.Post(() =>
        {
            IsServerOnline = online;
            ShowToast(online ? "Connected again." : "Connection lost. Reconnecting…");
        });
        _chatConnection.ChatsRefreshRequested += () => Dispatcher.UIThread.InvokeAsync(
            () => RefreshChatsAsync(throwOnError: true));



        LoginViewModel = new LoginViewModel(_authService);
        SettingsViewModel = new SettingsViewModel(
            _authService,
            _chatConnection,
            navigateBackToChats: () => ActiveTab = NavigationTab.Chats,
            showToast: ShowToast);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
        _toastTimer.Tick += (_, _) =>
        {
            IsToastVisible = false;
            _toastTimer.Stop();
        };

        _callTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _callTimer.Tick += OnCallTimerTick;

        // "Today" / "Yesterday" separators must move on at midnight (also after sleep or a clock change).
        _dayTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _dayTimer.Tick += OnDayTimerTick;
        _dayTimer.Start();

        _authService.AuthStateChanged += OnAuthStateChanged;

        IsAuthenticated = _authService.IsAuthenticated;
        CurrentUser = _authService.CurrentUser;
    }

    /// <summary>Raised whenever the message list should scroll to the newest message.</summary>
    public event EventHandler? ScrollToBottomRequested;

    /// <summary>
    /// Someone else's new message appeared in the open chat. The view scrolls down only if the
    /// reader is already at the bottom; otherwise it counts it on the "scroll down" button.
    /// </summary>
    public event EventHandler? IncomingMessageShown;

    public IAuthService AuthService => _authService;

    public LoginViewModel LoginViewModel { get; }
    public SettingsViewModel SettingsViewModel { get; }

    /// <summary>Conversations currently visible after applying the search filter.</summary>
    public ObservableCollection<Chat> VisibleChats { get; } = new();
    public ObservableCollection<Chat> Chats { get; } = new();
    public ObservableCollection<CallHistoryItem> CallHistory { get; } = new();

    public IReadOnlyList<string> QuickEmojis { get; } = new[]
    {
        "😊", "😂", "👍", "❤️", "🎉", "🔥",
        "😎", "👋", "✨", "🙏", "😢", "🤔"
    };

    [ObservableProperty]
    private bool _isAuthenticated;

    [ObservableProperty]
    private bool _isServerOnline = true;

    [ObservableProperty]
    private UserProfile? _currentUser;

    [ObservableProperty]
    private bool _isInCall;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteButtonTooltip))]
    private bool _isCallMuted;

    [ObservableProperty]
    private bool _isCallVideoEnabled;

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

    /// <summary>
    /// The chat list's highlighted item. Kept apart from <see cref="SelectedChat"/> because the
    /// list briefly drops its selection while chats are re-sorted, which must not close the chat.
    /// </summary>
    [ObservableProperty]
    private Chat? _listSelection;

    /// <summary>True while <see cref="ApplyFilter"/> rearranges the visible chats.</summary>
    private bool _isReorderingChats;

    partial void OnListSelectionChanged(Chat? value)
    {
        if (!_isReorderingChats && value != SelectedChat)
        {
            SelectedChat = value;
        }
    }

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
    private bool _isEmojiPickerOpen;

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
    public bool IsSelectedChatOnline => SelectedChat?.IsOnline == true;
    public bool IsSelectedChatOffline => SelectedChat is not null && !SelectedChat.IsOnline;

    public string MuteChatActionLabel => SelectedChat?.IsMuted == true
        ? "Unmute Notifications"
        : "Mute Notifications";

    public string PinChatActionLabel => SelectedChat?.IsPinned == true
        ? "Unpin Conversation"
        : "Pin Conversation";

    public string MuteButtonTooltip => IsCallMuted ? "Unmute microphone" : "Mute microphone";

    public bool HasVisibleChats => VisibleChats.Count > 0;
    public bool HasCallHistory => CallHistory.Count > 0;

    public string ChatCountLabel => VisibleChats.Count == 1
        ? "1 conversation"
        : $"{VisibleChats.Count} conversations";

    public string ActiveTabTitle => ActiveTab.ToString();

    public string WindowTitle => IsAuthenticated
        ? "AeroChat — People closer"
        : "AeroChat — Welcome";

    public Task InitializeAsync()
    {
        if (_initialized)
        {
            return Task.CompletedTask;
        }

        _initialized = true;

        Chats.Clear();
        return Task.CompletedTask;
    }

    private void OnAuthStateChanged(object? sender, UserProfile? user)
    {
        async void Update()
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
                await InitializeAsync();
            }
            else
            {
                ResetSessionState();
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

    private void ResetSessionState()
    {
        IsServerOnline = true;
        StopCallTimer();
        IsInCall = false;
        IsCallMuted = false;
        IsCallVideoEnabled = false;
        IsChatSettingsOpen = false;
        IsEmojiPickerOpen = false;
        IsNewChatDialogOpen = false;
        ActiveTab = NavigationTab.Chats;
        SearchText = string.Empty;
        MessageText = string.Empty;
        SelectedChat = null;
        Chats.Clear();
        VisibleChats.Clear();
        CallHistory.Clear();
        _initialized = false;
        OnPropertyChanged(nameof(HasVisibleChats));
        OnPropertyChanged(nameof(HasCallHistory));
        OnPropertyChanged(nameof(ChatCountLabel));
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedChatChanged(Chat? value)
    {
        ListSelection = value;

        if (value is not null)
        {
            if (ActiveTab != NavigationTab.Chats)
            {
                ActiveTab = NavigationTab.Chats;
            }

            value.UnreadCount = 0;
        }

        IsChatSettingsOpen = false;
        IsEmojiPickerOpen = false;

        OnPropertyChanged(nameof(HasSelectedChat));
        OnPropertyChanged(nameof(IsSelectedChatOnline));
        OnPropertyChanged(nameof(IsSelectedChatOffline));
        OnPropertyChanged(nameof(MuteChatActionLabel));
        OnPropertyChanged(nameof(PinChatActionLabel));
        ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);

        if (value is not null)
        {
            value.UnreadCount = 0;
            _ = LoadHistoryAsync(value);
        }
    }

    partial void OnActiveTabChanged(NavigationTab value)
    {
        IsChatSettingsOpen = false;
        IsEmojiPickerOpen = false;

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
    private void ShowChats() => ActiveTab = NavigationTab.Chats;

    [RelayCommand]
    private void ShowCalls() => ActiveTab = NavigationTab.Calls;

    [RelayCommand]
    private void ShowContacts() => ActiveTab = NavigationTab.Contacts;

    [RelayCommand]
    private void ShowSettings() => ActiveTab = NavigationTab.Settings;

    [RelayCommand]
    private void OpenConversationMenu()
    {
        if (SelectedChat is null)
        {
            return;
        }

        IsEmojiPickerOpen = false;
        IsChatSettingsOpen = !IsChatSettingsOpen;
    }

    [RelayCommand]
    private void CloseConversationMenu() => IsChatSettingsOpen = false;

    [RelayCommand]
    private void OpenNewChatDialog()
    {
        NewChatName = string.Empty;
        NewGroupTitle = string.Empty;
        IsNewChatDialogOpen = true;
    }

    [RelayCommand]
    private void CloseNewChatDialog() => IsNewChatDialogOpen = false;

    /// <summary>Esc: closes the topmost open dialog or popup, one per press.</summary>
    [RelayCommand]
    private void Dismiss()
    {
        if (IsNewChatDialogOpen)
        {
            IsNewChatDialogOpen = false;
        }
        else if (IsEmojiPickerOpen)
        {
            IsEmojiPickerOpen = false;
        }
        else if (IsChatSettingsOpen)
        {
            IsChatSettingsOpen = false;
        }
    }



    [RelayCommand]
    private void InsertEmoji()
    {
        if (SelectedChat is null)
        {
            return;
        }

        IsChatSettingsOpen = false;
        IsEmojiPickerOpen = !IsEmojiPickerOpen;
    }

    [RelayCommand]
    private void AppendEmoji(string? emoji)
    {
        if (string.IsNullOrEmpty(emoji))
        {
            return;
        }

        MessageText += emoji;
        IsEmojiPickerOpen = false;
    }

    [RelayCommand]
    private void ToggleMuteChat()
    {
        if (SelectedChat is null)
        {
            return;
        }

        SelectedChat.IsMuted = !SelectedChat.IsMuted;
        OnPropertyChanged(nameof(MuteChatActionLabel));
        IsChatSettingsOpen = false;
        ShowToast(SelectedChat.IsMuted
            ? $"Muted notifications for {SelectedChat.DisplayName}."
            : $"Notifications enabled for {SelectedChat.DisplayName}.");
    }

    [RelayCommand]
    private void TogglePinChat()
    {
        if (SelectedChat is null)
        {
            return;
        }

        SelectedChat.IsPinned = !SelectedChat.IsPinned;
        OnPropertyChanged(nameof(PinChatActionLabel));
        ApplyFilter();
        IsChatSettingsOpen = false;
        ShowToast(SelectedChat.IsPinned
            ? $"Pinned {SelectedChat.DisplayName} to top."
            : $"Unpinned {SelectedChat.DisplayName}.");
    }

    [RelayCommand]
    private void StartCall()
    {
        if (SelectedChat is null)
        {
            ShowToast("Select a contact to call.");
            return;
        }

        BeginCall(
            SelectedChat.DisplayName,
            "Audio",
            SelectedChat.AvatarColor,
            SelectedChat.AvatarInitials);
    }

    [RelayCommand]
    private void StartVideoCall()
    {
        if (SelectedChat is null)
        {
            ShowToast("Select a contact to start video.");
            return;
        }

        BeginCall(
            SelectedChat.DisplayName,
            "Video",
            SelectedChat.AvatarColor,
            SelectedChat.AvatarInitials);
    }

    [RelayCommand]
    private void CallHistoryContact(CallHistoryItem? item)
    {
        if (item is null)
        {
            return;
        }

        var matchingChat = Chats.FirstOrDefault(c =>
            (!string.IsNullOrEmpty(item.ChatId) && c.Id == item.ChatId) ||
            string.Equals(c.DisplayName, item.ContactName, StringComparison.OrdinalIgnoreCase));

        if (matchingChat is not null)
        {
            SelectedChat = matchingChat;
        }

        BeginCall(item.ContactName, item.CallType, item.AvatarColor, item.AvatarInitials);
    }

    [RelayCommand]
    private void ToggleMute()
    {
        if (!IsInCall)
        {
            return;
        }

        IsCallMuted = !IsCallMuted;
        ShowToast(IsCallMuted ? "Microphone muted." : "Microphone unmuted.");
    }

    [RelayCommand]
    private void ToggleVideo()
    {
        if (!IsInCall)
        {
            return;
        }

        IsCallVideoEnabled = !IsCallVideoEnabled;
        ActiveCallType = IsCallVideoEnabled ? "Video" : "Audio";
        ShowToast(IsCallVideoEnabled ? "Camera turned on." : "Camera turned off.");
    }

    [RelayCommand]
    private void EndCall()
    {
        if (!IsInCall)
        {
            return;
        }

        StopCallTimer();

        var duration = _callSeconds > 0
            ? TimeSpan.FromSeconds(_callSeconds).ToString(@"mm\:ss")
            : "00:01";

        CallHistory.Insert(0, new CallHistoryItem
        {
            ChatId = SelectedChat?.Id,
            ContactName = ActiveCallName,
            AvatarInitials = ActiveCallAvatarInitials,
            AvatarColor = ActiveCallAvatarColor,
            Timestamp = $"Today, {DateTime.Now:HH:mm}",
            Direction = "Outgoing",
            CallType = ActiveCallType,
            DurationText = duration
        });
        OnPropertyChanged(nameof(HasCallHistory));

        IsInCall = false;
        IsCallMuted = false;
        IsCallVideoEnabled = false;
        _callSeconds = 0;

        ShowToast($"Call with {ActiveCallName} ended.");
    }

    private void BeginCall(string contactName, string callType, string? avatarColor, string avatarInitials)
    {
        StopCallTimer();

        ActiveCallName = contactName;
        ActiveCallType = callType;
        ActiveCallAvatarColor = avatarColor;
        ActiveCallAvatarInitials = string.IsNullOrWhiteSpace(avatarInitials)
            ? UserProfile.ComputeInitials(contactName)
            : avatarInitials;
        ActiveCallStatus = "Ringing…";
        IsCallMuted = false;
        IsCallVideoEnabled = string.Equals(callType, "Video", StringComparison.OrdinalIgnoreCase);
        _callSeconds = 0;
        IsInCall = true;

        _callTimer.Start();
        ShowToast($"Calling {contactName} ({callType})…");
    }

    private void OnCallTimerTick(object? sender, EventArgs e)
    {
        _callSeconds++;
        if (_callSeconds >= 2)
        {
            var elapsed = _callSeconds - 1;
            ActiveCallStatus = $"Connected • {TimeSpan.FromSeconds(elapsed):mm\\:ss}";
        }
    }

    private void StopCallTimer()
    {
        if (_callTimer.IsEnabled)
        {
            _callTimer.Stop();
        }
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
            var chat = AddChat(dto, isNew: true);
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

    [RelayCommand]
    private async Task SendMessageAsync()
    {
        var chat = SelectedChat;
        var body = MessageText.Trim();
        if (chat is null || body.Length == 0)
        {
            return;
        }

        MessageText = string.Empty;
        IsEmojiPickerOpen = false;
        try
        {
            await _chatConnection.SendAsync(int.Parse(chat.Id), body);
        }
        catch (Exception e) when (e is HubException or InvalidOperationException)
        {
            MessageText = body;
            ShowToast("The message was not sent. Check the connection.");
        }
    }

    private void OnDayTimerTick(object? sender, EventArgs e)
    {
        var today = DateTime.Today;
        if (today == _layoutDay)
        {
            return;
        }

        _layoutDay = today;
        foreach (var chat in Chats)
        {
            chat.RefreshMessageLayout();
            chat.LastMessageTime = MessageLayout.FormatListTime(chat.LastMessageAt, today);
        }
    }

    /// <summary>
    /// Preview text and time in the chat list, and the chat's place in it: the chat with the
    /// newest message goes first (pinned chats stay above the rest).
    /// </summary>
    private void UpdateChatSummary(Chat chat)
    {
        var last = chat.Messages.LastOrDefault();
        chat.PreviewText = last?.Body ?? string.Empty;

        // A chat without messages keeps its time, e.g. the moment it was created in this session.
        var lastAt = last?.SentAt ?? chat.LastMessageAt;
        chat.LastMessageTime = MessageLayout.FormatListTime(lastAt, DateTime.Today);

        if (lastAt != chat.LastMessageAt)
        {
            chat.LastMessageAt = lastAt;
            ApplyFilter();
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
            IsServerOnline = true;
            _currentUserId = me.Id;
            _ = SettingsViewModel.LoadProfileAsync();
            await RefreshChatsAsync();
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException)
        {
            IsServerOnline = false;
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
                var added = AddChat(chat);
                _ = LoadHistoryAsync(added);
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

    /// <param name="isNew">Created during this session: shown at the top until it gets messages.</param>
    private Chat AddChat(ChatDto dto, bool isNew = false)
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
            AvatarColor = AvatarColors[dto.Id % AvatarColors.Length],
            LastMessageAt = isNew ? DateTimeOffset.Now : DateTimeOffset.MinValue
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
        Message? added = null;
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
        }
        else if (existing is not null)
        {
            existing.Body = dto.Body;
            existing.IsEdited = dto.EditedAt is not null;
            existing.Version = dto.Version;
        }
        else
        {
            var message = new Message
            {
                Id = id,
                Body = dto.Body,
                SenderName = dto.SenderName,
                Timestamp = dto.SentAt.ToLocalTime().ToString("HH:mm"),
                IsOutgoing = dto.SenderId == _currentUserId,
                IsEdited = dto.EditedAt is not null,
                Version = dto.Version,
                SenderId = dto.SenderId,
                SentAt = dto.SentAt
            };

            var index = 0;
            while (index < chat.Messages.Count && int.Parse(chat.Messages[index].Id) < dto.Id)
            {
                index++;
            }
            chat.Messages.Insert(index, message);
            added = message;

            if (isLive && !message.IsOutgoing && chat != SelectedChat)
            {
                chat.UnreadCount++;
            }
        }

        UpdateChatSummary(chat);

        // Edits and deletions keep the reader's place; only new messages may move the list.
        if (added is not null && chat == SelectedChat)
        {
            if (added.IsOutgoing || !isLive)
            {
                ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                IncomingMessageShown?.Invoke(this, EventArgs.Empty);
            }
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
                chat.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var sortedMatches = matches
            .OrderByDescending(chat => chat.IsPinned)
            .ThenByDescending(chat => chat.LastMessageAt)
            .ToList();

        _isReorderingChats = true;
        try
        {
            for (int i = VisibleChats.Count - 1; i >= 0; i--)
            {
                if (!sortedMatches.Contains(VisibleChats[i]))
                {
                    VisibleChats.RemoveAt(i);
                }
            }

            for (int targetIndex = 0; targetIndex < sortedMatches.Count; targetIndex++)
            {
                var item = sortedMatches[targetIndex];
                var currentIndex = VisibleChats.IndexOf(item);
                if (currentIndex < 0)
                {
                    VisibleChats.Insert(targetIndex, item);
                }
                else if (currentIndex != targetIndex)
                {
                    VisibleChats.Move(currentIndex, targetIndex);
                }
            }
        }
        finally
        {
            _isReorderingChats = false;
        }

        if (previousSelection is not null && VisibleChats.Contains(previousSelection))
        {
            SelectedChat = previousSelection;
        }
        else if (previousSelection is not null && Chats.Contains(previousSelection))
        {
            // Keep the active conversation visible even when the search filter has no matches.
            SelectedChat = previousSelection;
        }
        else
        {
            SelectedChat = null;
        }

        // Put the list's highlight back on the open chat after the moves.
        ListSelection = SelectedChat;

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
