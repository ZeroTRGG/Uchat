using AeroChat.Models;
using AeroChat.Services;
using AeroChat.Datainfo;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AeroChat.ViewModels;

/// <summary>
/// ViewModel managing Aero preferences, sound levels, notifications, and profile logout.
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly IAuthService _authService;
    private readonly Action? _navigateBackToChats;

    public SettingsViewModel(ISettingsService settingsService, IAuthService authService, Action? navigateBackToChats = null)
    {
        _settingsService = settingsService;
        _authService = authService;
        _navigateBackToChats = navigateBackToChats;

        _settingsService.SettingsChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Settings));
            OnPropertyChanged(nameof(VolumeLabel));
        };

        _authService.AuthStateChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CurrentUser));
        };
    }

    public AppSettings Settings => _settingsService.Settings;

    public user? CurrentUser => _authService.CurrentUser;

    public string VolumeLabel => $"{(int)Settings.SoundVolume}%";

    public IReadOnlyList<string> AvailableThemes { get; } = new[]
    {
        "Aero Royale (Default)",
        "Windows XP Luna",
        "Energy Blue (Royale)",
        "Aero Glass Crystal"
    };

    [RelayCommand]
    private async Task SaveAsync()
    {
        await _settingsService.SaveSettingsAsync();
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        _settingsService.ResetToDefaults();
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(VolumeLabel));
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
