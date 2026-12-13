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
    private readonly SipCallService _sipCallService;
    private readonly HashSet<string> _loadedChats = new();
    private readonly HashSet<int> _deletedMessages = new();
    private int _currentUserId;
    private readonly SemaphoreSlim _chatRefreshLock = new(1, 1);
    private readonly DispatcherTimer _toastTimer;
    private bool _initialized;
    private int _callVersion;

    public MainViewModel(IAuthService authService, ChatConnection chatConnection, SipCallService sipCallService)
    {
        _authService = authService;
        _chatConnection = chatConnection;
        _sipCallService = sipCallService;
        _chatConnection.MessageChanged += message => Dispatcher.UIThread.Post(() => ApplyMessage(message, isLive: true));
        _chatConnection.ChatCreated += chat => Dispatcher.UIThread.Post(() => AddChat(chat));
        _chatConnection.ChatUpdated += chat => Dispatcher.UIThread.Post(() => AddChat(chat));
        _chatConnection.ChatRemoved += chatId => Dispatcher.UIThread.Post(() => RemoveChat(chatId));
        _chatConnection.OnlineChanged += online => Dispatcher.UIThread.Post(() =>
            ShowToast(online ? "Connected again." : "Connection lost. Reconnecting…"));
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
        });
        _sipCallService.CallEnded += () => Dispatcher.UIThread.Post(ResetCall);

        LoginViewModel = new LoginViewModel(_authService);
        SettingsViewModel = new SettingsViewModel(_authService, () => ActiveTab = NavigationTab.Chats);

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

    private async Task ConnectAsync()
    {
        var token = _authService.AccessToken;
        if (token is null)
        {
            return;
        }

        try
        {
            var me = await _chatConnection.ConnectAsync(token, _sipCallService.Port);
            _currentUserId = me.Id;

            await RefreshChatsAsync();
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException)
        {
            ShowToast("Cannot connect to the server.");
        }
    }

    private async Task DisconnectAsync()
    {
        if (IsInCall)
            EndCall();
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
                Version = dto.Version
            };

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

    private void ResetCall()
    {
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
}
