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
    private readonly IAuthService _authService;
    private readonly DispatcherTimer _toastTimer;
    private bool _initialized;

    public MainViewModel(
        IAuthService authService
    )
    {
        _authService = authService;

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
        IsNewChatDialogOpen = true;
    }

    [RelayCommand]
    private void CloseNewChatDialog()
    {
        IsNewChatDialogOpen = false;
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
