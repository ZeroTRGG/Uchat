using System.ComponentModel;
using System.Net;
using System.Text.RegularExpressions;
using AeroChat.Models;
using AeroChat.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Latchkey;


namespace AeroChat.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private int _avatarRevision;
    private const long MaxAvatarBytes = 5_000_000;
    private static readonly Regex UsernameRule = new("^[A-Za-z0-9_]{3,32}$");

    private readonly IAuthService _authService;
    private readonly ChatConnection _chatConnection;
    private readonly Action? _navigateBackToChats;
    private readonly Action<string>? _showToast;
    private readonly Action<UserDto>? _onProfileUpdated;
    private readonly DispatcherTimer _saveTimer;
    private bool _hasPendingSave;
    private bool _suppressAutoSave;

    public SettingsViewModel(
        IAuthService authService,
        ChatConnection chatConnection,
        Action? navigateBackToChats = null,
        Action<string>? showToast = null,
        Action<UserDto>? onProfileUpdated = null)
    {
        _authService = authService;
        _chatConnection = chatConnection;
        _navigateBackToChats = navigateBackToChats;
        _showToast = showToast;
        _onProfileUpdated = onProfileUpdated;

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _saveTimer.Tick += (_, _) => FlushPendingSave();

        LocalSettingsStore.LoadInto(Settings);
        Settings.PropertyChanged += OnSettingsPropertyChanged;

        _authService.AuthStateChanged += (_, user) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _avatarRevision++;

                Profile = null;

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

    public IReadOnlyList<string> AvailableThemes { get; } =
        [AppSettings.AeroRoyale, AppSettings.ClassicBlue, AppSettings.Midnight, AppSettings.TeaGarden];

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

    /// <summary>Path of the avatar image on this computer; null means "show initials".</summary>
    [ObservableProperty]
    private string? _avatarPath;

    [ObservableProperty]
    private string? _profileMessage;

    [ObservableProperty]
    private bool _isProfileBusy;

    public string AvatarColor => "#4FA8E8";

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
            var revision = _avatarRevision;
            var me = await _chatConnection.GetMeAsync();
            if (revision == _avatarRevision) await SyncProfileAsync(me);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            // Keep the cached profile when offline.
        }
    }

    public async Task SyncProfileAsync(UserDto me)
    {
        var revision = ++_avatarRevision;
        if (Profile is null || (EditUsername == Profile.Username && EditDisplayName == (Profile.DisplayName ?? "")))
            ApplyProfile(me);
        else
            Profile = me;

        try
        {
            if (me.AvatarUrl is null)
            {
                AvatarPath = null;
                LocalAvatarStore.Remove(me.Email);
                return;
            }

            var bytes = await _chatConnection.DownloadAvatarAsync(me.AvatarUrl);
            if (bytes is null || revision != _avatarRevision) return;
            AvatarPath = null;
            AvatarPath = LocalAvatarStore.SaveBytes(me.Email, bytes);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            ProfileMessage = "Could not refresh the profile photo.";
        }
    }

    private void ApplyProfile(UserDto me)
    {
        Profile = me;
        EditDisplayName = me.DisplayName ?? string.Empty;
        EditUsername = me.Username;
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
                Profile?.Bio));

            ApplyProfile(updated);
            _onProfileUpdated?.Invoke(updated);
            ProfileMessage = "Profile saved.";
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

            var updated = await _chatConnection.UploadAvatarAsync(path);
            await SyncProfileAsync(updated);
            ProfileMessage = "Photo updated.";
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            ProfileMessage = Describe(e);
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
            if (!_suppressAutoSave)
            {
                ScheduleSave();
            }
            return;
        }

        if (!_suppressAutoSave && e.PropertyName is nameof(AppSettings.ThemeName) or nameof(AppSettings.PlaySoundOnMessage))
        {
            SaveSettingsNow();
        }
    }

    private void ScheduleSave()
    {
        _hasPendingSave = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveSettingsNow()
    {
        _saveTimer.Stop();
        _hasPendingSave = false;
        LocalSettingsStore.Save(Settings);
    }

    public void FlushPendingSave()
    {
        _saveTimer.Stop();
        if (!_hasPendingSave)
        {
            return;
        }

        _hasPendingSave = false;
        LocalSettingsStore.Save(Settings);
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        _suppressAutoSave = true;
        try
        {
            Settings.ResetToDefaults();
        }
        finally
        {
            _suppressAutoSave = false;
        }

        SaveSettingsNow();
        OnPropertyChanged(nameof(VolumeLabel));
        _showToast?.Invoke("Default preferences restored.");
    }

    [RelayCommand]
    private async Task RemoveAvatarAsync()
    {

        try
        {
            await _chatConnection.DeleteAvatarAsync();
            if (Profile is { } me) await SyncProfileAsync(me with { AvatarUrl = null });
            ProfileMessage = "Photo removed.";
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            ProfileMessage = Describe(e);
        }
    }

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
