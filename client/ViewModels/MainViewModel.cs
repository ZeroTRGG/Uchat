using System.Collections.ObjectModel;
using AeroChat.Models;
using AeroChat.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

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
    private static readonly string[] AvatarPalette =
    {
        "#4FA8E8",
        "#F07FB0",
        "#63C46B",
        "#FFA64D",
        "#7D8CEB",
        "#3BB2B8"
    };

    private readonly IAuthService _authService;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _callTimer;
    private int _callSeconds;
    private bool _initialized;

    public MainViewModel(IAuthService authService)
    {
        _authService = authService;

        LoginViewModel = new LoginViewModel(_authService);
        SettingsViewModel = new SettingsViewModel(
            _authService,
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

        _authService.AuthStateChanged += OnAuthStateChanged;

        IsAuthenticated = _authService.IsAuthenticated;
        CurrentUser = _authService.CurrentUser;
    }

    /// <summary>Raised whenever the message list should scroll to the newest message.</summary>
    public event EventHandler? ScrollToBottomRequested;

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
        CallHistory.Clear();

        // Replace DevMockData with real IChatService / SignalR calls once chat backend is integrated.
        if (DevMockData.IsEnabled)
        {
            foreach (var chat in DevMockData.CreateSampleChats())
            {
                Chats.Add(chat);
            }

            foreach (var call in DevMockData.CreateSampleCallHistory())
            {
                CallHistory.Add(call);
            }
        }

        ApplyFilter();
        OnPropertyChanged(nameof(HasCallHistory));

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
        IsNewChatDialogOpen = true;
    }

    [RelayCommand]
    private void CloseNewChatDialog() => IsNewChatDialogOpen = false;

    [RelayCommand]
    private void CreateNewChat()
    {
        var name = NewChatName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowToast("Enter a contact name first.");
            return;
        }

        var existing = Chats.FirstOrDefault(c =>
            string.Equals(c.DisplayName, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            IsNewChatDialogOpen = false;
            SelectedChat = existing;
            ShowToast($"Switched to {existing.DisplayName}.");
            return;
        }

        var color = AvatarPalette[Chats.Count % AvatarPalette.Length];
        var now = DateTimeOffset.Now;
        var newChat = new Chat
        {
            DisplayName = name,
            AvatarInitials = UserProfile.ComputeInitials(name),
            AvatarColor = color,
            IsOnline = true,
            LastMessageTime = now.ToString("HH:mm"),
            LastMessageAt = now,
            PreviewText = "Conversation started"
        };

        Chats.Insert(0, newChat);
        ApplyFilter();
        SelectedChat = newChat;
        IsNewChatDialogOpen = false;
        NewChatName = string.Empty;
        ShowToast($"Created chat with {newChat.DisplayName}.");
    }

    [RelayCommand]
    private void SendMessage()
    {
        if (SelectedChat is null)
        {
            ShowToast("Select a conversation first.");
            return;
        }

        var text = MessageText.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var timestamp = now.ToString("HH:mm");
        var message = new Message(text, timestamp, isOutgoing: true, isRead: true);

        SelectedChat.Messages.Add(message);
        SelectedChat.PreviewText = text;
        SelectedChat.LastMessageTime = timestamp;
        SelectedChat.LastMessageAt = now;

        MessageText = string.Empty;
        IsEmojiPickerOpen = false;
        ApplyFilter();
        ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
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
