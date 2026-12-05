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

    public SettingsViewModel(IAuthService authService, Action? navigateBackToChats = null)
    {
        _authService = authService;
        _navigateBackToChats = navigateBackToChats;

        _authService.AuthStateChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CurrentUser));
        };
    }

    public UserProfile? CurrentUser => _authService.CurrentUser;

    public AppSettings Settings { get; } = new AppSettings();



    public string VolumeLabel => $"{(int)Settings.SoundVolume}%";

    public IReadOnlyList<string> AvailableThemes { get; } = new[]
    {
        "Aero Royale (Default)",
        "Windows XP Luna",
        "Energy Blue (Royale)",
        "Aero Glass Crystal"
    };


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
