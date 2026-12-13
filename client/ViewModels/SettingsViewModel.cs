using System.ComponentModel;
using System.Net;
using System.Text.RegularExpressions;
using AeroChat.Models;
using AeroChat.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;
using Latchkey;


namespace AeroChat.ViewModels;

/// <summary>
/// ViewModel managing the Telegram-style profile (photo, name, @username, bio),
/// Aero preferences, sound levels, and logout.
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private const long MaxAvatarBytes = 5_000_000;
    private static readonly Regex UsernameRule = new("^[A-Za-z0-9_]{3,32}$");

    private readonly IAuthService _authService;
    private readonly ChatConnection _chatConnection;
    private readonly Action? _navigateBackToChats;
    private readonly Action<string>? _showToast;

    public SettingsViewModel(
        IAuthService authService,
        ChatConnection chatConnection,
        Action? navigateBackToChats = null,
        Action<string>? showToast = null)
    {
        _authService = authService;
        _chatConnection = chatConnection;
        _navigateBackToChats = navigateBackToChats;
        _showToast = showToast;

        Settings.PropertyChanged += OnSettingsPropertyChanged;

        _authService.AuthStateChanged += (_, user) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                SyncUserStatus(user);

                OnPropertyChanged(nameof(CurrentUser));
                OnPropertyChanged(nameof(ProfileTitle));
                OnPropertyChanged(nameof(AvatarInitials));

                AvatarPath = LocalAvatarStore.Get(CurrentUser?.Email);
            });
        };

        AvatarPath = LocalAvatarStore.Get(CurrentUser?.Email);
    }

    public UserProfile? CurrentUser => _authService.CurrentUser;

    public AppSettings Settings { get; } = new AppSettings();

    public string VolumeLabel => $"{(int)Math.Round(Settings.SoundVolume)}%";

    public IReadOnlyList<string> AvailableThemes { get; } = new[]
    {
        "Aero Royale (Default)",
        "Windows XP Luna",
        "Energy Blue (Royale)",
        "Aero Glass Crystal"
    };

    // ---------------------------------------------------------------- Profile

    /// <summary>The profile as the server last returned it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileTitle))]
    [NotifyPropertyChangedFor(nameof(ProfileHandle))]
    [NotifyPropertyChangedFor(nameof(AvatarInitials))]
    private UserDto? _profile;

    [ObservableProperty]
    private string _editDisplayName = string.Empty;

    [ObservableProperty]
    private string _editUsername = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BioCounter))]
    private string _editBio = string.Empty;

    /// <summary>Path of the avatar image on this computer; null means "show initials".</summary>
    [ObservableProperty]
    private string? _avatarPath;

    [ObservableProperty]
    private string? _profileMessage;

    [ObservableProperty]
    private bool _isProfileBusy;

    public string AvatarColor => "#4FA8E8";

    public string BioCounter => $"{EditBio.Length}/140";

    public string ProfileTitle =>
        !string.IsNullOrWhiteSpace(Profile?.DisplayName) ? Profile!.DisplayName!
        : Profile?.Username ?? CurrentUser?.Email ?? string.Empty;

    public string ProfileHandle => Profile is null ? string.Empty : "@" + Profile.Username;

    public string AvatarInitials
    {
        get
        {
            var name = ProfileTitle;
            var at = name.IndexOf('@');
            if (at > 0)
            {
                name = name[..at];
            }

            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length >= 2 ? string.Concat(words[0][0], words[1][0]).ToUpperInvariant()
                 : name.Length >= 2 ? name[..2].ToUpperInvariant()
                 : name.Length == 1 ? name.ToUpperInvariant()
                 : "?";
        }
    }

    /// <summary>Loads the profile (and avatar) from the server. Called after the connection is up.</summary>
    public async Task LoadProfileAsync()
    {
        try
        {
            var me = await _chatConnection.GetMeAsync();
            ApplyProfile(me);

            if (!string.IsNullOrEmpty(me.AvatarUrl))
            {
                var bytes = await _chatConnection.DownloadAvatarAsync(me.AvatarUrl);
                if (bytes is not null)
                {
                    AvatarPath = null;
                    AvatarPath = LocalAvatarStore.SaveBytes(me.Email, bytes);
                }
            }
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException or IOException)
        {
            // Offline or old server: the screen still works with what we have locally.
        }
    }

    private void ApplyProfile(UserDto me)
    {
        Profile = me;
        EditDisplayName = me.DisplayName ?? string.Empty;
        EditUsername = me.Username;
        EditBio = me.Bio ?? string.Empty;
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        var username = EditUsername.Trim().TrimStart('@');
        if (!UsernameRule.IsMatch(username))
        {
            ProfileMessage = "Username: 3–32 characters, letters, digits and _ only.";
            return;
        }

        IsProfileBusy = true;
        try
        {
            var updated = await _chatConnection.UpdateProfileAsync(new UpdateProfileRequest(
                string.IsNullOrWhiteSpace(EditDisplayName) ? null : EditDisplayName.Trim(),
                username,
                string.IsNullOrWhiteSpace(EditBio) ? null : EditBio.Trim()));

            ApplyProfile(updated);
            ProfileMessage = "Profile saved ✓";
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            ProfileMessage = Describe(e);
        }
        finally
        {
            IsProfileBusy = false;
        }
    }

    /// <summary>Called by the view after the user picks an image file.</summary>
    public async Task SetAvatarAsync(string path)
    {
        var email = Profile?.Email ?? CurrentUser?.Email;
        if (string.IsNullOrWhiteSpace(email))
        {
            return;
        }

        IsProfileBusy = true;
        try
        {
            if (new FileInfo(path).Length > MaxAvatarBytes)
            {
                ProfileMessage = "The image is too large (max 5 MB).";
                return;
            }

            // Show it right away; upload in the background of this call.
            var local = LocalAvatarStore.Save(email, path);
            AvatarPath = null;
            AvatarPath = local;

            try
            {
                var updated = await _chatConnection.UploadAvatarAsync(path);
                Profile = updated;
                ProfileMessage = "Photo updated ✓";
            }
            catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
            {
                ProfileMessage = IsNotSupported(e)
                    ? "Photo saved on this computer only: the server has no avatars yet."
                    : Describe(e);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ProfileMessage = "Could not read that image.";
        }
        finally
        {
            IsProfileBusy = false;
        }
    }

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

    /// <summary>Shows a short message in the main window (used by the Settings view's code-behind).</summary>
    public void ShowToast(string message) => _showToast?.Invoke(message);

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
    private async Task RemoveAvatarAsync()
    {
        LocalAvatarStore.Remove(Profile?.Email ?? CurrentUser?.Email);
        AvatarPath = null;

        try
        {
            await _chatConnection.DeleteAvatarAsync();
            ProfileMessage = "Photo removed.";
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            ProfileMessage = IsNotSupported(e) ? "Photo removed on this computer." : Describe(e);
        }
    }

    private static bool IsNotSupported(Exception e) =>
        e is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed };

    private static string Describe(Exception e) => e is HttpRequestException http
        ? http.StatusCode switch
        {
            HttpStatusCode.Conflict => "This username is already taken.",
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => "The server rejected these values.",
            HttpStatusCode.RequestEntityTooLarge => "The image is too large for the server.",
            HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => "The server doesn't support this yet.",
            HttpStatusCode.Unauthorized => "Please sign in again.",
            _ => "Cannot reach the server."
        }
        : "Something went wrong. Try again.";

    // ------------------------------------------------------------------ Other

    [RelayCommand]
    private async Task LogoutAsync()
    {
        try
        {
            await _authService.LogoutAsync();
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            _showToast?.Invoke("Signed out locally. Server revocation could not be confirmed.");
        }
        catch (Exception exception) when (exception is LatchkeyException or IOException or UnauthorizedAccessException)
        {
            _showToast?.Invoke("Could not remove saved credentials.");
        }
    }

    [RelayCommand]
    private void BackToChats()
    {
        _navigateBackToChats?.Invoke();
    }
}
