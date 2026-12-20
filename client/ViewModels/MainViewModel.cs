using System.Collections.ObjectModel;
using System.ComponentModel;
using AeroChat.Models;
using AeroChat.Services;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.AspNetCore.SignalR;
using AeroChat.Shared.Crypto;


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
    private readonly Dictionary<int, PresenceDto> _presence = new();
    private readonly ChatConnection _chatConnection;
    private readonly ISoundService _soundService;
    private readonly SipCallService _sipCallService;
    private readonly HashSet<string> _loadedChats = new();
    private readonly HashSet<int> _deletedMessages = new();
    private readonly Dictionary<int, CachedSender> _senderCache = new();
    private int _currentUserId;
    private readonly SemaphoreSlim _chatRefreshLock = new(1, 1);
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _dayTimer;
    private DateTime _layoutDay = DateTime.Today;
    private bool _initialized;
    private int _callVersion;
    private int? _activeCallLogId;
    private readonly Dictionary<int, CallDto> _callLog = new();
    public ObservableCollection<Attachment> PendingAttachments { get; } = new();
    private CancellationTokenSource? _mlsInitializationCts;

    public MainViewModel(IAuthService authService, ChatConnection chatConnection, SipCallService sipCallService, ISoundService? soundService = null)
    {
        _authService = authService;
        Chats.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Contacts));
            OnPropertyChanged(nameof(HasContacts));
        };
        _chatConnection = chatConnection;
        _soundService = soundService ?? NullSoundService.Instance;
        _sipCallService = sipCallService;
        LoginViewModel = new LoginViewModel(_authService);
        SettingsViewModel = new SettingsViewModel(
            _authService,
            _chatConnection,
            navigateBackToChats: () => ActiveTab = NavigationTab.Chats,
            showToast: ShowToast,
            onProfileUpdated: CacheUser);

        SyncSoundSettings();
        SettingsViewModel.Settings.PropertyChanged += OnAppSettingsPropertyChanged;

        _chatConnection.MessageChanged += (message, isLive) => Dispatcher.UIThread.Post(() => ApplyMessage(message, isLive));
        _chatConnection.ChatCreated += chat => Dispatcher.UIThread.Post(() => AddChat(chat, createdNow: true));
        _chatConnection.ChatUpdated += chat => Dispatcher.UIThread.Post(() => AddChat(chat));
        _chatConnection.ProfileChanged += profile => Dispatcher.UIThread.Post(() =>
        {
            CacheUser(profile);
            if (profile.Id == _currentUserId)
                _ = SettingsViewModel.SyncProfileAsync(profile);
            else
            {
                foreach (var chat in Chats.Where(c => c.PeerId == profile.Id))
                    UpdatePeer(chat, profile);
                OnPropertyChanged(nameof(Contacts));
                ApplyFilter();
            }
        });
        _chatConnection.PresenceChanged += change => Dispatcher.UIThread.Post(() =>
        {
            var online = TrackPresence(change);
            foreach (var chat in Chats.Where(c => c.PeerId == change.UserId))
                chat.IsOnline = online;
            NotifyPresence();
        });
        _chatConnection.ChatRemoved += chatId => Dispatcher.UIThread.Post(() => RemoveChat(chatId));
        _chatConnection.OnlineChanged += online => Dispatcher.UIThread.Post(() =>
        {
            IsServerOnline = online;
            if (!online)
            {
                _presence.Clear();
                foreach (var chat in Chats) chat.IsOnline = false;
                NotifyPresence();
            }
            if (online)
            {
                _ = SettingsViewModel.LoadProfileAsync();
                _ = LoadCallHistoryAsync();
            }
            ShowToast(online ? "Connected again." : "Connection lost. Reconnecting…");
        });
        _chatConnection.ChatsRefreshRequested += () => Dispatcher.UIThread.InvokeAsync(
            () => RefreshChatsAsync(throwOnError: true));

        _sipCallService.IncomingCall += () =>
        Dispatcher.UIThread.Post(() =>
        {
            _callVersion++;
            ActiveCallName = _sipCallService.IncomingCallerName;
            ActiveCallAvatarInitials = "?";
            ActiveCallAvatarColor = AvatarColors[0];
            IsIncomingCall = true;
            IsInCall = true;
            ActiveCallStatus = "Incoming call";
            _soundService.StartLoop(SoundEffect.IncomingCall);
            _ = IdentifyIncomingCallAsync(_callVersion);
        });
        _sipCallService.CallEnded += () => Dispatcher.UIThread.Post(ResetCall);
        _chatConnection.CallChanged += call => Dispatcher.UIThread.Post(() => ApplyCall(call));

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
        _toastTimer.Tick += (_, _) =>
        {
            IsToastVisible = false;
            _toastTimer.Stop();
        };

        _dayTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _dayTimer.Tick += OnDayTimerTick;
        _dayTimer.Start();

        _authService.AuthStateChanged += OnAuthStateChanged;

        IsAuthenticated = _authService.IsAuthenticated;
        CurrentUser = _authService.CurrentUser;
    }

    public event EventHandler? ScrollToBottomRequested;

    public event EventHandler<Message>? ScrollToMessageRequested;

    public event EventHandler? MessageSearchFocusRequested;

    public event EventHandler? IncomingMessageShown;

    public IAuthService AuthService => _authService;

    public LoginViewModel LoginViewModel { get; }
    public SettingsViewModel SettingsViewModel { get; }

    public ObservableCollection<Chat> VisibleChats { get; } = new();
    public ObservableCollection<Chat> Chats { get; } = new();
    public ObservableCollection<CallHistoryItem> CallHistory { get; } = new();
    public bool HasCallHistory => CallHistory.Count > 0;

    public IReadOnlyList<string> QuickEmojis { get; } = new[]
    {
        "😊", "😂", "👍", "❤️", "🎉", "🔥",
        "😎", "👋", "✨", "🙏", "😢", "🤔"
    };

    [ObservableProperty]
    private bool _isAuthenticated;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCallCommand))]
    [NotifyCanExecuteChangedFor(nameof(EndCallCommand))]
    private bool _isInCall;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleMuteCommand))]
    private bool _isCallConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MicrophoneToolTip))]
    private bool _isMicrophoneMuted;

    public string MicrophoneToolTip => IsMicrophoneMuted ? "Unmute microphone" : "Mute microphone";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptCallCommand))]
    private bool _isIncomingCall;

    [ObservableProperty]
    private UserProfile? _currentUser;

    [ObservableProperty]
    private string _activeCallName = string.Empty;

    [ObservableProperty]
    private string? _activeCallAvatarColor;

    [ObservableProperty]
    private string _activeCallAvatarInitials = string.Empty;

    [ObservableProperty]
    private string _activeCallType = "Audio";

    [ObservableProperty]
    private string _activeCallStatus = "Ringing…";

    [ObservableProperty]
    private NavigationTab _activeTab = NavigationTab.Chats;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCallCommand))]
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
    private bool _isMessageSearchOpen;

    [ObservableProperty]
    private string _messageSearchQuery = string.Empty;

    [ObservableProperty]
    private string _messageSearchCountLabel = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextMessageSearchMatchCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviousMessageSearchMatchCommand))]
    private bool _hasMessageSearchMatches;

    private readonly List<Message> _messageSearchMatches = [];
    private int _messageSearchIndex = -1;

    [ObservableProperty]
    private bool _isEmojiPickerOpen;

    [ObservableProperty]
    private bool _isNewChatDialogOpen;

    [ObservableProperty]
    private string _newChatName = string.Empty;

    [ObservableProperty]
    private string _newGroupTitle = string.Empty;

    public IEnumerable<Chat> Contacts => Chats.Where(c => !c.IsGroup)
        .DistinctBy(c => c.PeerUsername ?? c.DisplayName).OrderBy(c => c.DisplayName);
    public bool HasContacts => Contacts.Any();
    public ObservableCollection<GroupMemberChoice> GroupMembers { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DialogTitle))]
    private bool _creatingGroup;

    public string DialogTitle => CreatingGroup ? "Create Group" : "Add Contact";

    [ObservableProperty]
    private string? _creationError;

    public bool IsChatsTab => ActiveTab == NavigationTab.Chats;
    public bool IsCallsTab => ActiveTab == NavigationTab.Calls;
    public bool IsContactsTab => ActiveTab == NavigationTab.Contacts;
    public bool IsSettingsTab => ActiveTab == NavigationTab.Settings;

    public bool HasSelectedChat => SelectedChat is not null;
    public bool IsSelectedChatOnline => SelectedChat is { IsGroup: false, IsOnline: true };
    public bool IsSelectedChatOffline => SelectedChat is { IsGroup: false, IsOnline: false };
    public bool IsSelectedChatGroup => SelectedChat?.IsGroup == true;
    public string SelectedChatMemberCountLabel => SelectedChat?.MemberCountLabel ?? string.Empty;

    public string MuteChatActionLabel => SelectedChat?.IsMuted == true
        ? "Unmute Notifications"
        : "Mute Notifications";

    public string PinChatActionLabel => SelectedChat?.IsPinned == true
        ? "Unpin Conversation"
        : "Pin Conversation";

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

        _presence.Clear();
        Chats.Clear();

        LoginViewModel.IsLoading = true;

        try
        {
            await _authService.RestoreAsync();
        }
        finally
        {
            LoginViewModel.IsLoading = false;
        }
    }

    private void OnAuthStateChanged(object? sender, UserProfile? user)
    {
        void Update()
        {
            _mlsInitializationCts?.Cancel();
            _mlsInitializationCts = null;

            CurrentUser = user;
            IsAuthenticated = user is not null;

            OnPropertyChanged(nameof(WindowTitle));

            if (IsAuthenticated)
            {
                _ = ConnectAsync();
            }
            else
            {
                ResetSessionState();
                _ = DisconnectAsync();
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
        if (IsInCall)
            EndCall();
        IsChatSettingsOpen = false;
        IsEmojiPickerOpen = false;
        CloseNewChatDialog();
        ActiveTab = NavigationTab.Chats;
        SearchText = string.Empty;
        MessageText = string.Empty;
        SelectedChat = null;
        _callLog.Clear();
        CallHistory.Clear();
        OnPropertyChanged(nameof(HasCallHistory));
        _presence.Clear();
        Chats.Clear();
        VisibleChats.Clear();
        OnPropertyChanged(nameof(HasVisibleChats));
        OnPropertyChanged(nameof(ChatCountLabel));
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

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

    partial void OnSelectedChatChanged(Chat? value)
    {
        CloseMessageSearch();
        PendingAttachments.Clear();
        ListSelection = value;
        CloseGroupEditor();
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
        OnPropertyChanged(nameof(IsSelectedChatGroup));
        OnPropertyChanged(nameof(SelectedChatMemberCountLabel));
        OnPropertyChanged(nameof(MuteChatActionLabel));
        OnPropertyChanged(nameof(PinChatActionLabel));
        ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);

        if (value is not null)
        {
            value.UnreadCount = 0;
            LoadMedia(value);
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
            SearchText = string.Empty;
            ActiveTab = NavigationTab.Chats;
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
    private void ToggleMessageSearch()
    {
        if (SelectedChat is null)
        {
            return;
        }

        if (IsMessageSearchOpen)
        {
            CloseMessageSearch();
            return;
        }

        IsChatSettingsOpen = false;
        IsEmojiPickerOpen = false;
        IsMessageSearchOpen = true;
        MessageSearchFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenMessageSearch()
    {
        if (!IsAuthenticated || !IsChatsTab || SelectedChat is null)
        {
            return;
        }

        IsChatSettingsOpen = false;
        IsEmojiPickerOpen = false;
        IsMessageSearchOpen = true;
        MessageSearchFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void CloseMessageSearch()
    {
        IsMessageSearchOpen = false;
        if (!string.IsNullOrEmpty(MessageSearchQuery))
        {
            MessageSearchQuery = string.Empty;
        }
        else
        {
            ClearMessageSearchState();
        }
    }

    [RelayCommand(CanExecute = nameof(HasMessageSearchMatches))]
    private void PreviousMessageSearchMatch()
    {
        if (_messageSearchMatches.Count == 0)
        {
            return;
        }

        var nextIndex = _messageSearchIndex <= 0
            ? _messageSearchMatches.Count - 1
            : _messageSearchIndex - 1;
        SelectMessageSearchMatch(nextIndex, scroll: true);
    }

    [RelayCommand(CanExecute = nameof(HasMessageSearchMatches))]
    private void NextMessageSearchMatch()
    {
        if (_messageSearchMatches.Count == 0)
        {
            return;
        }

        var nextIndex = (_messageSearchIndex + 1) % _messageSearchMatches.Count;
        SelectMessageSearchMatch(nextIndex, scroll: true);
    }

    partial void OnMessageSearchQueryChanged(string value)
    {
        UpdateMessageSearch(scrollToCurrent: true);
    }

    private void UpdateMessageSearch(bool scrollToCurrent)
    {
        var previousCurrent = _messageSearchIndex >= 0 && _messageSearchIndex < _messageSearchMatches.Count
            ? _messageSearchMatches[_messageSearchIndex]
            : null;

        ClearMessageSearchHighlights();
        _messageSearchMatches.Clear();
        _messageSearchIndex = -1;

        var query = MessageSearchQuery.Trim();
        var chat = SelectedChat;
        if (chat is null || query.Length == 0)
        {
            HasMessageSearchMatches = false;
            MessageSearchCountLabel = string.Empty;
            return;
        }

        foreach (var message in chat.Messages)
        {
            if (message.IsCall || string.IsNullOrWhiteSpace(message.Body))
            {
                continue;
            }

            if (!RichBody.Parse(message.Body).IsText)
            {
                continue;
            }

            if (message.Body.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                message.IsSearchMatch = true;
                _messageSearchMatches.Add(message);
            }
        }

        HasMessageSearchMatches = _messageSearchMatches.Count > 0;
        if (!HasMessageSearchMatches)
        {
            MessageSearchCountLabel = "No results";
            return;
        }

        var targetIndex = previousCurrent is not null
            ? _messageSearchMatches.IndexOf(previousCurrent)
            : -1;
        if (targetIndex < 0)
        {
            targetIndex = _messageSearchMatches.Count - 1;
        }

        SelectMessageSearchMatch(targetIndex, scroll: scrollToCurrent);
    }

    private void SelectMessageSearchMatch(int index, bool scroll)
    {
        if (_messageSearchIndex >= 0 && _messageSearchIndex < _messageSearchMatches.Count)
        {
            _messageSearchMatches[_messageSearchIndex].IsCurrentSearchMatch = false;
        }

        _messageSearchIndex = index;
        var current = _messageSearchMatches[index];
        current.IsCurrentSearchMatch = true;
        MessageSearchCountLabel = $"{index + 1} / {_messageSearchMatches.Count}";

        if (scroll)
        {
            ScrollToMessageRequested?.Invoke(this, current);
        }
    }

    private void ClearMessageSearchState()
    {
        ClearMessageSearchHighlights();
        _messageSearchMatches.Clear();
        _messageSearchIndex = -1;
        HasMessageSearchMatches = false;
        MessageSearchCountLabel = string.Empty;
    }

    private void ClearMessageSearchHighlights()
    {
        foreach (var match in _messageSearchMatches)
        {
            match.IsSearchMatch = false;
            match.IsCurrentSearchMatch = false;
        }
    }

    [RelayCommand]
    private void AddContact() => OpenNewChatDialog(false);

    [RelayCommand]
    private void NewGroup() => OpenNewChatDialog(true);

    private void OpenNewChatDialog(bool group)
    {
        CreatingGroup = group;
        CreationError = null;
        GroupMembers.Clear();
        if (group)
            foreach (var contact in Contacts)
                GroupMembers.Add(new GroupMemberChoice(contact.PeerUsername ?? contact.DisplayName));
        NewChatName = string.Empty;
        NewGroupTitle = string.Empty;
        IsNewChatDialogOpen = true;
    }

    /// <summary>Esc: closes the topmost open popup, one at a time.</summary>
    [RelayCommand]
    private void Dismiss()
    {
        if (IsNewChatDialogOpen)
        {
            CloseNewChatDialog();
        }
        else if (IsGroupEditorOpen)
        {
            CloseGroupEditor();
        }
        else if (IsEmojiPickerOpen)
        {
            IsEmojiPickerOpen = false;
        }
        else if (IsChatSettingsOpen)
        {
            IsChatSettingsOpen = false;
        }
        else if (IsMessageSearchOpen)
        {
            CloseMessageSearch();
        }
    }

    [RelayCommand]
    private void CloseNewChatDialog()
    {
        IsNewChatDialogOpen = false;
        GroupMembers.Clear();
        CreationError = null;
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
    private async Task CreateNewChatAsync()
    {
        CreationError = null;
        var title = NewGroupTitle.Trim();
        var username = NewChatName.Trim();
        var names = GroupMembers.Where(m => m.Selected).Select(m => m.Username)
            .Concat(username.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct().ToList();
        if (!CreatingGroup && (username.Length == 0 || username.Contains(',')))
        {
            CreationError = "Enter one username.";
            return;
        }
        if (CreatingGroup && (title.Length == 0 || names.Count == 0))
        {
            CreationError = "Enter a group name and add at least one member.";
            return;
        }
        var userId = _currentUserId;
        try
        {
            var dto = CreatingGroup
                ? await _chatConnection.CreateGroupAsync(title, names)
                : await _chatConnection.CreateChatAsync(username);
            if (!IsAuthenticated || userId != _currentUserId) return;
            CloseNewChatDialog();
            SelectChat(AddChat(dto, createdNow: true));
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            CreationError = e is InvalidOperationException ? e.Message : "Check your connection and try again.";
        }
    }

    [ObservableProperty]
    private bool _isGroupEditorOpen;

    [ObservableProperty]
    private string _groupTitleDraft = string.Empty;

    [ObservableProperty]
    private string? _groupEditError;

    [ObservableProperty]
    private Avalonia.Media.Imaging.Bitmap? _groupPhotoPreview;

    private string _originalGroupTitle = string.Empty;
    private string? _groupPhotoPath;
    private bool _removeGroupPhoto;

    [RelayCommand]
    private void EditGroup()
    {
        if (SelectedChat is not { IsGroup: true } group) return;
        IsChatSettingsOpen = false;
        GroupTitleDraft = _originalGroupTitle = group.DisplayName;
        GroupPhotoPreview = group.Avatar;
        GroupEditError = null;
        IsGroupEditorOpen = true;
    }

    [RelayCommand]
    private void CloseGroupEditor()
    {
        IsGroupEditorOpen = false;
        ClearGroupPhotoDraft();
        _removeGroupPhoto = false;
    }

    private void ClearGroupPhotoDraft()
    {
        var owned = _groupPhotoPath is null ? null : GroupPhotoPreview;
        GroupPhotoPreview = null;
        _groupPhotoPath = null;
        owned?.Dispose();
    }

    [RelayCommand]
    private async Task ChangeGroupPhotoAsync(IStorageProvider storage)
    {
        var group = SelectedChat;
        if (!IsGroupEditorOpen || group is null) return;
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose group photo",
                FileTypeFilter = [FilePickerFileTypes.ImageAll]
            });
            if (files.Count == 0 || !IsGroupEditorOpen || SelectedChat != group) return;
            if (files[0].TryGetLocalPath() is not { } path || new FileInfo(path).Length is 0 or > 5_000_000)
            {
                GroupEditError = "Choose a local image up to 5 MB.";
                return;
            }

            using var stream = File.OpenRead(path);
            var preview = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 192);
            ClearGroupPhotoDraft();
            _groupPhotoPath = path;
            _removeGroupPhoto = false;
            GroupPhotoPreview = preview;
            GroupEditError = null;
        }
        catch (Exception e) when (IsChatFailure(e) || e is UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            GroupEditError = "Could not open this image. Try another photo.";
        }
    }

    [RelayCommand]
    private void RemoveGroupPhoto()
    {
        ClearGroupPhotoDraft();
        _removeGroupPhoto = SelectedChat?.Avatar is not null;
        GroupEditError = null;
    }

    [RelayCommand]
    private void RemoveAttachment(Attachment attachment)
    {
        PendingAttachments.Remove(attachment);
    }

    [RelayCommand]
    private async Task SaveGroupAsync()
    {
        if (!IsGroupEditorOpen || SelectedChat is not { IsGroup: true } group ||
            !int.TryParse(group.Id, out var id)) return;
        var title = GroupTitleDraft.Trim();
        if (title.Length is 0 or > 50)
        {
            GroupEditError = "Enter a group name of 1–50 characters.";
            return;
        }

        GroupEditError = null;
        var renamed = false;
        try
        {
            if (title != _originalGroupTitle)
            {
                await _chatConnection.RenameGroupAsync(id, title);
                if (SelectedChat != group) return;
                _originalGroupTitle = title;
                renamed = true;
            }
            if (_groupPhotoPath is { } path)
                await _chatConnection.UploadGroupAvatarAsync(id, path);
            else if (_removeGroupPhoto)
                await _chatConnection.DeleteGroupAvatarAsync(id);

            if (SelectedChat != group) return;
            CloseGroupEditor();
            ShowToast("Group updated.");
        }
        catch (Exception e) when (IsChatFailure(e) || e is UnauthorizedAccessException)
        {
            if (SelectedChat == group)
                GroupEditError = renamed ? "Name saved. Could not update the photo. Try again."
                                         : "Could not update the group. Try again.";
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
        catch (Exception e) when (IsChatFailure(e))
        {
            ShowToast(e is InvalidOperationException ? e.Message : "Could not leave the group. Please try again.");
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

    [RelayCommand(CanExecute = nameof(CanSendMessage))]
    private async Task SendMessageAsync()
    {
        var chat = SelectedChat;
        var body = MessageText.Trim();
        var files = PendingAttachments.ToArray();
        if (chat is null || (body.Length == 0 && files.Length == 0))
        {
            return;
        }

        IsEmojiPickerOpen = false;
        try
        {
            if (files.Length == 0)
            {
                await _chatConnection.SendAsync(int.Parse(chat.Id), body);
            }
            else
            {
                await _chatConnection.SendWithAttachmentsAsync(int.Parse(chat.Id), body, files);

                foreach (var file in files)
                {
                    PendingAttachments.Remove(file);
                }
            }

            if (SelectedChat == chat && MessageText.Trim() == body)
            {
                MessageText = string.Empty;
            }
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            ShowToast("The message was not sent. Check the connection.");
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ConfirmMessageActionAsync(Message message)
    {
        if (!message.IsOutgoing || message.IsSaving || SelectedChat?.Messages.Contains(message) != true ||
            !int.TryParse(message.Id, out var id))
            return;

        var deleting = message.IsConfirmingDelete;
        var body = message.Draft.Trim();
        if (!deleting)
        {
            if (!message.IsEditing) return;
            if (body.Length > MlsMessageDefaults.MaxBodyLength || (body.Length == 0 && message.Attachments.Count == 0))
            {
                ShowToast("Enter a valid message.");
                return;
            }
            if (body == message.Body)
            {
                message.CancelAction();
                return;
            }
        }

        message.IsSaving = true;
        try
        {
            if (deleting)
                await _chatConnection.DeleteAsync(id);
            else
                await _chatConnection.EditAsync(int.Parse(SelectedChat!.Id), id, message.Version, body, message.Attachments.ToArray());
            message.CancelAction();
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            ShowToast(deleting ? "Could not delete the message." : "Could not save changes.");
        }
        finally
        {
            message.IsSaving = false;
        }
    }

    private static bool IsChatFailure(Exception e) => e is
    HttpRequestException
    or IOException
    or InvalidOperationException
    or OperationCanceledException
    or TimeoutException
    or HubException
    or InvalidDataException
    or FormatException
    or System.Security.Cryptography.CryptographicException
    or Latchkey.LatchkeyException
    or System.Text.Json.JsonException
    or System.Net.WebSockets.WebSocketException
    || e is AggregateException aggregate &&
        aggregate.InnerExceptions.All(IsChatFailure);
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleReactionAsync(MessageReactionItem? item)
    {
        if (item is null || !int.TryParse(item.Message.Id, out var id))
            return;

        item.Message.IsReactionPickerOpen = false;
        try
        {
            await _chatConnection.ToggleReactionAsync(id, item.Emoji);
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            ShowToast("Could not update reaction.");
        }
    }

    [ObservableProperty]
    private bool _isServerOnline = true;

    private async Task ConnectAsync()
    {
        var user = _authService.CurrentUser;

        if (user is null)
        {
            return;
        }

        try
        {
            var me = await _chatConnection.ConnectAsync(_sipCallService.Port);

            if (!ReferenceEquals(_authService.CurrentUser, user))
            {
                return;
            }

            _currentUserId = me.Id;
            CacheUser(me);
            IsServerOnline = true;

            _ = SettingsViewModel.LoadProfileAsync();


            if (!ReferenceEquals(_authService.CurrentUser, user))
            {
                return;
            }

            using var initializationCts = new CancellationTokenSource();

            _mlsInitializationCts = initializationCts;

            try
            {
                await _chatConnection.InitializeMlsAsync(me.Id, initializationCts.Token);

                if (!ReferenceEquals(_authService.CurrentUser, user))
                {
                    return;
                }

                await RefreshChatsAsync();

                await LoadCallHistoryAsync();
            }
            catch (OperationCanceledException) when (initializationCts.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (IsChatFailure(exception) ||
                exception is Latchkey.LatchkeyException
                or System.Security.Cryptography.CryptographicException
                or InvalidDataException
                or UnauthorizedAccessException)
            {
                if (ReferenceEquals(_authService.CurrentUser, user))
                {
                    ShowToast("Failed to initialize encryption keys.");
                }
            }
            finally
            {
                if (ReferenceEquals(_mlsInitializationCts, initializationCts))
                {
                    _mlsInitializationCts = null;
                }
            }
        }
        catch (Exception exception) when (IsChatFailure(exception))
        {
            if (!ReferenceEquals(_authService.CurrentUser, user))
            {
                return;
            }

            IsServerOnline = false;
            ShowToast("Cannot connect to the server.");
        }
    }

    private async Task DisconnectAsync()
    {
        if (IsInCall)
            EndCall();
        CloseMessageSearch();
        _loadedChats.Clear();
        _senderCache.Clear();
        _presence.Clear();
        Chats.Clear();
        SelectedChat = null;
        ApplyFilter();
        try
        {
            await _chatConnection.DisconnectAsync();
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            System.Diagnostics.Debug.WriteLine($"Chat disconnect failed: {e.GetType().Name}");
        }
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

            // History of every chat is loaded up front: the list needs each chat's last
            // message for its preview, its time and its place in the order.
            foreach (var chat in serverChats)
            {
                _ = LoadHistoryAsync(AddChat(chat));
            }
        }

        catch (Exception e) when (!throwOnError && IsChatFailure(e))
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

            if (chat == SelectedChat)
            {
                ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            _loadedChats.Remove(chat.Id);
            ShowToast("Could not load the messages.");
        }
    }

    /// <param name="createdNow">
    /// True for a chat created during this session: it goes to the top of the list until it
    /// has messages. Chats loaded from the server are placed by their newest message instead.
    /// </param>
    private Chat AddChat(ChatDto dto, bool createdNow = false)
    {
        var id = dto.Id.ToString();
        var chat = Chats.FirstOrDefault(c => c.Id == id);
        var isNew = chat is null;
        chat ??= new Chat
        {
            Id = id,
            AvatarColor = AvatarColors[dto.Id % AvatarColors.Length],
            LastMessageAt = createdNow ? DateTimeOffset.Now : DateTimeOffset.MinValue
        };
        chat.IsGroup = dto.Title is not null || dto.Members.Count > 2;
        chat.MemberCount = dto.Members.Count;
        foreach (var member in dto.Members)
        {
            CacheUser(member);
        }
        if (!chat.IsGroup && dto.Members.FirstOrDefault(m => m.Id != _currentUserId) is { } peer)
            UpdatePeer(chat, peer);
        else
        {
            chat.PeerId = null;
            chat.PeerUsername = null;
            UpdateAvatar(chat, dto.AvatarUrl);
            chat.DisplayName = dto.Title ?? "Chat";
            chat.AvatarInitials = UserProfile.ComputeInitials(chat.DisplayName);
        }
        if (isNew) Chats.Add(chat);
        if (chat == SelectedChat)
        {
            OnPropertyChanged(nameof(IsSelectedChatOnline));
            OnPropertyChanged(nameof(IsSelectedChatOffline));
            OnPropertyChanged(nameof(IsSelectedChatGroup));
            OnPropertyChanged(nameof(SelectedChatMemberCountLabel));
        }
        ApplyFilter();
        return chat;
    }

    private bool TrackPresence(PresenceDto change)
    {
        if (_presence.TryGetValue(change.UserId, out var current) && current.Revision > change.Revision)
            return current.Online;
        _presence[change.UserId] = change;
        return change.Online;
    }

    private void NotifyPresence()
    {
        OnPropertyChanged(nameof(IsSelectedChatOnline));
        OnPropertyChanged(nameof(IsSelectedChatOffline));
    }

    private void UpdatePeer(Chat chat, UserDto peer)
    {
        chat.PeerId = peer.Id;
        if (peer.Presence is { } presence) chat.IsOnline = TrackPresence(presence);
        chat.PeerUsername = peer.Username;
        chat.DisplayName = peer.DisplayName ?? peer.Username;
        chat.AvatarInitials = UserProfile.ComputeInitials(chat.DisplayName);
        UpdateAvatar(chat, peer.AvatarUrl);
    }

    private void UpdateAvatar(Chat chat, string? url)
    {
        var revision = ++chat.AvatarRevision;
        if (url is null) chat.Avatar = null;
        else _ = LoadAvatarAsync(chat, url, revision);
    }

    private async Task LoadAvatarAsync(Chat chat, string url, int revision)
    {
        try
        {
            var bytes = await _chatConnection.DownloadAvatarAsync(url);
            if (revision != chat.AvatarRevision || bytes is null) return;
            using var stream = new MemoryStream(bytes);
            chat.Avatar = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 96);
        }
        catch (Exception e) when (IsChatFailure(e) || e is IOException or ArgumentException)
        {
            System.Diagnostics.Debug.WriteLine($"Avatar unavailable: {e.Message}");
        }
    }

    private void CacheUser(UserDto user)
    {
        if (!_senderCache.TryGetValue(user.Id, out var cached))
        {
            cached = new CachedSender
            {
                Color = AvatarColors[Math.Abs(user.Id) % AvatarColors.Length]
            };
            _senderCache[user.Id] = cached;
        }

        var displayName = string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName;
        cached.Username = user.Username;
        cached.DisplayName = displayName;
        cached.Initials = UserProfile.ComputeInitials(displayName);

        var avatarChanged = !string.Equals(cached.AvatarUrl, user.AvatarUrl, StringComparison.Ordinal);
        if (avatarChanged)
        {
            cached.AvatarUrl = user.AvatarUrl;
            var revision = ++cached.AvatarRevision;
            if (user.AvatarUrl is null)
            {
                cached.Avatar = null;
            }
            else
            {
                _ = LoadSenderAvatarAsync(user.Id, user.AvatarUrl, revision);
            }
        }

        ApplySenderToMessages(user.Id, cached);
    }

    private async Task LoadSenderAvatarAsync(int userId, string url, int revision)
    {
        try
        {
            var bytes = await _chatConnection.DownloadAvatarAsync(url);
            if (!_senderCache.TryGetValue(userId, out var cached) || revision != cached.AvatarRevision || bytes is null)
            {
                return;
            }

            using var stream = new MemoryStream(bytes);
            cached.Avatar = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 64);
            ApplySenderToMessages(userId, cached);
        }
        catch (Exception e) when (IsChatFailure(e) || e is IOException or ArgumentException)
        {
            System.Diagnostics.Debug.WriteLine($"Sender avatar unavailable: {e.Message}");
        }
    }

    private void ApplySenderToMessages(int senderId, CachedSender cached)
    {
        foreach (var chat in Chats)
        {
            foreach (var msg in chat.Messages)
            {
                if (msg.SenderId == senderId)
                {
                    if (!string.IsNullOrWhiteSpace(cached.DisplayName))
                    {
                        msg.SenderName = cached.DisplayName;
                    }
                    msg.SenderUsername = cached.Username;
                    msg.SenderAvatar = cached.Avatar;
                    msg.SenderAvatarInitials = cached.Initials;
                    msg.SenderAvatarColor = cached.Color;
                }
            }
        }
    }

    private void PopulateSenderInfo(Message message, int senderId, string fallbackSenderName)
    {
        if (_senderCache.TryGetValue(senderId, out var cached))
        {
            if (!string.IsNullOrWhiteSpace(cached.DisplayName))
            {
                message.SenderName = cached.DisplayName;
            }
            message.SenderUsername = cached.Username;
            message.SenderAvatar = cached.Avatar;
            message.SenderAvatarInitials = cached.Initials;
            message.SenderAvatarColor = cached.Color;
        }
        else
        {
            message.SenderUsername = fallbackSenderName.Contains('@') ? null : fallbackSenderName;
            message.SenderAvatarInitials = UserProfile.ComputeInitials(fallbackSenderName);
            message.SenderAvatarColor = AvatarColors[Math.Abs(senderId) % AvatarColors.Length];
        }
    }

    private sealed class CachedSender
    {
        public string? Username { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string Initials { get; set; } = string.Empty;
        public string Color { get; set; } = AvatarColors[0];
        public string? AvatarUrl { get; set; }
        public Avalonia.Media.Imaging.Bitmap? Avatar { get; set; }
        public int AvatarRevision { get; set; }
    }
    private string MessageBody(MessageDto dto)
    {
        if (dto.CallId is null)
            return dto.Body;

        var outgoing = dto.SenderId == _currentUserId;
        if (dto.Body == "📞 Missed call")
            return outgoing ? "📞 No answer" : "📞 Missed call";

        return dto.Body.Replace("📞 Call", outgoing ? "📞 Outgoing call" : "📞 Incoming call");
    }

    private void SyncReactions(Message message, IReadOnlyList<ReactionDto>? reactions)
    {
        message.Reactions.Clear();
        if (reactions is null || reactions.Count == 0)
            return;

        foreach (var group in reactions.GroupBy(r => r.Emoji))
        {
            message.Reactions.Add(new MessageReactionItem(
                message,
                group.Key,
                group.Count(),
                group.Any(r => r.UserId == _currentUserId)));
        }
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
            if (isLive && !dto.IsDeleted && _currentUserId > 0 && dto.SenderId != _currentUserId)
            {
                _soundService.Play(SoundEffect.MessageReceived);
            }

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
            ApplyAttachments(existing, dto, isLive || chat == SelectedChat);
            existing.Body = MessageBody(dto);
            existing.IsEdited = dto.EditedAt is not null;
            existing.Version = dto.Version;
            SyncReactions(existing, dto.Reactions);
        }
        else
        {
            var message = new Message
            {
                Id = id,
                Body = MessageBody(dto),
                SenderName = dto.SenderName,
                Timestamp = dto.SentAt.ToLocalTime().ToString("HH:mm"),
                SenderId = dto.SenderId,
                SentAt = dto.SentAt,
                IsOutgoing = dto.SenderId == _currentUserId,
                IsEdited = dto.EditedAt is not null,
                Version = dto.Version,
                IsCall = dto.CallId is not null
            };
            SyncReactions(message, dto.Reactions);
            PopulateSenderInfo(message, dto.SenderId, dto.SenderName);

            var index = 0;
            while (index < chat.Messages.Count && int.Parse(chat.Messages[index].Id) < dto.Id)
            {
                index++;
            }
            ApplyAttachments(message, dto, isLive || chat == SelectedChat);
            chat.Messages.Insert(index, message);
            added = message;

            if (isLive && !message.IsOutgoing && chat != SelectedChat)
            {
                chat.UnreadCount++;
            }

            if (isLive && !message.IsOutgoing && _currentUserId > 0 && !chat.IsMuted && chat.NotificationSoundEnabled)
            {
                _soundService.Play(SoundEffect.MessageReceived);
            }
        }

        UpdateChatSummary(chat);

        if (IsMessageSearchOpen && chat == SelectedChat && !string.IsNullOrWhiteSpace(MessageSearchQuery))
        {
            UpdateMessageSearch(scrollToCurrent: false);
        }

        // Only new messages move the view: an edit or a deletion leaves the reader where they are.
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
        chat.PreviewText = string.IsNullOrEmpty(last?.Body)
            ? last?.Attachments.FirstOrDefault()?.FileName ?? string.Empty
            : last.Body;

        // A chat without messages keeps its time, e.g. the moment it was created in this session.
        var lastAt = last?.SentAt ?? chat.LastMessageAt;
        chat.LastMessageTime = MessageLayout.FormatListTime(lastAt, DateTime.Today);

        if (lastAt != chat.LastMessageAt)
        {
            chat.LastMessageAt = lastAt;
            ApplyFilter();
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

    private bool CanStartCall => SelectedChat is { IsGroup: false } && !IsInCall;

    [RelayCommand(CanExecute = nameof(CanStartCall))]
    private async Task StartCall()
    {
        var chat = SelectedChat;
        if (chat is null || chat.IsGroup || IsInCall)
            return;

        int version = ++_callVersion;
        ActiveCallName = chat.DisplayName;
        ActiveCallAvatarInitials = chat.AvatarInitials;
        ActiveCallAvatarColor = chat.AvatarColor;
        IsIncomingCall = false;
        IsInCall = true;
        ActiveCallStatus = "Calling…";

        try
        {
            var destinations = await _chatConnection.GetSipDestinationsAsync(int.Parse(chat.Id));
            if (version != _callVersion)
                return;

            if (destinations.Count == 0)
            {
                ResetCall();
                ShowToast("No call address for this user. Ask them to reconnect.");
                return;
            }

            await LogCallStartedAsync(int.Parse(chat.Id), version);
            if (version != _callVersion)
                return;

            bool connected = await _sipCallService.Call(destinations.Values.First());
            if (version != _callVersion)
                return;

            SipCallService.Log($"Call connected: {connected}");
            if (connected)
            {
                ActiveCallStatus = "Connected";
                IsCallConnected = true;
            }
            else
            {
                ResetCall();
                ShowToast("Call was declined, unanswered or could not connect");
            }
        }
        catch (Exception ex)
        {
            SipCallService.Log(ex.ToString());
            if (version == _callVersion)
            {
                ResetCall();
                ShowToast("Could not start the call");
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsIncomingCall))]
    private async Task AcceptCall()
    {
        int version = _callVersion;
        _soundService.StopLoop(SoundEffect.IncomingCall);
        IsIncomingCall = false;
        ActiveCallStatus = "Connecting…";
        try
        {
            bool connected = await _sipCallService.Answer();
            if (version != _callVersion)
                return;

            SipCallService.Log($"Call connected: {connected}");
            if (connected)
            {
                ActiveCallStatus = "Connected";
                IsCallConnected = true;
                if (_activeCallLogId is { } callId)
                    _ = LogCallAsync(() => _chatConnection.LogCallAnsweredAsync(callId));
            }
            else
            {
                ResetCall();
                ShowToast("Could not accept the call");
            }
        }
        catch (Exception ex)
        {
            SipCallService.Log(ex.ToString());
            if (version == _callVersion)
            {
                ResetCall();
                ShowToast("Could not accept the call");
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsCallConnected))]
    private async Task ToggleMute()
    {
        int version = _callVersion;
        bool muted = !IsMicrophoneMuted;
        try
        {
            if (muted)
                await _sipCallService.PauseAudio();
            else
                await _sipCallService.ResumeAudio();

            if (version == _callVersion && IsCallConnected)
                IsMicrophoneMuted = muted;
        }
        catch (Exception)
        {
            if (version == _callVersion && IsCallConnected)
                ShowToast("Could not change microphone state");
        }
    }

    [RelayCommand(CanExecute = nameof(IsInCall))]
    private void EndCall()
    {
        try
        {
            _sipCallService.EndCall();
        }
        catch (Exception)
        {
            ShowToast("Could not notify the other caller that the call ended");
        }
        finally
        {
            ResetCall();
        }
    }

    [RelayCommand]
    private async Task CallHistoryContact(CallHistoryItem? item)
    {
        if (item is null || IsInCall)
            return;

        var chat = Chats.FirstOrDefault(c => c.Id == item.Contact.Id);
        if (chat is null || chat.IsGroup)
        {
            ShowToast("This contact is unavailable.");
            return;
        }

        SelectChat(chat);
        await StartCall();
    }

    private async Task LogCallStartedAsync(int chatId, int version)
    {
        try
        {
            var call = await _chatConnection.LogCallStartedAsync(chatId);
            ApplyCall(call);
            if (version == _callVersion)
                _activeCallLogId = call.Id;
            else
                _ = LogCallAsync(() => _chatConnection.LogCallEndedAsync(call.Id));
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            SipCallService.Log($"Call log failed: {e.Message}");
        }
    }

    private async Task IdentifyIncomingCallAsync(int version)
    {
        try
        {
            var call = await _chatConnection.GetIncomingCallAsync();
            if (call is null || version != _callVersion || !IsInCall)
                return;

            _activeCallLogId = call.Id;
            var chat = Chats.FirstOrDefault(c => c.Id == call.ChatId.ToString());
            ActiveCallName = chat?.DisplayName ?? call.CallerName;
            ActiveCallAvatarInitials = chat?.AvatarInitials ?? Initials(call.CallerName);
            ActiveCallAvatarColor = chat?.AvatarColor ?? AvatarColors[call.CallerId % AvatarColors.Length];
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            SipCallService.Log($"Could not identify caller: {e.Message}");
        }
    }

    private async Task LogCallAsync(Func<Task<CallDto>> action)
    {
        try
        {
            ApplyCall(await action());
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            SipCallService.Log($"Call log failed: {e.Message}");
        }
    }

    private async Task LoadCallHistoryAsync()
    {
        try
        {
            var calls = await _chatConnection.GetCallsAsync();
            _callLog.Clear();
            foreach (var call in calls)
                _callLog[call.Id] = call;
            RebuildCallHistory();
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            SipCallService.Log($"Could not load call history: {e.Message}");
        }
    }

    private void ApplyCall(CallDto call)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyCall(call));
            return;
        }

        _callLog[call.Id] = call;
        RebuildCallHistory();
    }

    private void RebuildCallHistory()
    {
        CallHistory.Clear();
        foreach (var call in _callLog.Values.OrderByDescending(c => c.StartedAt))
        {
            var outgoing = call.CallerId == _currentUserId;
            var otherName = outgoing ? call.CalleeName : call.CallerName;
            var otherId = outgoing ? call.CalleeId : call.CallerId;
            var contact = Chats.FirstOrDefault(c => c.Id == call.ChatId.ToString()) ?? new Chat
            {
                Id = call.ChatId.ToString(),
                DisplayName = otherName,
                AvatarInitials = Initials(otherName),
                AvatarColor = AvatarColors[otherId % AvatarColors.Length]
            };

            CallHistory.Add(new CallHistoryItem
            {
                Id = call.Id.ToString(),
                Contact = contact,
                Timestamp = FormatCallTime(call.StartedAt),
                Direction = call.Status switch
                {
                    "Missed" => outgoing ? "No answer" : "Missed",
                    "Ringing" => "Ringing…",
                    "Ongoing" => "In progress",
                    _ => outgoing ? "Outgoing" : "Incoming"
                },
                CallType = "Audio",
                DurationText = call is { AnsweredAt: { } answered, EndedAt: { } ended }
                    ? (ended - answered).ToString(ended - answered >= TimeSpan.FromHours(1) ? @"h\:mm\:ss" : @"mm\:ss")
                    : "—"
            });
        }
        OnPropertyChanged(nameof(HasCallHistory));
    }

    private static string FormatCallTime(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        var today = DateTime.Today;
        return local.Date == today ? $"Today, {local:HH:mm}"
            : local.Date == today.AddDays(-1) ? $"Yesterday, {local:HH:mm}"
            : local.ToString("d MMM, HH:mm");
    }

    private static string Initials(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2 ? string.Concat(words[0][0], words[1][0]).ToUpperInvariant()
            : name.Length >= 2 ? name[..2].ToUpperInvariant()
            : name.ToUpperInvariant();
    }

    private void ResetCall()
    {
        _soundService.StopAllLoops();
        if (_activeCallLogId is { } callId)
        {
            _activeCallLogId = null;
            _ = LogCallAsync(() => _chatConnection.LogCallEndedAsync(callId));
        }
        _callVersion++;
        IsCallConnected = false;
        IsMicrophoneMuted = false;
        IsIncomingCall = false;
        IsInCall = false;
        ActiveCallStatus = string.Empty;
        ActiveCallName = string.Empty;
    }

    public void ShowToast(string message)
    {
        ToastMessage = message;
        IsToastVisible = true;

        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void SyncSoundSettings()
    {
        _soundService.IsEnabled = SettingsViewModel.Settings.PlaySoundOnMessage;
        _soundService.Volume = SettingsViewModel.Settings.SoundVolume;
    }

    private void OnAppSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.PlaySoundOnMessage) or nameof(AppSettings.SoundVolume))
        {
            SyncSoundSettings();
        }
    }
}

public sealed class GroupMemberChoice(string username)
{
    public string Username { get; } = username;
    public bool Selected { get; set; }
}
