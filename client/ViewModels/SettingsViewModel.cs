using System.ComponentModel;
using AeroChat.Models;
using AeroChat.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AeroChat.ViewModels;

/// <summary>
/// ViewModel managing Aero preferences, sound levels, notifications, and profile logout.
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly IAuthService _authService;
    private readonly Action? _navigateBackToChats;
    private readonly Action<string>? _showToast;

    public SettingsViewModel(
        IAuthService authService,
        Action? navigateBackToChats = null,
        Action<string>? showToast = null)
    {
        _authService = authService;
        _navigateBackToChats = navigateBackToChats;
        _showToast = showToast;

        Settings.PropertyChanged += OnSettingsPropertyChanged;

        _authService.AuthStateChanged += (_, user) =>
        {
            SyncUserStatus(user);
            OnPropertyChanged(nameof(CurrentUser));
        };
    }

    public UserProfile? CurrentUser => _authService.CurrentUser;

    public AppSettings Settings { get; } = new();

    public IReadOnlyList<string> AvailableThemes { get; } =
        [AppSettings.AeroRoyale, AppSettings.ClassicBlue, AppSettings.Midnight,
         AppSettings.Hacker, AppSettings.Electric, AppSettings.TeaGarden];

    public string VolumeLabel => $"{(int)Math.Round(Settings.SoundVolume)}%";

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.SoundVolume))
        {
            OnPropertyChanged(nameof(VolumeLabel));
        }
        else if (e.PropertyName == nameof(AppSettings.ShowOnlineStatus))
        {
            SyncUserStatus(CurrentUser);
            OnPropertyChanged(nameof(CurrentUser));
        }
    }

    private void SyncUserStatus(UserProfile? user)
    {
        if (user is not null)
        {
            user.StatusMessage = Settings.ShowOnlineStatus ? "Online" : "Appear Offline";
        }
    }

    [RelayCommand]
    private void Save()
    {
        SyncUserStatus(CurrentUser);
        OnPropertyChanged(nameof(CurrentUser));
        _showToast?.Invoke("Preferences saved.");
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        Settings.ResetToDefaults();
        SyncUserStatus(CurrentUser);
        OnPropertyChanged(nameof(VolumeLabel));
        OnPropertyChanged(nameof(CurrentUser));
        _showToast?.Invoke("Default preferences restored.");
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        await _authService.LogoutAsync();
    }

    [RelayCommand]
    private void BackToChats()
    {
        _navigateBackToChats?.Invoke();
    }
}
