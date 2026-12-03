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
    private readonly IChatService _chatService;
    private readonly IAuthService _authService;
    private readonly ISettingsService _settingsService;
    private readonly ICallService _callService;
    private readonly DispatcherTimer _toastTimer;
    private bool _initialized;

    public MainViewModel(IChatService chatService)
        : this(chatService, new MockAuthService(), new MockSettingsService(), new MockCallService())
    {
    }

    public MainViewModel(
        IChatService chatService,
        IAuthService authService,
        ISettingsService settingsService,
        ICallService callService)
    {
        _chatService = chatService;
        _authService = authService;
        _settingsService = settingsService;
        _callService = callService;

        LoginViewModel = new LoginViewModel(_authService);
        SettingsViewModel = new SettingsViewModel(_settingsService, _authService, () => ActiveTab = NavigationTab.Chats);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
        _toastTimer.Tick += (_, _) =>
        {
            IsToastVisible = false;
            _toastTimer.Stop();
        };

        _authService.AuthStateChanged += OnAuthStateChanged;
        _callService.ActiveCallChanged += OnActiveCallChanged;

        IsAuthenticated = _authService.IsAuthenticated;
        CurrentUser = _authService.CurrentUser;
    }

    /// <summary>Raised whenever the message list should scroll to the newest message.</summary>
    public event EventHandler? ScrollToBottomRequested;

    public IAuthService AuthService => _authService;
    public ISettingsService SettingsService => _settingsService;
    public ICallService CallService => _callService;

    public LoginViewModel LoginViewModel { get; }
    public SettingsViewModel SettingsViewModel { get; }

    [ObservableProperty]
    private bool _isAuthenticated;

    [ObservableProperty]
    private User? _currentUser;

    /// <summary>All conversations, in the order supplied by the service.</summary>
    public ObservableCollection<Chat> Chats { get; } = new();

    /// <summary>Conversations currently visible after applying the search filter.</summary>
    public ObservableCollection<Chat> VisibleChats { get; } = new();

    public ObservableCollection<CallHistoryItem> CallHistory => _callService.CallHistory;

    public CallSession? ActiveCall => _callService.ActiveCall;

    public bool IsInCall => _callService.IsInCall;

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

    public bool ShouldShowToast => IsToastVisible && !IsInCall;

    [ObservableProperty]
    private bool _isChatSettingsOpen;

    [ObservableProperty]
    private bool _isNewChatDialogOpen;

    [ObservableProperty]
    private bool _isEmojiPanelOpen;

    /// <summary>Emoji offered by the picker next to the message box.</summary>
    public IReadOnlyList<string> Emojis { get; } = new[]
    {
        "😀", "😁", "😂", "🤣", "😊", "😍", "😘", "😎",
        "🤔", "😢", "😭", "😡", "👍", "👎", "👏", "🙏",
        "🔥", "❤️", "🎉", "✨", "🌿", "☕", "🎵", "💯"
    };

    [ObservableProperty]
    private string _newChatName = string.Empty;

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

        var chats = await _chatService.GetChatsAsync();

        Chats.Clear();
        foreach (var chat in chats)
        {
            Chats.Add(chat);
        }

        ApplyFilter();

        // The sample always opens on Alex Chen, never on an empty shell.
        SelectedChat = Chats.FirstOrDefault(chat => chat.DisplayName == "Alex Chen")
                       ?? Chats.FirstOrDefault();
    }

    private void OnAuthStateChanged(object? sender, User? user)
    {
        void Update()
        {
            CurrentUser = user;
            IsAuthenticated = user is not null;
            OnPropertyChanged(nameof(WindowTitle));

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

    private void OnActiveCallChanged(object? sender, CallSession? session)
    {
        void Update()
        {
            if (session is not null)
            {
                ActiveCallName = session.TargetChat?.DisplayName ?? session.ContactName;
                ActiveCallType = session.CallType == CallType.Video ? "Video" : "Audio";
                ActiveCallStatus = session.CallStatusText;
                ActiveCallAvatarColor = session.TargetChat?.AvatarColor ?? session.AvatarColor;
                ActiveCallAvatarInitials = session.TargetChat?.AvatarInitials ?? session.AvatarInitials;

                session.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(CallSession.CallStatusText) || e.PropertyName == nameof(CallSession.DurationText))
                    {
                        if (Dispatcher.UIThread.CheckAccess())
                        {
                            ActiveCallStatus = session.CallStatusText;
                        }
                        else
                        {
                            Dispatcher.UIThread.Post(() => ActiveCallStatus = session.CallStatusText);
                        }
                    }
                };
            }
            else
            {
                ActiveCallName = string.Empty;
                ActiveCallType = string.Empty;
                ActiveCallStatus = string.Empty;
            }

            OnPropertyChanged(nameof(ActiveCall));
            OnPropertyChanged(nameof(IsInCall));
            OnPropertyChanged(nameof(ShouldShowToast));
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

    partial void OnMessageTextChanged(string value) => SendMessageCommand.NotifyCanExecuteChanged();

    partial void OnSelectedChatChanged(Chat? value)
    {
        if (value is not null)
        {
            _chatService.MarkAsRead(value.Id);

            if (ActiveTab != NavigationTab.Chats)
            {
                ActiveTab = NavigationTab.Chats;
            }
        }

        OnPropertyChanged(nameof(HasSelectedChat));
        SendMessageCommand.NotifyCanExecuteChanged();
        ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnActiveTabChanged(NavigationTab value)
    {
        OnPropertyChanged(nameof(IsChatsTab));
        OnPropertyChanged(nameof(IsCallsTab));
        OnPropertyChanged(nameof(IsContactsTab));
        OnPropertyChanged(nameof(IsSettingsTab));
        OnPropertyChanged(nameof(ActiveTabTitle));
    }

    [RelayCommand(CanExecute = nameof(CanSendMessage))]
    private async Task SendMessageAsync()
    {
        var chat = SelectedChat;
        if (chat is null)
        {
            return;
        }

        var body = MessageText.Trim();
        if (body.Length == 0)
        {
            return;
        }

        MessageText = string.Empty;
        IsEmojiPanelOpen = false;
        await _chatService.SendMessageAsync(chat.Id, body);

        OnPropertyChanged(nameof(ChatCountLabel));
        ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool CanSendMessage() =>
        SelectedChat is not null && !string.IsNullOrWhiteSpace(MessageText);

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
    private async Task StartCallAsync()
    {
        var target = SelectedChat ?? Chats.FirstOrDefault();
        if (target is null)
        {
            ShowToast("Select a conversation to call.");
            return;
        }

        await _callService.StartCallAsync(target, CallType.Audio);
    }

    [RelayCommand]
    private async Task StartVideoCallAsync()
    {
        var target = SelectedChat ?? Chats.FirstOrDefault();
        if (target is null)
        {
            ShowToast("Select a conversation to video call.");
            return;
        }

        await _callService.StartCallAsync(target, CallType.Video);
    }

    [RelayCommand]
    private async Task EndCallAsync()
    {
        await _callService.EndCallAsync();
        ShowToast("Call ended");
    }

    [RelayCommand]
    private async Task ToggleMuteAsync()
    {
        await _callService.ToggleMuteAsync();
        OnPropertyChanged(nameof(ActiveCall));
    }

    [RelayCommand]
    private async Task ToggleVideoAsync()
    {
        await _callService.ToggleVideoAsync();
        OnPropertyChanged(nameof(ActiveCall));
    }

    [RelayCommand]
    private async Task CallHistoryContactAsync(CallHistoryItem? item)
    {
        if (item is null)
        {
            return;
        }

        var chat = Chats.FirstOrDefault(c => c.DisplayName.Equals(item.ContactName, StringComparison.OrdinalIgnoreCase));
        if (chat is null)
        {
            chat = await _chatService.CreateChatAsync(item.ContactName, item.AvatarColor);
            Chats.Insert(0, chat);
            ApplyFilter();
        }

        SelectedChat = chat;
        ActiveTab = NavigationTab.Chats;
        await _callService.StartCallAsync(chat, item.CallType);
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
    private async Task ToggleMuteChatAsync()
    {
        if (SelectedChat is null)
        {
            return;
        }

        SelectedChat.IsMuted = !SelectedChat.IsMuted;
        await _chatService.UpdateChatSettingsAsync(SelectedChat.Id, SelectedChat.IsMuted, SelectedChat.IsPinned);
        ShowToast(SelectedChat.IsMuted ? "Notifications muted" : "Notifications unmuted");
    }

    [RelayCommand]
    private async Task TogglePinChatAsync()
    {
        if (SelectedChat is null)
        {
            return;
        }

        SelectedChat.IsPinned = !SelectedChat.IsPinned;
        await _chatService.UpdateChatSettingsAsync(SelectedChat.Id, SelectedChat.IsMuted, SelectedChat.IsPinned);
        ShowToast(SelectedChat.IsPinned ? "Conversation pinned to top" : "Conversation unpinned");
    }

    [RelayCommand]
    private void OpenNewChatDialog()
    {
        NewChatName = string.Empty;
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
        var name = NewChatName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var chat = await _chatService.CreateChatAsync(name);
        Chats.Insert(0, chat);
        ApplyFilter();
        SelectedChat = chat;
        IsNewChatDialogOpen = false;
        NewChatName = string.Empty;
        ShowToast($"Chat with {name} created");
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
