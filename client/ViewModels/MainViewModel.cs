using System.Collections.ObjectModel;
using System.ComponentModel;
using AeroChat.Models;
using AeroChat.Services;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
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
    private readonly ISoundService _soundService;
    private readonly HashSet<string> _loadedChats = new();
    private readonly HashSet<int> _deletedMessages = new();
    private readonly Dictionary<int, CachedSender> _senderCache = new();
    private int _currentUserId;
    private readonly SemaphoreSlim _chatRefreshLock = new(1, 1);
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _callTimer;
    private int _callSeconds;
    private bool _initialized;

    public MainViewModel(IAuthService authService, ChatConnection chatConnection, ISoundService? soundService = null)
    {
        _authService = authService;
        Chats.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Contacts));
            OnPropertyChanged(nameof(HasContacts));
        };
        _chatConnection = chatConnection;
        _soundService = soundService ?? NullSoundService.Instance;
        LoginViewModel = new LoginViewModel(_authService);
        SettingsViewModel = new SettingsViewModel(
            _authService,
            _chatConnection,
            navigateBackToChats: () => ActiveTab = NavigationTab.Chats,
            showToast: ShowToast);

        SyncSoundSettings();
        SettingsViewModel.Settings.PropertyChanged += OnAppSettingsPropertyChanged;

        _chatConnection.MessageChanged += (message, isLive) => Dispatcher.UIThread.Post(() => ApplyMessage(message, isLive));
        _chatConnection.ChatCreated += chat => Dispatcher.UIThread.Post(() => AddChat(chat));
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
        _chatConnection.ChatRemoved += chatId => Dispatcher.UIThread.Post(() => RemoveChat(chatId));
        _chatConnection.OnlineChanged += online => Dispatcher.UIThread.Post(() =>
        {
            IsServerOnline = online;
            if (online) _ = SettingsViewModel.LoadProfileAsync();
            ShowToast(online ? "Connected again." : "Connection lost. Reconnecting…");
        });
        _chatConnection.ChatsRefreshRequested += () => Dispatcher.UIThread.InvokeAsync(
            () => RefreshChatsAsync(throwOnError: true));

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
    private Chat? _activeCallContact;

    [ObservableProperty]
    private string _activeCallType = "Audio";

    [ObservableProperty]
    private string _activeCallStatus = "Ringing…";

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
        StopCallTimer();
        IsInCall = false;
        IsCallMuted = false;
        IsCallVideoEnabled = false;
        IsChatSettingsOpen = false;
        IsEmojiPickerOpen = false;
        CloseNewChatDialog();
        ActiveTab = NavigationTab.Chats;
        SearchText = string.Empty;
        MessageText = string.Empty;
        SelectedChat = null;
        Chats.Clear();
        VisibleChats.Clear();
        ActiveCallContact = null;
        CallHistory.Clear();
        _initialized = false;
        OnPropertyChanged(nameof(HasVisibleChats));
        OnPropertyChanged(nameof(HasCallHistory));
        OnPropertyChanged(nameof(ChatCountLabel));
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedChatChanged(Chat? value)
    {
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
    private void StartCall()
    {
        if (SelectedChat is not { IsGroup: false })
        {
            ShowToast("Select a contact to call.");
            return;
        }

        BeginCall(SelectedChat, "Audio");
    }

    [RelayCommand]
    private void StartVideoCall()
    {
        if (SelectedChat is not { IsGroup: false })
        {
            ShowToast("Select a contact to start video.");
            return;
        }

        BeginCall(SelectedChat, "Video");
    }

    [RelayCommand]
    private void CallHistoryContact(CallHistoryItem? item)
    {
        if (item is null)
        {
            return;
        }

        var matchingChat = Chats.FirstOrDefault(c => !c.IsGroup && c.Id == item.Contact.Id);
        if (matchingChat is null)
        {
            ShowToast("This contact is unavailable.");
            return;
        }

        SelectChat(matchingChat);
        BeginCall(matchingChat, item.CallType);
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
        if (!IsInCall || ActiveCallContact is not { } contact)
        {
            return;
        }

        StopCallTimer();

        var duration = _callSeconds > 0
            ? TimeSpan.FromSeconds(_callSeconds).ToString(@"mm\:ss")
            : "00:01";

        CallHistory.Insert(0, new CallHistoryItem
        {
            Contact = contact,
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

        ActiveCallContact = null;
        ShowToast($"Call with {contact.DisplayName} ended.");
    }

    private void BeginCall(Chat contact, string callType)
    {
        StopCallTimer();

        ActiveCallContact = contact;
        ActiveCallType = callType;
        ActiveCallStatus = "Ringing…";
        IsCallMuted = false;
        IsCallVideoEnabled = string.Equals(callType, "Video", StringComparison.OrdinalIgnoreCase);
        _callSeconds = 0;
        IsInCall = true;

        _callTimer.Start();
        ShowToast($"Calling {contact.DisplayName} ({callType})…");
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
            SelectChat(AddChat(dto));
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
        // Only the picked preview belongs to this dialog. Chat avatars are shared.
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
        catch (Exception e) when (IsChatFailure(e))
        {
            MessageText = body;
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
            if (body.Length is 0 or > 4000)
            {
                ShowToast("Enter a message with 1–4000 characters.");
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
                await _chatConnection.EditAsync(id, body);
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

    private static bool IsChatFailure(Exception e) => e is HttpRequestException or IOException
        or InvalidOperationException or OperationCanceledException or TimeoutException or HubException
        or System.Text.Json.JsonException or System.Net.WebSockets.WebSocketException
        || e is AggregateException aggregate && aggregate.InnerExceptions.All(IsChatFailure);

    [ObservableProperty]
    private bool _isServerOnline = true;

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
            if (_authService.AccessToken != token) return;
            _currentUserId = me.Id;
            CacheUser(me);
            IsServerOnline = true;
            _ = SettingsViewModel.LoadProfileAsync();
            await RefreshChatsAsync(throwOnError: true);
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            if (_authService.AccessToken != token) return;
            await _authService.LogoutAsync();
            LoginViewModel.IsRegisterMode = false;
            LoginViewModel.ErrorMessage = "Could not connect to chat. Check your connection and sign in again.";
        }
    }

    private async Task DisconnectAsync()
    {
        _loadedChats.Clear();
        _senderCache.Clear();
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

            foreach (var chat in serverChats)
            {
                AddChat(chat);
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

            ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception e) when (IsChatFailure(e))
        {
            _loadedChats.Remove(chat.Id);
            ShowToast("Could not load the messages.");
        }
    }

    private Chat AddChat(ChatDto dto)
    {
        var id = dto.Id.ToString();
        var chat = Chats.FirstOrDefault(c => c.Id == id);
        var isNew = chat is null;
        chat ??= new Chat { Id = id, AvatarColor = AvatarColors[dto.Id % AvatarColors.Length] };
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

    private void UpdatePeer(Chat chat, UserDto peer)
    {
        chat.PeerId = peer.Id;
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
            message.SenderAvatar = cached.Avatar;
            message.SenderAvatarInitials = cached.Initials;
            message.SenderAvatarColor = cached.Color;
        }
        else
        {
            message.SenderAvatarInitials = UserProfile.ComputeInitials(fallbackSenderName);
            message.SenderAvatarColor = AvatarColors[Math.Abs(senderId) % AvatarColors.Length];
        }
    }

    private sealed class CachedSender
    {
        public string DisplayName { get; set; } = string.Empty;
        public string Initials { get; set; } = string.Empty;
        public string Color { get; set; } = AvatarColors[0];
        public string? AvatarUrl { get; set; }
        public Avalonia.Media.Imaging.Bitmap? Avatar { get; set; }
        public int AvatarRevision { get; set; }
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
                SenderId = dto.SenderId,
                Body = dto.Body,
                SenderName = dto.SenderName,
                Timestamp = dto.SentAt.ToLocalTime().ToString("HH:mm"),
                IsOutgoing = dto.SenderId == _currentUserId,
                IsEdited = dto.EditedAt is not null,
                Version = dto.Version
            };
            PopulateSenderInfo(message, dto.SenderId, dto.SenderName);

            var index = 0;
            while (index < chat.Messages.Count && int.Parse(chat.Messages[index].Id) < dto.Id)
            {
                index++;
            }
            chat.Messages.Insert(index, message);

            if (isLive && !message.IsOutgoing && chat != SelectedChat)
            {
                chat.UnreadCount++;
            }

            if (isLive && !message.IsOutgoing && _currentUserId > 0 && !chat.IsMuted && chat.NotificationSoundEnabled)
            {
                _soundService.Play(SoundEffect.MessageReceived);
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
