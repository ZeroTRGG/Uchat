using AeroChat.Models;

namespace AeroChat.Services;

/// <summary>
/// In-memory mock implementation of <see cref="ISettingsService"/>.
/// </summary>
public sealed class MockSettingsService : ISettingsService
{
    public AppSettings Settings { get; } = new();

    public event EventHandler<AppSettings>? SettingsChanged;

    public MockSettingsService()
    {
        Settings.PropertyChanged += (_, _) => SettingsChanged?.Invoke(this, Settings);
    }

    public Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Settings);
    }

    public Task SaveSettingsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SettingsChanged?.Invoke(this, Settings);
        return Task.CompletedTask;
    }

    public void ResetToDefaults()
    {
        Settings.SoundVolume = 80;
        Settings.PlaySoundOnMessage = true;
        Settings.ShowDesktopNotifications = true;
        Settings.EnableAeroGlass = true;
        Settings.ThemeName = "Aero Royale";
        Settings.StartMinimized = false;
        Settings.ShowOnlineStatus = true;
    }
}
