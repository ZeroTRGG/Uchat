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
            LoadProfile();
        };

        LoadProfile();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditInitials))]
    private string _editDisplayName = string.Empty;

    [ObservableProperty]
    private string _editStatusMessage = string.Empty;

    /// <summary>Avatar image path being edited; null means "use initials".</summary>
    [ObservableProperty]
    private string? _editAvatarUri;

    [ObservableProperty]
    private string? _profileMessage;

    public string EditInitials => User.BuildInitials(EditDisplayName);

    public AppSettings Settings => _settingsService.Settings;

    public User? CurrentUser => _authService.CurrentUser;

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

    /// <summary>Called by the view after the user picks an image file.</summary>
    public void SetAvatar(string path)
    {
        EditAvatarUri = path;
        ProfileMessage = null;
    }

    [RelayCommand]
    private void RemoveAvatar()
    {
        EditAvatarUri = null;
        ProfileMessage = null;
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        if (string.IsNullOrWhiteSpace(EditDisplayName))
        {
            ProfileMessage = "Name can't be empty.";
            return;
        }

        await _authService.UpdateProfileAsync(EditDisplayName, EditStatusMessage, EditAvatarUri);
        ProfileMessage = "Profile saved ✓";
    }

    private void LoadProfile()
    {
        var user = CurrentUser;
        EditDisplayName = user?.DisplayName ?? string.Empty;
        EditStatusMessage = user?.StatusMessage ?? string.Empty;
        EditAvatarUri = user?.AvatarUri;
        ProfileMessage = null;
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
